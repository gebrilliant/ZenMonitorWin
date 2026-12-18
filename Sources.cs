using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace ZenMonitorWin;

// ─────────────────────────── DeepSeek（余额型） ───────────────────────────
// GET https://api.deepseek.com/user/balance（官方文档收录）
public sealed class DeepSeekSource : MonitorSource
{
    public override string Id => "deepseek";
    public override string DisplayName => "DeepSeek";
    public override string KeyHint => "API Key（sk-…）· platform.deepseek.com/api_keys";

    private readonly DeepSeekUsageStore _store = new();

    protected override string BuildUrl(SourceConfig sc) => "https://api.deepseek.com/user/balance";

    protected override SourceSnapshot? Parse(JsonNode root, SourceConfig sc)
    {
        var infos = J.Arr(root, "balance_infos");
        if (infos == null || infos.Count == 0) return null;
        return MakeSnapshot(infos[0], J.Bool(root, "is_available") ?? true);
    }

    private SourceSnapshot MakeSnapshot(JsonNode? info, bool available)
    {
        var currency = J.Str(info, "currency");
        var symbol = currency == "USD" ? "$" : "¥";
        double total = J.Num(info, "total_balance") ?? 0;
        double granted = J.Num(info, "granted_balance") ?? 0;
        double topped = J.Num(info, "topped_up_balance") ?? 0;

        string? todayText = null, todayDetail = null;
        var stats = _store.TodayStats();
        if (stats != null)
        {
            todayText = "-" + symbol + stats.Value.Usage.ToString("0.00", CultureInfo.InvariantCulture);
            todayDetail = "自 " + stats.Value.Since.ToString("HH:mm") + " 起";
        }

        return new SourceSnapshot
        {
            IsBalance = true,
            Title = "DeepSeek",
            Status = available ? StatusLevel.Healthy : StatusLevel.Suspended,
            CurrencySymbol = symbol,
            TotalText = total.ToString("0.00", CultureInfo.InvariantCulture),
            TodayUsageText = todayText,
            TodayUsageDetail = todayDetail,
            Breakdown = new()
            {
                ("赠金", granted.ToString("0.00", CultureInfo.InvariantCulture)),
                ("充值", topped.ToString("0.00", CultureInfo.InvariantCulture)),
            },
        };
    }

    protected override void OnSuccess(JsonNode root, string apiKey)
    {
        var infos = J.Arr(root, "balance_infos");
        if (infos == null || infos.Count == 0) return;
        double total = J.Num(infos[0], "total_balance") ?? 0;
        var fp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey)))[..8];
        _store.Record(total, fp);
        // 采样入账后重建快照，让「今日用量」立即包含本次采样
        Snapshot = MakeSnapshot(infos[0], J.Bool(root, "is_available") ?? true);
    }
}

// ─────────────────────────── Kimi Code（配额型） ───────────────────────────
// GET https://api.kimi.com/coding/v1/usages（与推理同 Key；5H 滚动频控 + 7D 周额度）
public sealed class KimiSource : MonitorSource
{
    public override string Id => "kimi";
    public override string DisplayName => "Kimi Code";
    public override string KeyHint => "API Key（sk-kimi-…）· kimi.com/code/console";

    protected override string BuildUrl(SourceConfig sc) => "https://api.kimi.com/coding/v1/usages";

    private static readonly string[] UsedKeys = { "used", "usedValue", "used_value", "usedAmount", "used_amount", "currentValue", "current_value", "consumed", "consumedValue", "consumed_value" };
    private static readonly string[] LimitKeys = { "limit", "limitValue", "limit_value", "total", "totalValue", "total_value", "quota", "quotaValue", "quota_value", "max", "maxValue", "max_value" };
    private static readonly string[] RemainKeys = { "remaining", "remainingValue", "remaining_value" };
    private static readonly string[] ResetKeys = { "resetTime", "reset_time", "resetAt", "reset_at" };
    private static readonly string[] PctKeys = { "percent", "percentage", "usedPercent", "used_percent", "usagePercentage", "usage_percentage" };

    protected override SourceSnapshot? Parse(JsonNode root, SourceConfig sc)
    {
        var data = J.Obj(root, "data") ?? root as JsonObject;
        var windows = new List<QuotaWindowData>();
        bool hasWeekly = false, hasSession = false;

        // 顶层 usage = 权威周额度
        var usage = J.Obj(data, "usage");
        if (usage != null)
        {
            var w = MakeWindow(usage, isSession: false);
            if (w != null) { windows.Add(w); hasWeekly = true; }
        }

        // limits[] 补充 5H 频控窗口（duration=300, TIME_UNIT_MINUTE）
        var limits = J.Arr(data, "limits", "limitInfos", "limit_infos", "rateLimits", "rate_limits", "windows");
        if (limits != null)
        {
            foreach (var entry in limits)
            {
                var detail = J.Obj(entry, "detail", "usage", "quota") ?? entry as JsonObject;
                var win = J.Obj(entry, "window", "period", "rateLimit", "rate_limit", "timeWindow", "time_window");
                double? minutes = null;
                if (win != null)
                {
                    var dur = J.Num(win, "duration", "windowDuration", "window_duration", "size", "length");
                    var unit = J.Str(win, "timeUnit", "time_unit", "unit", "windowUnit", "window_unit").ToUpperInvariant();
                    if (dur > 0)
                    {
                        if (unit.Contains("MIN")) minutes = dur;
                        else if (unit.Contains("HOUR")) minutes = dur * 60;
                        else if (unit.Contains("DAY")) minutes = dur * 24 * 60;
                        else if (unit.Contains("WEEK")) minutes = dur * 7 * 24 * 60;
                    }
                }
                bool isSession = minutes != null && minutes <= 360;
                if (isSession && hasSession) continue;
                if (!isSession && hasWeekly) continue;
                var w = MakeWindow(detail, isSession, minutes * 60, win != null ? J.Date(win, ResetKeys) : null);
                if (w != null)
                {
                    windows.Add(w);
                    if (isSession) hasSession = true; else hasWeekly = true;
                }
            }
        }

        if (windows.Count == 0) return null;
        windows = windows.OrderBy(w => w.Label == "5H" ? 0 : 1).ToList();
        var maxPct = windows.Max(w => w.Pct) * 100;
        return new SourceSnapshot
        {
            Title = "Kimi Code",
            Status = MapLevel(maxPct),
            Windows = windows,
        };
    }

    private static QuotaWindowData? MakeWindow(JsonNode? detail, bool isSession, double? durationSec = null, DateTime? resetFallback = null)
    {
        if (detail == null) return null;
        var used = J.Num(detail, UsedKeys);
        var limit = J.Num(detail, LimitKeys);
        var remaining = J.Num(detail, RemainKeys);
        if (used == null && limit != null && remaining != null) used = Math.Max(limit.Value - remaining.Value, 0);

        double? pct = null;
        if (used != null && limit > 0) pct = used / limit * 100;
        else if (limit > 0 && remaining != null) pct = (limit - remaining) / limit * 100;
        else pct = J.Num(detail, PctKeys);
        if (pct == null) return null;
        pct = J.ClampPct(pct.Value);

        // 整数粒度端点：优先展示绝对单位数，不足 1% 标注 <1%
        string usedText;
        if (used != null && limit > 0)
        {
            usedText = $"已用 {J.FmtNum(used.Value)}/{J.FmtNum(limit.Value)} 单位";
            if (used > 0 && pct < 1) usedText += "（<1%）";
        }
        else usedText = pct > 0 && pct < 1 ? "已用 <1%" : $"已用 {pct:0}%";

        return new QuotaWindowData
        {
            Label = isSession ? "5H" : "7D",
            Pct = pct.Value / 100,
            PercentText = pct.Value.ToString("0", CultureInfo.InvariantCulture) + "%",
            UsedText = usedText,
            ResetsAt = J.Date(detail, ResetKeys) ?? resetFallback,
            WindowSeconds = durationSec ?? (isSession ? 5 * 3600 : 7 * 24 * 3600),
        };
    }
}

// ─────────────────────────── 智谱 GLM Coding Plan（配额型） ───────────────────────────
// GET {host}/api/monitor/usage/quota/limit；国内 open.bigmodel.cn / 国际 api.z.ai
// 鉴权为裸 Key（不加 Bearer）；HTTP 200 + code=1000 表示鉴权失败
public sealed class ZhipuSource : MonitorSource
{
    public override string Id => "zhipu";
    public override string DisplayName => "智谱 GLM";
    public override string KeyHint => "Coding Plan Key · bigmodel.cn / z.ai（两版不通用）";
    public override (string, string)[] Regions => new[] { ("cn", "国内版 bigmodel.cn"), ("intl", "国际版 z.ai") };

    protected override string BuildUrl(SourceConfig sc) =>
        (sc.Region == "intl" ? "https://api.z.ai" : "https://open.bigmodel.cn") + "/api/monitor/usage/quota/limit";

    protected override void ApplyAuth(HttpRequestMessage req, string apiKey) =>
        req.Headers.TryAddWithoutValidation("Authorization", apiKey); // 裸 Key，无 Bearer 前缀

    protected override SourceSnapshot? Parse(JsonNode root, SourceConfig sc)
    {
        if (J.Num(root, "code") is 1000)
            throw new BusinessException("智谱鉴权失败，请检查 Key（国内版/国际版不通用，需与所选平台匹配）");
        if (J.Bool(root, "success") == false)
        {
            var msg = J.Str(root, "msg", "message", "error", "errorMessage", "error_message");
            throw new BusinessException("智谱: " + (msg.Length > 0 ? msg : "业务错误"));
        }

        var data = J.Obj(root, "data") ?? root as JsonObject;
        var limits = J.Arr(data, "limits", "limitInfos", "limit_infos", "windows");
        if (limits == null) return null;

        (double Pct, DateTime? Reset)? fiveHour = null, weekly = null;
        var unclassified = new List<(double Pct, DateTime? Reset)>();

        foreach (var entry in limits)
        {
            var type = J.Str(entry, "type", "limitType", "limit_type").ToLowerInvariant();
            if (type.Length > 0 && type != "tokens_limit" && type != "credit_limit") continue; // 跳过 MCP 月度等
            var pct = J.Num(entry, "percentage", "percent", "usedPercent", "used_percent", "usagePercentage", "usage_percentage", "utilization");
            if (pct == null)
            {
                var used = J.Num(entry, "used", "usedValue", "used_value");
                var limit = J.Num(entry, "limit", "limitValue", "limit_value", "total", "max");
                if (used != null && limit > 0) pct = used / limit * 100;
            }
            if (pct == null) continue;
            pct = J.ClampPct(pct.Value);
            var reset = J.Date(entry, "nextResetTime", "next_reset_time", "resetTime", "reset_time", "resetAt", "reset_at");
            var unit = J.Num(entry, "unit", "windowUnit", "window_unit");
            // unit 锚定分类：3=5H，6=周（不能按重置时间排序，周期末尾会标反）
            if (unit == 3 && fiveHour == null) fiveHour = (pct.Value, reset);
            else if (unit == 6 && weekly == null) weekly = (pct.Value, reset);
            else unclassified.Add((pct.Value, reset));
        }

        // 兜底：无重置时间优先归 5H，其余按重置升序填空槽
        foreach (var slot in unclassified.OrderBy(s => s.Reset.HasValue ? 1 : 0).ThenBy(s => s.Reset))
        {
            if (fiveHour == null) fiveHour = slot;
            else if (weekly == null) weekly = slot;
        }

        var windows = new List<QuotaWindowData>();
        if (fiveHour != null) windows.Add(MakeWindow("5H", fiveHour.Value, 5 * 3600));
        if (weekly != null) windows.Add(MakeWindow("7D", weekly.Value, 7 * 24 * 3600));
        if (windows.Count == 0) return null;

        return new SourceSnapshot
        {
            Title = "GLM Coding Plan",
            Status = MapLevel(windows.Max(w => w.Pct) * 100),
            Windows = windows,
        };
    }

    private static QuotaWindowData MakeWindow(string label, (double Pct, DateTime? Reset) w, double duration) => new()
    {
        Label = label,
        Pct = w.Pct / 100,
        PercentText = w.Pct.ToString("0.#", CultureInfo.InvariantCulture) + "%",
        UsedText = w.Pct > 0 && w.Pct < 1 ? "已用 <1%" : $"已用 {w.Pct.ToString("0.#", CultureInfo.InvariantCulture)}%",
        ResetsAt = w.Reset,
        WindowSeconds = duration,
    };
}

// ─────────────────────────── Zenmux（配额型） ───────────────────────────
// GET https://{zenmux.ai|zenmux.dev}/api/v1/management/subscription/detail（Management Key）
public sealed class ZenmuxSource : MonitorSource
{
    public override string Id => "zenmux";
    public override string DisplayName => "Zenmux";
    public override string KeyHint => "Management API Key（不是推理 Key）· zenmux.ai/platform/management";
    public override (string, string)[] Regions => new[] { ("ai", "zenmux.ai"), ("dev", "zenmux.dev") };
    protected override string? AuthFailHint =>
        "此处需要 Management API Key（在 zenmux.ai/platform/management 创建），不是调用模型的推理 Key（sk-ss-v1-…）";

    protected override string BuildUrl(SourceConfig sc) =>
        $"https://{(sc.Region == "dev" ? "zenmux.dev" : "zenmux.ai")}/api/v1/management/subscription/detail";

    protected override SourceSnapshot? Parse(JsonNode root, SourceConfig sc)
    {
        if (J.Bool(root, "success") != true)
        {
            var err = J.Obj(root, "error");
            throw new BusinessException("Zenmux: " + (J.Str(err, "message") is { Length: > 0 } m ? m : "未知错误"));
        }
        var data = J.Obj(root, "data");
        if (data == null) return null;

        var q5 = J.Obj(data, "quota_5_hour");
        var q7 = J.Obj(data, "quota_7_day");
        if (q5 == null || q7 == null) return null;

        var windows = new List<QuotaWindowData>
        {
            MakeWindow("5H", q5, 5 * 3600, null),
            MakeWindow("7D", q7, 7 * 24 * 3600, Projected7d(q5, q7)),
        };

        var metrics = new List<MetricCardData>();
        var monthly = J.Obj(data, "quota_monthly");
        if (monthly != null)
            metrics.Add(new MetricCardData
            {
                Title = "当月上限",
                Value = J.FmtNum(J.Num(monthly, "max_flows") ?? 0) + " flows",
                Detail = "$" + J.FmtNum(J.Num(monthly, "max_value_usd") ?? 0),
            });
        var rate = J.Num(data, "effective_usd_per_flow");
        if (rate != null)
            metrics.Add(new MetricCardData { Title = "汇率", Value = "$" + rate.Value.ToString("0.0000", CultureInfo.InvariantCulture), Detail = "per flow" });

        var status = J.Str(data, "account_status").ToLowerInvariant();
        var level = status is "suspended" or "banned" ? StatusLevel.Suspended : StatusLevel.Healthy;

        string? expiry = null;
        var plan = J.Obj(data, "plan");
        var expiresAt = J.Date(plan, "expires_at");
        if (expiresAt != null) expiry = "到期 " + expiresAt.Value.ToString("MM/dd");

        return new SourceSnapshot
        {
            Title = "Zenmux",
            Status = level,
            ExpiryText = expiry,
            Windows = windows,
            Metrics = metrics,
        };
    }

    private static double? Projected7d(JsonObject q5, JsonObject q7)
    {
        var max7 = J.Num(q7, "max_flows") ?? 0;
        if (max7 <= 0) return null;
        var projected = (J.Num(q7, "used_flows") ?? 0) + (J.Num(q5, "max_flows") ?? 0) - (J.Num(q5, "used_flows") ?? 0);
        return Math.Min(Math.Max(projected / max7, 0), 1);
    }

    private static QuotaWindowData MakeWindow(string label, JsonObject q, double duration, double? projected)
    {
        var pct = Math.Min(Math.Max(J.Num(q, "usage_percentage") ?? 0, 0), 1); // 0~1
        return new QuotaWindowData
        {
            Label = label,
            Pct = pct,
            PercentText = (pct * 100).ToString("0.00", CultureInfo.InvariantCulture) + "%",
            UsedText = $"{J.FmtNum(J.Num(q, "used_flows") ?? 0)}/{J.FmtNum(J.Num(q, "max_flows") ?? 0)} flows · " +
                       $"${J.FmtNum(J.Num(q, "used_value_usd") ?? 0)} / ${J.FmtNum(J.Num(q, "max_value_usd") ?? 0)}",
            ResetsAt = J.Date(q, "resets_at"),
            WindowSeconds = duration,
            ProjectedPct = projected,
        };
    }
}

// ─────────────────────────── Tavily（配额型） ───────────────────────────
// GET https://api.tavily.com/usage（官方收录；限流 10 次/10 分钟 → 客户端 60s 节流）
public sealed class TavilySource : MonitorSource
{
    public override string Id => "tavily";
    public override string DisplayName => "Tavily";
    public override string KeyHint => "API Key（tvly-…）· app.tavily.com";
    protected override double MinFetchInterval => 60;

    protected override string BuildUrl(SourceConfig sc) => "https://api.tavily.com/usage";

    protected override SourceSnapshot? Parse(JsonNode root, SourceConfig sc)
    {
        var account = J.Obj(root, "account");
        var key = J.Obj(root, "key");
        var used = J.Num(account, "plan_usage", "planUsage") ?? J.Num(key, "usage", "used");
        if (used == null) return null;
        var limit = J.Num(account, "plan_limit", "planLimit") ?? J.Num(key, "limit", "quota");
        var planName = J.Str(account, "current_plan", "currentPlan", "plan");
        var pct = limit > 0 ? J.ClampPct(used.Value / limit.Value * 100) : 0;

        var now = DateTime.Now;
        var nextMonth = new DateTime(now.Year, now.Month, 1).AddMonths(1);

        var window = new QuotaWindowData
        {
            Label = "1M",
            Pct = pct / 100,
            PercentText = pct.ToString("0.##", CultureInfo.InvariantCulture) + "%",
            UsedText = limit > 0
                ? $"已用 {J.FmtNum(used.Value)}/{J.FmtNum(limit.Value)} credits"
                : $"已用 {J.FmtNum(used.Value)} credits（无限制）",
            ResetsAt = nextMonth,
            WindowSeconds = 30 * 24 * 3600,
        };

        var metrics = new List<MetricCardData>();
        var paygo = J.Num(account, "paygo_usage", "paygoUsage");
        metrics.Add(new MetricCardData
        {
            Title = "当月套餐",
            Value = planName.Length > 0 ? planName : "—",
            Detail = paygo > 0 ? $"按量超额 {J.FmtNum(paygo.Value)} 次" : "本计费周期",
        });
        var src = account ?? key;
        var endpoints = new (string Key, string Name)[]
        {
            ("search_usage", "Search"), ("extract_usage", "Extract"), ("crawl_usage", "Crawl"),
            ("map_usage", "Map"), ("research_usage", "Research"),
        };
        var list = endpoints.Select(e => (Name: e.Name, Used: J.Num(src, e.Key)))
                            .Where(e => e.Used != null)
                            .OrderByDescending(e => e.Used!.Value).ToList();
        if (list.Count > 0)
        {
            var head = list[0];
            var rest = string.Join(" · ", list.Skip(1).Take(2).Select(e => $"{e.Name} {J.FmtNum(e.Used!.Value)}"));
            metrics.Add(new MetricCardData
            {
                Title = "端点消耗",
                Value = $"{head.Name} {J.FmtNum(head.Used!.Value)}",
                Detail = rest.Length > 0 ? rest : "credits",
            });
        }

        return new SourceSnapshot
        {
            Title = "Tavily",
            Status = MapLevel(pct),
            Windows = new() { window },
            Metrics = metrics,
        };
    }
}

// ─────────────────────────── OpenCode Go（配额型） ───────────────────────────
// GET https://opencode.ai/zen/go/v1/usage（与推理同 Key；5H/周/月三窗口）
public sealed class OpenCodeSource : MonitorSource
{
    public override string Id => "opencode";
    public override string DisplayName => "OpenCode Go";
    public override string KeyHint => "API Key（Go 订阅）· opencode.ai/auth";

    protected override string BuildUrl(SourceConfig sc) => "https://opencode.ai/zen/go/v1/usage";

    protected override SourceSnapshot? Parse(JsonNode root, SourceConfig sc)
    {
        var usage = J.Obj(root, "usage", "data") ?? root as JsonObject;
        var defs = new (string Label, string[] Aliases, double Duration)[]
        {
            ("5H", new[] { "rolling", "rollingWindow", "rolling_window", "5h", "fiveHour", "five_hour", "session" }, 5 * 3600),
            ("7D", new[] { "weekly", "weeklyWindow", "weekly_window", "7d", "week" }, 7 * 24 * 3600),
            ("1M", new[] { "monthly", "monthlyWindow", "monthly_window", "1m", "30d", "month" }, 30 * 24 * 3600),
        };
        var windows = new List<QuotaWindowData>();
        foreach (var (label, aliases, duration) in defs)
        {
            JsonObject? obj = null;
            foreach (var alias in aliases) { obj = J.Obj(usage, alias); if (obj != null) break; }
            if (obj == null) continue;
            var pct = J.Num(obj, "percent", "percentage", "usedPercent", "used_percent", "usagePercent");
            if (pct == null) continue;
            pct = J.ClampPct(pct.Value);
            windows.Add(new QuotaWindowData
            {
                Label = label,
                Pct = pct.Value / 100,
                PercentText = pct.Value.ToString("0.##", CultureInfo.InvariantCulture) + "%",
                ResetsAt = J.Date(obj, "resetsAt", "resets_at", "resetTime", "reset_time", "resetAt", "reset_at"),
                WindowSeconds = duration,
            });
        }
        if (windows.Count == 0) return null;
        return new SourceSnapshot
        {
            Title = "OpenCode Go",
            Status = MapLevel(windows.Max(w => w.Pct) * 100),
            Windows = windows,
        };
    }
}

// ─────────────────────────── StepFun Step Plan（配额型） ───────────────────────────
// GET {api.stepfun.com|api.stepfun.ai}/step_plan/v1/usage（schema_version=1 契约）
public sealed class StepFunSource : MonitorSource
{
    public override string Id => "stepfun";
    public override string DisplayName => "StepFun Step Plan";
    public override string KeyHint => "Step Plan Key · platform.stepfun.com/step-plan（国内/海外不通用）";
    public override (string, string)[] Regions => new[] { ("cn", "国内站 stepfun.com"), ("intl", "海外站 stepfun.ai") };

    protected override string BuildUrl(SourceConfig sc) =>
        (sc.Region == "intl" ? "https://api.stepfun.ai" : "https://api.stepfun.com") + "/step_plan/v1/usage";

    protected override SourceSnapshot? Parse(JsonNode root, SourceConfig sc)
    {
        if (J.Num(root, "schema_version") != 1)
            throw new BusinessException("StepFun 接口版本不支持（schema_version ≠ 1）");
        if (J.Str(root, "scope") != "personal_account")
            throw new BusinessException("StepFun 响应结构异常");

        var plan = J.Obj(root, "plan");
        var quota = J.Obj(root, "quota");
        var family = J.Str(plan, "family");
        var allowed = J.Bool(quota, "allowed") ?? false;
        var quotaState = J.Str(quota, "state");
        var reason = J.Str(quota, "reason");
        var planName = J.Str(plan, "name");

        string? note = null;
        if (quotaState == "partial") note = "部分额度桶取数失败，数据可能不完整";
        if (!allowed && reason.Length > 0) note = (note == null ? "" : note + "；") + reason;

        var windows = new List<QuotaWindowData>();
        var metrics = new List<MetricCardData>();

        if (family == "token")
        {
            var buckets = J.Arr(quota, "credit_buckets");
            if (buckets != null)
            {
                foreach (var b in buckets)
                {
                    var type = J.Str(b, "type");
                    if (type == "subscription")
                    {
                        double total = J.Num(b, "total") ?? 0;
                        double remaining = J.Num(b, "remaining") ?? 0;
                        double pct = J.Num(b, "used_percent") ?? (total > 0 ? J.ClampPct((total - remaining) / total * 100) : 0);
                        windows.Add(new QuotaWindowData
                        {
                            Label = "1M",
                            Pct = J.ClampPct(pct) / 100,
                            PercentText = pct.ToString("0.#", CultureInfo.InvariantCulture) + "%",
                            UsedText = $"剩余 {FmtCredits(remaining)} / 总 {FmtCredits(total)} Credits",
                            ResetsAt = J.Date(b, "resets_at_ms"),
                            WindowSeconds = 30 * 24 * 3600,
                        });
                    }
                    else if (type == "topup")
                    {
                        var expires = J.Date(b, "expires_at_ms");
                        metrics.Add(new MetricCardData
                        {
                            Title = "加油包",
                            Value = FmtCredits(J.Num(b, "remaining") ?? 0) + " Credits",
                            Detail = expires != null ? "到期 " + expires.Value.ToString("MM/dd") : null,
                        });
                    }
                }
            }
            if (windows.Count == 0) throw new BusinessException("StepFun 未返回月池额度数据");
        }
        else if (family == "coding")
        {
            var arr = J.Arr(quota, "windows");
            if (arr != null)
            {
                foreach (var w in arr)
                {
                    var wid = J.Str(w, "id");
                    if (wid != "five_hour" && wid != "weekly") continue;
                    bool isSession = wid == "five_hour";
                    var limited = J.Bool(w, "limited") ?? false;
                    var pct = J.Num(w, "used_percent") ?? 0;
                    windows.Add(new QuotaWindowData
                    {
                        Label = isSession ? "5H" : "7D",
                        Pct = limited ? J.ClampPct(pct) / 100 : 0,
                        PercentText = limited ? pct.ToString("0.#", CultureInfo.InvariantCulture) + "%" : "不限量",
                        ResetsAt = J.Date(w, "resets_at_ms"),
                        WindowSeconds = isSession ? 5 * 3600 : 7 * 24 * 3600,
                    });
                }
            }
            if (windows.Count == 0) throw new BusinessException("StepFun 未返回配额窗口");
        }
        else
        {
            throw new BusinessException("StepFun 未检测到 Step Plan 订阅");
        }

        var expiresAt = J.Date(J.Obj(plan, "subscription"), "expires_at_ms");
        return new SourceSnapshot
        {
            Title = "StepFun" + (planName.Length > 0 ? " · " + planName : " Step Plan"),
            Status = !allowed ? StatusLevel.Suspended : MapLevel(windows.Max(w => w.Pct) * 100),
            ExpiryText = expiresAt != null ? "到期 " + expiresAt.Value.ToString("MM/dd") : null,
            Note = note,
            Windows = windows,
            Metrics = metrics,
        };
    }

    /// <summary>Credits 量级换算 M（百万）展示，与官网一致（如 8,000M）</summary>
    private static string FmtCredits(double v) =>
        v >= 1_000_000
            ? (v / 1_000_000).ToString("#,0.#", CultureInfo.InvariantCulture) + "M"
            : v.ToString("#,0", CultureInfo.InvariantCulture);
}