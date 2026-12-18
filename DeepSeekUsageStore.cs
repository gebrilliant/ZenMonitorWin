using System.IO;
using System.Text.Json;

namespace ZenMonitorWin;

/// <summary>
/// DeepSeek 今日用量本地统计：官方无按时间段查询用量的接口，
/// 以当日首次采样余额为基线，今日用量 ≈ 基线 − 当前余额。
/// 余额上升（充值/赠金）时重置基线；Key 更换自动清空历史；保留 7 天。
/// </summary>
public sealed class DeepSeekUsageStore
{
    public sealed class DailySample
    {
        public double Baseline { get; set; }
        public DateTime BaselineTime { get; set; }
        public double Latest { get; set; }
        public DateTime LatestTime { get; set; }
    }

    private sealed class StoreData
    {
        public string Fingerprint { get; set; } = "";
        public Dictionary<string, DailySample> Samples { get; set; } = new();
    }

    private static string StorePath => Path.Combine(AppConfig.DataDir, "deepseek_usage.json");

    private StoreData Load()
    {
        try
        {
            if (File.Exists(StorePath))
                return JsonSerializer.Deserialize<StoreData>(File.ReadAllText(StorePath)) ?? new();
        }
        catch { }
        return new();
    }

    private void Save(StoreData data)
    {
        try { File.WriteAllText(StorePath, JsonSerializer.Serialize(data)); } catch { }
    }

    public void Record(double total, string keyFingerprint)
    {
        var data = Load();
        if (data.Fingerprint != keyFingerprint)
        {
            data.Fingerprint = keyFingerprint;
            data.Samples.Clear();
        }

        var now = DateTime.Now;
        var dayKey = now.ToString("yyyy-MM-dd");
        if (data.Samples.TryGetValue(dayKey, out var sample))
        {
            if (total > sample.Baseline)
            {
                // 充值/赠金到账：重置基线，用量归零重新累计
                sample.Baseline = total; sample.BaselineTime = now;
                sample.Latest = total; sample.LatestTime = now;
            }
            else { sample.Latest = total; sample.LatestTime = now; }
        }
        else
        {
            data.Samples[dayKey] = new DailySample
            { Baseline = total, BaselineTime = now, Latest = total, LatestTime = now };
        }

        // 清理保留期外的历史
        var cutoff = now.AddDays(-7).Date;
        foreach (var k in data.Samples.Keys.ToList())
            if (!DateTime.TryParse(k, out var d) || d < cutoff) data.Samples.Remove(k);

        Save(data);
    }

    public (double Usage, DateTime Since)? TodayStats()
    {
        var data = Load();
        if (!data.Samples.TryGetValue(DateTime.Now.ToString("yyyy-MM-dd"), out var s)) return null;
        return (Math.Max(0, s.Baseline - s.Latest), s.BaselineTime);
    }
}