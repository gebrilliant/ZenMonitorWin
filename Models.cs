using System.Windows.Media;

namespace ZenMonitorWin;

/// <summary>状态指示：正常 / 异常（错误）/ 已暂停（额度打满或被拒）</summary>
public enum StatusLevel { Healthy, Error, Suspended }

/// <summary>单个配额窗口的展示数据（pct 为 0~1）</summary>
public sealed class QuotaWindowData
{
    public string Label { get; init; } = "";          // 5H / 7D / 1M
    public double Pct { get; init; }                  // 0~1
    public string PercentText { get; init; } = "";    // 右侧百分比文案
    public string? UsedText { get; init; }            // 已用 xx/xx 单位（可选）
    public DateTime? ResetsAt { get; init; }
    public double WindowSeconds { get; init; }        // 窗口时长，用于时间进度标记
    public double? ProjectedPct { get; init; }        // 7 天预测（0~1，可选）
}

/// <summary>额外指标卡（套餐 / 汇率 / 端点消耗等）</summary>
public sealed class MetricCardData
{
    public string Title { get; init; } = "";
    public string Value { get; init; } = "";
    public string? Detail { get; init; }
}

/// <summary>统一快照：配额型 / 余额型</summary>
public sealed class SourceSnapshot
{
    public bool IsBalance { get; init; }
    public string Title { get; init; } = "";
    public StatusLevel Status { get; init; } = StatusLevel.Healthy;
    public string? ExpiryText { get; init; }
    public string? Note { get; init; }                 // 数据完整性等提示

    // 配额型
    public List<QuotaWindowData> Windows { get; init; } = new();
    public List<MetricCardData> Metrics { get; init; } = new();

    // 余额型
    public string CurrencySymbol { get; init; } = "¥";
    public string TotalText { get; init; } = "";
    public string? TodayUsageText { get; init; }
    public string? TodayUsageDetail { get; init; }
    public List<(string Label, string Value)> Breakdown { get; init; } = new();
}

/// <summary>业务级错误（服务端 success=false 等，透传真实原因）</summary>
public sealed class BusinessException : Exception
{
    public BusinessException(string message) : base(message) { }
}

/// <summary>品牌配色与徽章文字（不内嵌各平台商标图，用色块字母徽章标识）</summary>
public static class Brand
{
    public static Color ColorOf(string id) => id switch
    {
        "zenmux"   => System.Windows.Media.Color.FromRgb(0x1F, 0x29, 0x37),
        "deepseek" => System.Windows.Media.Color.FromRgb(0x4D, 0x6B, 0xFE),
        "kimi"     => System.Windows.Media.Color.FromRgb(0x16, 0x1B, 0x22),
        "zhipu"    => System.Windows.Media.Color.FromRgb(0x38, 0x59, 0xF8),
        "tavily"   => System.Windows.Media.Color.FromRgb(0x0E, 0x7A, 0x5F),
        "opencode" => System.Windows.Media.Color.FromRgb(0x11, 0x11, 0x11),
        "stepfun"  => System.Windows.Media.Color.FromRgb(0x00, 0x57, 0xFF),
        _          => System.Windows.Media.Color.FromRgb(0x60, 0x6C, 0x76),
    };

    public static string BadgeOf(string id) => id switch
    {
        "zenmux" => "Z", "deepseek" => "D", "kimi" => "K", "zhipu" => "智",
        "tavily" => "T", "opencode" => "O", "stepfun" => "阶", _ => "?",
    };

    /// <summary>自定义源徽章文字：名称首字符</summary>
    public static string CustomBadge(string name) =>
        string.IsNullOrWhiteSpace(name) ? "?" : name.Trim()[..1].ToUpperInvariant();

    /// <summary>自定义源配色：按 id 稳定取色</summary>
    public static Color CustomColor(string id)
    {
        var palette = new[]
        {
            Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0xD9, 0x77, 0x06),
            Color.FromRgb(0x08, 0x91, 0xB2), Color.FromRgb(0xDB, 0x27, 0x77),
            Color.FromRgb(0x65, 0xA3, 0x0D), Color.FromRgb(0x0E, 0x7A, 0x5F),
            Color.FromRgb(0x4D, 0x6B, 0xFE), Color.FromRgb(0x64, 0x74, 0x8B),
        };
        int hash = 0;
        foreach (var c in id) hash = hash * 31 + c;
        return palette[Math.Abs(hash) % palette.Length];
    }
}