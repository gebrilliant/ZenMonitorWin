using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ZenMonitorWin;

/// <summary>防御式 JSON 取值：多拼写兼容、字符串数字兼容、时间多格式兼容</summary>
public static class J
{
    public static double? Num(JsonNode? obj, params string[] keys)
    {
        if (obj is not JsonObject o) return null;
        foreach (var k in keys)
        {
            var v = NumOf(o[k]);
            if (v != null) return v;
        }
        return null;
    }

    /// <summary>单节点数值（兼容字符串数字）</summary>
    public static double? NumOf(JsonNode? v)
    {
        if (v is JsonValue jv)
        {
            if (jv.TryGetValue<double>(out var d) && double.IsFinite(d)) return d;
            if (jv.TryGetValue<string>(out var s) &&
                double.TryParse(s.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d2)) return d2;
        }
        return null;
    }

    public static string Str(JsonNode? obj, params string[] keys)
    {
        if (obj is not JsonObject o) return "";
        foreach (var k in keys)
        {
            var v = o[k];
            if (v is JsonValue jv && jv.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s)) return s;
        }
        return "";
    }

    public static bool? Bool(JsonNode? obj, params string[] keys)
    {
        if (obj is not JsonObject o) return null;
        foreach (var k in keys)
        {
            var v = BoolOf(o[k]);
            if (v != null) return v;
        }
        return null;
    }

    /// <summary>单节点布尔值（兼容字符串 "true"/"false"）</summary>
    public static bool? BoolOf(JsonNode? v)
    {
        if (v is JsonValue jv)
        {
            if (jv.TryGetValue<bool>(out var b)) return b;
            if (jv.TryGetValue<string>(out var s) && bool.TryParse(s.Trim(), out var b2)) return b2;
        }
        return null;
    }

    public static JsonObject? Obj(JsonNode? obj, params string[] keys)
    {
        if (obj is not JsonObject o) return null;
        foreach (var k in keys)
            if (o[k] is JsonObject child) return child;
        return null;
    }

    public static JsonArray? Arr(JsonNode? obj, params string[] keys)
    {
        if (obj is not JsonObject o) return null;
        foreach (var k in keys)
            if (o[k] is JsonArray arr) return arr;
        return null;
    }

    /// <summary>时间兼容：epoch 秒 / epoch 毫秒 / ISO8601（含小数秒与时区偏移）→ 本地时间</summary>
    public static DateTime? Date(JsonNode? obj, params string[] keys)
    {
        if (obj is not JsonObject o) return null;
        foreach (var k in keys)
        {
            var v = DateOf(o[k]);
            if (v != null) return v;
        }
        return null;
    }

    /// <summary>单节点时间值</summary>
    public static DateTime? DateOf(JsonNode? v)
    {
        if (v is not JsonValue jv) return null;
        if (jv.TryGetValue<double>(out var d) && d > 0) return FromEpoch(d);
        if (jv.TryGetValue<string>(out var s))
        {
            s = s.Trim();
            if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var e) && e > 0) return FromEpoch(e);
            if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind | DateTimeStyles.AllowWhiteSpaces, out var dto))
                return dto.LocalDateTime;
        }
        return null;
    }

    private static DateTime FromEpoch(double v) =>
        (v < 20_000_000_000 ? DateTimeOffset.FromUnixTimeSeconds((long)v)
                          : DateTimeOffset.FromUnixTimeMilliseconds((long)v)).LocalDateTime;

    public static double ClampPct(double percent) => Math.Min(Math.Max(percent, 0), 100);

    public static string FmtNum(double v) => v >= 10000 ? (v / 1000).ToString("0.##k", CultureInfo.InvariantCulture)
                                                        : v.ToString("0.##", CultureInfo.InvariantCulture);
}