using System.Globalization;
using System.Text;
using NetPulseOps.Models;

namespace NetPulseOps.Services;

public static class PrometheusMetricsFormatter
{
    public static string Format(IReadOnlyList<TargetHealthSummary> statuses, int activeIncidents)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# HELP netpulse_target_up Whether the monitored HTTP target is healthy (1=up, 0=down).");
        sb.AppendLine("# TYPE netpulse_target_up gauge");
        foreach (var s in statuses)
        {
            var label = EscapeLabel(s.TargetName);
            sb.AppendLine($"netpulse_target_up{{target=\"{label}\"}} {(s.IsUp ? 1 : 0)}");
        }

        sb.AppendLine("# HELP netpulse_target_latency_ms Last measured probe latency in milliseconds.");
        sb.AppendLine("# TYPE netpulse_target_latency_ms gauge");
        foreach (var s in statuses)
        {
            var label = EscapeLabel(s.TargetName);
            sb.AppendLine(
                string.Create(CultureInfo.InvariantCulture, $"netpulse_target_latency_ms{{target=\"{label}\"}} {s.LastLatencyMs:F2}"));
        }

        sb.AppendLine("# HELP netpulse_active_incidents Number of currently open service incidents.");
        sb.AppendLine("# TYPE netpulse_active_incidents gauge");
        sb.AppendLine($"netpulse_active_incidents {activeIncidents}");

        return sb.ToString();
    }

    private static string EscapeLabel(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ");
}
