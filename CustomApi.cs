using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ZenMonitorWin;

/// <summary>自定义 API 源定义（用户可添加任意 HTTP JSON 接口）</summary>
public sealed class CustomApiDef
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>GET / POST</summary>
    public string Method { get; set; } = "GET";
    /// <summary>POST 请求体（JSON）</summary>
    public string RequestBody { get; set; } = "";
    /// <summary>none / bearer / raw / header</summary>
    public string AuthMode { get; set; } = "bearer";
    public string HeaderName { get; set; } = "";
    /// <summary>quota（配额百分比）/ balance（余额）</summary>
    public string Mode { get; set; } = "quota";

    // 配额型
    public string PercentPath { get; set; } = "";
    /// <summary>100 = 字段为 0~100；1 = 字段为 0~1</summary>
    public string PercentScale { get; set; } = "100";
    public string UsedPath { get; set; } = "";
    public string LimitPath { get; set; } = "";
    /// <summary>剩余量字段路径；填了它且无已用字段时，已用 = 上限 − 剩余</summary>
    public string RemainingPath { get; set; } = "";
    public string ResetPath { get; set; } = "";
    /// <summary>不限量标志字段路径（值为 true 时显示「不限量」）</summary>
    public string UnlimitedPath { get; set; } = "";
    public string WindowLabel { get; set; } = "用量";
    public double WindowHours { get; set; } = 24;

    // 余额型
    public string BalancePath { get; set; } = "";
    public string Currency { get; set; } = "¥";
}

/// <summary>简化 JSON 路径：a.b[0].c（点号取字段，[n] 取数组下标，[key=value] 按字段值选数组元素）</summary>
public static class JsonPath
{
    /// <summary>按点号拆分路径，但忽略方括号 [...] 内部的点号（如过滤值 Xing4.1-Preview）</summary>
    private static List<string> SplitPath(string path)
    {
        var segs = new List<string>();
        var sb = new System.Text.StringBuilder();
        var depth = 0;
        foreach (var ch in path)
        {
            if (ch == '[') depth++;
            else if (ch == ']') depth = Math.Max(0, depth - 1);
            if (ch == '.' && depth == 0) { segs.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        if (sb.Length > 0) segs.Add(sb.ToString());
        return segs;
    }

    public static JsonNode? Resolve(JsonNode? root, string path)
    {
        if (root == null || string.IsNullOrWhiteSpace(path)) return null;
        var cur = root;
        foreach (var seg in SplitPath(path.Trim()))
        {
            var bracket = seg.IndexOf('[');
            var name = bracket >= 0 ? seg[..bracket] : seg;
            if (name.Length > 0)
            {
                cur = cur?[name];
                if (cur == null) return null;
            }
            if (bracket >= 0)
            {
                foreach (Match m in Regex.Matches(seg[bracket..], @"\[([^\]]*)\]"))
                {
                    if (cur is not JsonArray arr) return null;
                    var expr = m.Groups[1].Value.Trim();
                    if (int.TryParse(expr, out var idx))
                    {
                        cur = idx < arr.Count ? arr[idx] : null;
                    }
                    else
                    {
                        var eq = expr.IndexOf('=');
                        if (eq <= 0) return null;
                        var key = expr[..eq].Trim();
                        var val = expr[(eq + 1)..].Trim();
                        cur = arr.FirstOrDefault(n => J.Str(n, key) == val);
                    }
                    if (cur == null) return null;
                }
            }
        }
        return cur;
    }

    /// <summary>数值取值：路径含 [key=value] 过滤且匹配多个元素时，对叶子数值求和；否则等同单值取值。
    /// 用于「同名资源包合并总额度」，如 data.list[websiteProdName=Xing4.1-Preview].balanceValue。</summary>
    public static double? SumOf(JsonNode? root, string path)
    {
        if (root == null || string.IsNullOrWhiteSpace(path)) return null;
        var segs = SplitPath(path.Trim()).ToArray();
        var fi = Array.FindIndex(segs, s => s.Contains('[') && s.Contains('='));
        if (fi < 0) return J.NumOf(Resolve(root, path));

        var filterSeg = segs[fi];
        var bracket = filterSeg.IndexOf('[');
        var close = filterSeg.LastIndexOf(']');
        if (bracket < 0 || close <= bracket) return J.NumOf(Resolve(root, path));
        var arrName = filterSeg[..bracket];
        var prefix = segs.Take(fi).ToList();
        if (arrName.Length > 0) prefix.Add(arrName);
        if (Resolve(root, string.Join('.', prefix)) is not JsonArray arr) return null;

        var expr = filterSeg[(bracket + 1)..close];
        var eq = expr.IndexOf('=');
        if (eq <= 0) return null;
        var key = expr[..eq].Trim();
        var val = expr[(eq + 1)..].Trim();
        var suffix = string.Join('.', segs.Skip(fi + 1));

        double sum = 0; var any = false;
        foreach (var el in arr)
        {
            if (J.Str(el, key) != val) continue;
            var leaf = suffix.Length > 0 ? Resolve(el, suffix) : el;
            var n = J.NumOf(leaf);
            if (n != null) { sum += n.Value; any = true; }
        }
        return any ? sum : null;
    }
}

/// <summary>自定义 API 监控源：按用户定义的字段路径把响应映射为配额/余额快照</summary>
public sealed class CustomSource : MonitorSource
{
    private readonly CustomApiDef _def;
    private readonly string _id;

    public CustomSource(string id, CustomApiDef def) { _id = id; _def = def; }

    public CustomApiDef Def => _def;
    public override string Id => _id;
    public override string DisplayName => _def.Name;
    public override string KeyHint => _def.Url;
    public override bool RequiresKey => _def.AuthMode != "none";

    protected override string BuildUrl(SourceConfig sc) => _def.Url;

    protected override HttpRequestMessage BuildRequest(SourceConfig sc)
    {
        if (_def.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            var req = new HttpRequestMessage(HttpMethod.Post, _def.Url);
            var body = string.IsNullOrWhiteSpace(_def.RequestBody) ? "{}" : _def.RequestBody;
            req.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            return req;
        }
        return new HttpRequestMessage(HttpMethod.Get, _def.Url);
    }

    protected override string CredentialName =>
        _def.AuthMode == "header" && _def.HeaderName.Trim().Equals("Cookie", StringComparison.OrdinalIgnoreCase)
            ? "Cookie（登录会话，过期需重新复制）"
            : "API Key";

    protected override void ApplyAuth(HttpRequestMessage req, string apiKey)
    {
        switch (_def.AuthMode)
        {
            case "bearer":
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
                break;
            case "raw":
                req.Headers.TryAddWithoutValidation("Authorization", apiKey);
                break;
            case "header":
                var header = string.IsNullOrWhiteSpace(_def.HeaderName) ? "X-API-Key" : _def.HeaderName.Trim();
                req.Headers.TryAddWithoutValidation(header, apiKey);
                break;
            // none：不加认证头
        }
    }

    protected override SourceSnapshot? Parse(JsonNode root, SourceConfig sc)
    {
        if (_def.Mode == "balance")
        {
            var total = JsonPath.SumOf(root, _def.BalancePath)
                ?? throw new BusinessException($"未找到余额字段：{_def.BalancePath}");
            return new SourceSnapshot
            {
                IsBalance = true,
                Title = _def.Name,
                CurrencySymbol = string.IsNullOrEmpty(_def.Currency) ? "¥" : _def.Currency,
                TotalText = total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            };
        }
        else
        {
            var used = JsonPath.SumOf(root, _def.UsedPath);
            var limit = JsonPath.SumOf(root, _def.LimitPath);
            var remaining = JsonPath.SumOf(root, _def.RemainingPath);
            // 只有剩余量时：已用 = 上限 − 剩余
            if (used == null && remaining != null && limit != null)
                used = Math.Max(0, limit.Value - remaining.Value);
            var unlimited = J.BoolOf(JsonPath.Resolve(root, _def.UnlimitedPath)) == true;

            // 百分比：优先直接读百分比字段；缺失时由 已用/上限 推导
            double? pct = null;
            if (_def.PercentPath.Length > 0)
            {
                pct = JsonPath.SumOf(root, _def.PercentPath);
                if (pct != null && _def.PercentScale == "1") pct *= 100;
            }
            if (pct == null && used != null && limit > 0) pct = used / limit * 100;

            if (!unlimited && pct == null)
                throw new BusinessException(_def.PercentPath.Length > 0
                    ? $"未找到百分比字段：{_def.PercentPath}（也未找到可推导的已用/上限字段）"
                    : "未找到可推导百分比的已用/上限字段");

            string? usedText = null;
            if (used != null && limit != null && !unlimited) usedText = $"已用 {J.FmtNum(used.Value)}/{J.FmtNum(limit.Value)}";
            else if (used != null) usedText = $"已用 {J.FmtNum(used.Value)}";

            if (unlimited)
            {
                return new SourceSnapshot
                {
                    Title = _def.Name,
                    Status = StatusLevel.Healthy,
                    Windows = new()
                    {
                        new QuotaWindowData
                        {
                            Label = string.IsNullOrWhiteSpace(_def.WindowLabel) ? "用量" : _def.WindowLabel,
                            Pct = 0,
                            PercentText = "不限量",
                            UsedText = usedText,
                        },
                    },
                };
            }

            pct = J.ClampPct(pct!.Value);
            return new SourceSnapshot
            {
                Title = _def.Name,
                Status = MapLevel(pct.Value),
                Windows = new()
                {
                    new QuotaWindowData
                    {
                        Label = string.IsNullOrWhiteSpace(_def.WindowLabel) ? "用量" : _def.WindowLabel,
                        Pct = pct.Value / 100,
                        PercentText = pct.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "%",
                        UsedText = usedText,
                        ResetsAt = J.DateOf(JsonPath.Resolve(root, _def.ResetPath)),
                        WindowSeconds = Math.Max(0, _def.WindowHours) * 3600,
                    },
                },
            };
        }
    }

    /// <summary>设置对话框「测试请求」用：真实发起请求（支持 POST）并返回解析结果描述</summary>
    public static async Task<string> TestAsync(CustomApiDef def, string key)
    {
        var temp = new CustomSource("custom_preview", def);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        using var req = temp.BuildRequest(new SourceConfig());
        temp.ApplyAuth(req, key);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        using var resp = await http.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            throw new BusinessException($"HTTP {(int)resp.StatusCode}：{body[..Math.Min(120, body.Length)]}");
        var root = JsonNode.Parse(body) ?? throw new BusinessException("响应不是 JSON");
        return Preview(def, root);
    }

    /// <summary>设置对话框「测试请求」用：返回解析结果描述（失败抛 BusinessException）</summary>
    public static string Preview(CustomApiDef def, JsonNode root)
    {
        var temp = new CustomSource("custom_preview", def);
        var snap = temp.Parse(root, new SourceConfig())
            ?? throw new BusinessException("解析结果为空");
        if (snap.IsBalance) return $"✓ 余额 {snap.CurrencySymbol}{snap.TotalText}";
        var w = snap.Windows[0];
        var text = $"✓ {w.Label} {w.PercentText}";
        if (w.UsedText != null) text += " · " + w.UsedText;
        if (w.ResetsAt != null) text += " · 重置 " + w.ResetsAt.Value.ToString("MM/dd HH:mm");
        return text;
    }
}