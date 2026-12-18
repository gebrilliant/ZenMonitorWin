using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ZenMonitorWin;

/// <summary>单个源的配置</summary>
public sealed class SourceConfig
{
    public string ApiKeyEnc { get; set; } = "";   // DPAPI 加密后的 Key（Base64）
    public int Multiplier { get; set; } = 1;      // 刷新倍率 ×1/×2/×4/×10
    public string Region { get; set; } = "";      // cn/intl 或域名选项（按源解释）
    /// <summary>隐藏该供应商：面板/托盘/刷新全部跳过（内置源等效删除，可随时恢复）</summary>
    public bool Hidden { get; set; } = false;

    [JsonIgnore]
    public string ApiKey
    {
        get => string.IsNullOrEmpty(ApiKeyEnc) ? "" : Dpapi.Unprotect(ApiKeyEnc);
        set => ApiKeyEnc = string.IsNullOrEmpty(value) ? "" : Dpapi.Protect(value);
    }
}

/// <summary>应用配置（本地 JSON，Key 用 Windows DPAPI 加密，仅本机可解）</summary>
public sealed class AppConfig
{
    public int RefreshSeconds { get; set; } = 60;
    public List<string> SourceOrder { get; set; } = new()
        { "zenmux", "kimi", "zhipu", "deepseek", "opencode", "stepfun", "tavily" };
    public Dictionary<string, SourceConfig> Sources { get; set; } = new();
    /// <summary>自定义 API 源定义（key = 源 id，custom_ 前缀）</summary>
    public Dictionary<string, CustomApiDef> CustomApis { get; set; } = new();

    public SourceConfig Get(string id)
    {
        if (!Sources.TryGetValue(id, out var c)) { c = new SourceConfig(); Sources[id] = c; }
        return c;
    }

    public static string DataDir
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZenMonitorWin");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string ConfigPath => Path.Combine(DataDir, "config.json");
    public static string CacheDir
    {
        get
        {
            var dir = Path.Combine(DataDir, "cache");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath));
                if (cfg != null)
                {
                    // 补齐新增源
                    foreach (var id in new[] { "zenmux", "kimi", "zhipu", "deepseek", "opencode", "stepfun", "tavily" })
                        if (!cfg.SourceOrder.Contains(id)) cfg.SourceOrder.Add(id);
                    // 自定义源：补齐顺序、清理已删除项
                    foreach (var id in cfg.CustomApis.Keys)
                        if (!cfg.SourceOrder.Contains(id)) cfg.SourceOrder.Add(id);
                    cfg.SourceOrder.RemoveAll(id => id.StartsWith("custom_") && !cfg.CustomApis.ContainsKey(id));
                    return cfg;
                }
            }
        }
        catch { /* 配置损坏时回落默认 */ }
        return new AppConfig();
    }

    public void Save()
    {
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(ConfigPath, json);
    }
}

/// <summary>原始响应缓存：启动即有数据，解析逻辑升级后仍可复用</summary>
public static class RawCache
{
    public static void Save(string id, string rawJson, DateTime updated)
    {
        try
        {
            var obj = new JsonObject { ["updated"] = updated.ToString("o"), ["body"] = rawJson };
            File.WriteAllText(Path.Combine(AppConfig.CacheDir, id + ".json"), obj.ToJsonString());
        }
        catch { }
    }

    public static (JsonNode? Body, DateTime? Updated) Load(string id)
    {
        try
        {
            var path = Path.Combine(AppConfig.CacheDir, id + ".json");
            if (!File.Exists(path)) return (null, null);
            var obj = JsonNode.Parse(File.ReadAllText(path))?.AsObject();
            var bodyStr = obj?["body"]?.GetValue<string>();
            var updated = DateTime.TryParse(obj?["updated"]?.GetValue<string>(), out var t) ? t : (DateTime?)null;
            return (bodyStr == null ? null : JsonNode.Parse(bodyStr), updated);
        }
        catch { return (null, null); }
    }

    public static void Clear(string id)
    {
        try { File.Delete(Path.Combine(AppConfig.CacheDir, id + ".json")); } catch { }
    }
}

/// <summary>Windows DPAPI（CryptProtectData）：密钥只存本机、当前用户可解</summary>
public static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr,
        IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, ref DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static string Protect(string plain)
    {
        var bytes = Encoding.UTF8.GetBytes(plain);
        var inBlob = new DATA_BLOB { cbData = bytes.Length, pbData = Marshal.AllocHGlobal(bytes.Length) };
        var outBlob = new DATA_BLOB();
        try
        {
            Marshal.Copy(bytes, 0, inBlob.pbData, bytes.Length);
            if (!CryptProtectData(ref inBlob, "ZenMonitorWin", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref outBlob))
                throw new CryptographicException("CryptProtectData failed");
            var outBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, outBytes, 0, outBlob.cbData);
            return Convert.ToBase64String(outBytes);
        }
        finally
        {
            Marshal.FreeHGlobal(inBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }

    public static string Unprotect(string base64)
    {
        try
        {
            var bytes = Convert.FromBase64String(base64);
            var inBlob = new DATA_BLOB { cbData = bytes.Length, pbData = Marshal.AllocHGlobal(bytes.Length) };
            var outBlob = new DATA_BLOB();
            try
            {
                Marshal.Copy(bytes, 0, inBlob.pbData, bytes.Length);
                if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref outBlob))
                    return "";
                var outBytes = new byte[outBlob.cbData];
                Marshal.Copy(outBlob.pbData, outBytes, 0, outBlob.cbData);
                return Encoding.UTF8.GetString(outBytes);
            }
            finally
            {
                Marshal.FreeHGlobal(inBlob.pbData);
                if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            }
        }
        catch { return ""; }
    }
}