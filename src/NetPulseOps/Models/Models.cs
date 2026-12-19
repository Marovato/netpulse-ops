namespace NetPulseOps.Models;

public sealed record ServiceTarget(
    string Name,
    string Url,
    int ExpectedStatusCode = 200,
    int TimeoutMs = 3000);

public sealed record ProbeResult(
    string TargetName,
    string Url,
    bool IsHealthy,
    int? StatusCode,
    double LatencyMs,
    string? Error,
    DateTimeOffset CheckedAtUtc);

public sealed record IncidentRecord(
    string Id,
    string TargetName,
    string Url,
    string Status,
    string Reason,
    DateTimeOffset OpenedAtUtc,
    DateTimeOffset? ResolvedAtUtc,
    double? DurationSeconds);

public sealed record TargetHealthSummary(
    string TargetName,
    string Url,
    bool IsUp,
    int? LastStatusCode,
    double LastLatencyMs,
    int ConsecutiveFailures,
    string? LastError,
    DateTimeOffset LastCheckedUtc);

public sealed record LogEntry(
    DateTimeOffset TimestampUtc,
    string Level,
    string Method,
    string Path,
    int StatusCode,
    double LatencyMs,
    string ClientIp,
    string Message);

public sealed record LogAnomaly(
    string Code,
    string Severity,
    string Summary,
    string Details);

public sealed record EndpointCount(string Endpoint, int Count);
public sealed record IpCount(string IpAddress, int Count);

public sealed record LogAnalysisReport(
    int TotalLines,
    int ParsedLines,
    int MalformedLines,
    int Status2xx,
    int Status4xx,
    int Status5xx,
    double P50LatencyMs,
    double P95LatencyMs,
    double MaxLatencyMs,
    IReadOnlyList<EndpointCount> TopFailingEndpoints,
    IReadOnlyList<IpCount> TopErrorIps,
    IReadOnlyList<LogAnomaly> Anomalies);
