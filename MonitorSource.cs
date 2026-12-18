using System.Net.Http;
using System.Text.Json.Nodes;

namespace ZenMonitorWin;

/// <summary>
/// 监控源基类：统一 HTTP 拉取、错误归类、原始响应缓存、节流与状态通知。
/// 端点与响应字段形态参考 MIT 开源项目 jianxing-chen/zenmonitor 的实证实现。
/// </summary>
public abstract class MonitorSource
{
    protected static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    })
    { Timeout = TimeSpan.FromSeconds(15) };

    static MonitorSource()
    {
        Http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ZenMonitorWin/1.0");
    }

    public abstract string Id { get; }
    public abstract string DisplayName { get; }
    /// <summary>凭据获取入口（设置页展示）</summary>
    public abstract string KeyHint { get; }
    /// <summary>区域选项（null = 无）；值为 (key, 显示名)</summary>
    public virtual (string Key, string Name)[]? Regions => null;
    /// <summary>是否必须配置 Key（自定义源可选无认证）</summary>
    public virtual bool RequiresKey => true;
    /// <summary>鉴权失败时的补充提示（如凭据类型说明）</summary>
    protected virtual string? AuthFailHint => null;

    public SourceSnapshot? Snapshot { get; protected set; }
    public string? LastError { get; protected set; }
    public DateTime? LastUpdated { get; protected set; }
    public bool IsRefreshing { get; private set; }

    /// <summary>客户端最小请求间隔（秒），Tavily /usage 限流适配用</summary>
    protected virtual double MinFetchInterval => 0;

    public event Action? StateChanged;
    protected void Notify() => StateChanged?.Invoke();

    public bool HasKey(AppConfig cfg) => !RequiresKey || !string.IsNullOrWhiteSpace(cfg.Get(Id).ApiKey);

    protected abstract string BuildUrl(SourceConfig sc);
    protected virtual void ApplyAuth(HttpRequestMessage req, string apiKey) =>
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);

    /// <summary>构造请求（默认 GET）；自定义源可覆写为 POST + 请求体</summary>
    protected virtual HttpRequestMessage BuildRequest(SourceConfig sc) =>
        new(HttpMethod.Get, BuildUrl(sc));

    /// <summary>鉴权失败提示里凭证的称呼</summary>
    protected virtual string CredentialName => "API Key";

    /// <summary>解析响应 → 快照；返回 null 视为「未返回数据」；BusinessException 透传服务端原因</summary>
    protected abstract SourceSnapshot? Parse(JsonNode root, SourceConfig sc);

    /// <summary>成功后的额外钩子（DeepSeek 余额采样）</summary>
    protected virtual void OnSuccess(JsonNode root, string apiKey) { }

    public void RestoreCache()
    {
        var (body, updated) = RawCache.Load(Id);
        if (body == null) return;
        try
        {
            var snap = Parse(body, new SourceConfig());
            if (snap != null) { Snapshot = snap; LastUpdated = updated; Notify(); }
        }
        catch { }
    }

    public void Invalidate()
    {
        if (Snapshot == null && LastError == null && LastUpdated == null) return;
        Snapshot = null; LastError = null; LastUpdated = null;
        RawCache.Clear(Id);
        Notify();
    }

    public async Task FetchAsync(AppConfig cfg)
    {
        var sc = cfg.Get(Id);
        var apiKey = sc.ApiKey;
        if (RequiresKey && string.IsNullOrWhiteSpace(apiKey)) { Invalidate(); return; }

        // 节流：距上次成功不足最小间隔且已有数据 → 静默复用
        if (MinFetchInterval > 0 && Snapshot != null && LastUpdated != null &&
            (DateTime.Now - LastUpdated.Value).TotalSeconds < MinFetchInterval) return;

        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            using var req = BuildRequest(sc);
            ApplyAuth(req, apiKey);
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            using var resp = await Http.SendAsync(req);
            var code = (int)resp.StatusCode;
            if (code is 401 or 403)
                throw new BusinessException($"{DisplayName} 鉴权失败，请检查 {CredentialName} 是否有效" +
                    (Regions != null ? "（需与所选平台/站点匹配）" : "") +
                    (AuthFailHint != null ? "。" + AuthFailHint : ""));
            if (code == 429)
            {
                var retry = resp.Headers.TryGetValues("retry-after", out var vs) ? vs.FirstOrDefault() : null;
                throw new BusinessException(retry != null ? $"{DisplayName} 触发限流，请 {retry} 秒后重试"
                                                          : $"{DisplayName} 触发限流，请稍后重试");
            }
            if (code < 200 || code > 299)
                throw new BusinessException($"{DisplayName} HTTP 错误: {code}");

            var raw = await resp.Content.ReadAsStringAsync();
            var root = JsonNode.Parse(raw) ?? throw new BusinessException($"{DisplayName} 数据解析失败");
            var snap = Parse(root, sc) ?? throw new BusinessException($"{DisplayName} 未返回用量数据");

            Snapshot = snap;
            LastError = null;
            LastUpdated = DateTime.Now;
            RawCache.Save(Id, raw, LastUpdated.Value);
            try { OnSuccess(root, apiKey); } catch { }
        }
        catch (BusinessException be) { LastError = be.Message; }
        catch (TaskCanceledException) { LastError = $"{DisplayName} 请求超时"; }
        catch (HttpRequestException e) { LastError = $"{DisplayName} 网络错误: {e.Message}"; }
        catch (Exception) { LastError = $"{DisplayName} 数据解析失败"; }
        finally { IsRefreshing = false; Notify(); }
    }

    protected static StatusLevel MapLevel(double maxPercent) =>
        maxPercent >= 100 ? StatusLevel.Suspended : StatusLevel.Healthy;
}