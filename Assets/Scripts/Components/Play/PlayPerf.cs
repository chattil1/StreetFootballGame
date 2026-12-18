using System.Collections.Generic;
using System.Diagnostics;

/// <summary>
/// Diagnostic: time spent in each game script's Update / LateUpdate / FixedUpdate, so the snap check can say which
/// script (if any) is making the frame slow.
/// </summary>
public static class PlayPerf
{
    static readonly Dictionary<string, long> ticks = new Dictionary<string, long>();

    public static long Now => Stopwatch.GetTimestamp();

    public static void Add(string bucket, long startTimestamp)
    {
        long spent = Stopwatch.GetTimestamp() - startTimestamp;
        ticks.TryGetValue(bucket, out long total);
        ticks[bucket] = total + spent;
    }

    public static void Reset() => ticks.Clear();

    /// <summary>"name 12.3 ms/frame, ..." for frames frames.</summary>
    public static string Report(int frames)
    {
        var parts = new List<string>();
        double total = 0;
        foreach (var kv in ticks)
        {
            double ms = kv.Value * 1000.0 / Stopwatch.Frequency / System.Math.Max(1, frames);
            total += ms;
            parts.Add($"{kv.Key} {ms:F1}");
        }
        parts.Sort();
        return $"scripts {total:F1} ms/frame ({string.Join(", ", parts)})";
    }
}
