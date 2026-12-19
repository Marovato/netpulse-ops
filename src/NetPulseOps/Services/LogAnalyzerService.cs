using System.Globalization;
using NetPulseOps.Models;

namespace NetPulseOps.Services;

public sealed class LogAnalyzerService
{
    public LogAnalysisReport AnalyzeText(string rawLogText)
    {
        var lines = (rawLogText ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        var entries = new List<LogEntry>();
        var malformed = 0;

        foreach (var raw in lines)
        {
            var trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
                continue;

            if (TryParseLine(trimmed, out var entry))
            {
                entries.Add(entry!);
            }
            else
            {
                malformed++;
            }
        }

        return BuildReport(entries, malformed);
    }

    public static bool TryParseLine(string line, out LogEntry? entry)
    {
        entry = null;
        // Format: YYYY-MM-DDTHH:MM:SSZ LEVEL METHOD PATH STATUS LATENCY_MS IP MESSAGE...
        var parts = line.Split(' ', 8, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 7) return false;

        if (!DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts))
            return false;

        if (!int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var status))
            return false;

        if (!double.TryParse(parts[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var latencyMs) || latencyMs < 0)
            return false;

        var message = parts.Length >= 8 ? parts[7] : string.Empty;
        entry = new LogEntry(ts, parts[1], parts[2], parts[3], status, latencyMs, parts[6], message);
        return true;
    }

    private static LogAnalysisReport BuildReport(List<LogEntry> entries, int malformed)
    {
        var s2xx = entries.Count(e => e.StatusCode is >= 200 and < 300);
        var s4xx = entries.Count(e => e.StatusCode is >= 400 and < 500);
        var s5xx = entries.Count(e => e.StatusCode is >= 500 and < 600);

        var sortedLatencies = entries.Select(e => e.LatencyMs).OrderBy(v => v).ToList();
        var p50 = Percentile(sortedLatencies, 50);
        var p95 = Percentile(sortedLatencies, 95);
        var max = sortedLatencies.Count > 0 ? sortedLatencies[^1] : 0;

        var topFailingEndpoints = entries
            .Where(e => e.StatusCode >= 400)
            .GroupBy(e => e.Path)
            .Select(g => new EndpointCount(g.Key, g.Count()))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Endpoint, StringComparer.Ordinal)
            .Take(5)
            .ToList();

        var topErrorIps = entries
            .Where(e => e.StatusCode >= 400)
            .GroupBy(e => e.ClientIp)
            .Select(g => new IpCount(g.Key, g.Count()))
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.IpAddress, StringComparer.Ordinal)
            .Take(5)
            .ToList();

        var anomalies = new List<LogAnomaly>();

        if (entries.Count > 0)
        {
            var rate5xx = (double)s5xx / entries.Count;
            if (rate5xx > 0.05)
            {
                var top5xx = entries
                    .Where(e => e.StatusCode >= 500)
                    .GroupBy(e => e.Path)
                    .OrderByDescending(g => g.Count())
                    .FirstOrDefault();

                anomalies.Add(new LogAnomaly(
                    Code: "HIGH_5XX_RATE",
                    Severity: "CRITICAL",
                    Summary: $"Server error rate is {rate5xx * 100:F1}% ({s5xx}/{entries.Count} requests).",
                    Details: top5xx is null
                        ? "Inspect upstream dependencies and recent deployments."
                        : $"Top affected endpoint: {top5xx.Key} ({top5xx.Count()} errors)."));
            }
        }

        var bruteForceIps = entries
            .Where(e => e.StatusCode is 401 or 403)
            .GroupBy(e => e.ClientIp)
            .Where(g => g.Count() >= 5)
            .OrderByDescending(g => g.Count())
            .ToList();

        foreach (var group in bruteForceIps)
        {
            anomalies.Add(new LogAnomaly(
                Code: "AUTH_BRUTE_FORCE",
                Severity: "HIGH",
                Summary: $"IP {group.Key} triggered {group.Count()} auth failures (401/403).",
                Details: "Consider temporary IP rate-limiting or firewall block after triage."));
        }

        var slowCount = entries.Count(e => e.LatencyMs > 1500);
        if (p95 > 800 || slowCount > 0)
        {
            var slowest = entries.OrderByDescending(e => e.LatencyMs).First();
            anomalies.Add(new LogAnomaly(
                Code: "HIGH_LATENCY_SPIKE",
                Severity: "WARNING",
                Summary: $"Latency SLA breached (p95={p95:F1}ms, max={max:F1}ms, >1500ms requests={slowCount}).",
                Details: $"Slowest endpoint: {slowest.Path} ({slowest.LatencyMs:F0}ms)."));
        }

        return new LogAnalysisReport(
            TotalLines: entries.Count + malformed,
            ParsedLines: entries.Count,
            MalformedLines: malformed,
            Status2xx: s2xx,
            Status4xx: s4xx,
            Status5xx: s5xx,
            P50LatencyMs: Math.Round(p50, 2),
            P95LatencyMs: Math.Round(p95, 2),
            MaxLatencyMs: Math.Round(max, 2),
            TopFailingEndpoints: topFailingEndpoints,
            TopErrorIps: topErrorIps,
            Anomalies: anomalies);
    }

    private static double Percentile(List<double> sorted, int p)
    {
        if (sorted.Count == 0) return 0;
        var idx = Math.Min(sorted.Count - 1, (int)Math.Ceiling(p / 100.0 * sorted.Count) - 1);
        return sorted[Math.Max(0, idx)];
    }
}
