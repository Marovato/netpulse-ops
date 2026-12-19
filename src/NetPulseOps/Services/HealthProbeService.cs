using System.Collections.Concurrent;
using System.Diagnostics;
using NetPulseOps.Models;

namespace NetPulseOps.Services;

public sealed class HealthProbeService
{
    private readonly HttpClient _httpClient;
    private readonly int _failureThreshold;
    private readonly int _maxConcurrency;

    private readonly ConcurrentDictionary<string, TargetHealthSummary> _latest = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, IncidentRecord> _openIncidents = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<IncidentRecord> _incidentHistory = new();
    private readonly object _incidentLock = new();

    public HealthProbeService(HttpClient httpClient, int failureThreshold = 2, int maxConcurrency = 8)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _failureThreshold = Math.Max(1, failureThreshold);
        _maxConcurrency = Math.Max(1, maxConcurrency);
    }

    public async Task<IReadOnlyList<ProbeResult>> ProbeAllAsync(IEnumerable<ServiceTarget> targets, CancellationToken ct = default)
    {
        using var gate = new SemaphoreSlim(_maxConcurrency);
        var tasks = targets.Select(async target =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var result = await ProbeSingleAsync(target, ct).ConfigureAwait(false);
                UpdateState(result);
                return result;
            }
            finally
            {
                gate.Release();
            }
        });

        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public async Task<ProbeResult> ProbeSingleAsync(ServiceTarget target, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(100, target.TimeoutMs)));

        try
        {
            using var response = await _httpClient.GetAsync(target.Url, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            var status = (int)response.StatusCode;
            var healthy = status == target.ExpectedStatusCode;
            return new ProbeResult(
                target.Name,
                target.Url,
                healthy,
                status,
                Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                healthy ? null : $"Expected HTTP {target.ExpectedStatusCode}, received {status}",
                DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            return new ProbeResult(
                target.Name,
                target.Url,
                false,
                null,
                Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                $"Request timed out after {target.TimeoutMs}ms",
                DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ProbeResult(
                target.Name,
                target.Url,
                false,
                null,
                Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                ex.Message,
                DateTimeOffset.UtcNow);
        }
    }

    private void UpdateState(ProbeResult result)
    {
        lock (_incidentLock)
        {
            var prevFailures = _latest.TryGetValue(result.TargetName, out var existing)
                ? existing.ConsecutiveFailures
                : 0;

            var nextFailures = result.IsHealthy ? 0 : prevFailures + 1;

            _latest[result.TargetName] = new TargetHealthSummary(
                result.TargetName,
                result.Url,
                result.IsHealthy,
                result.StatusCode,
                result.LatencyMs,
                nextFailures,
                result.Error,
                result.CheckedAtUtc);

            if (!result.IsHealthy && nextFailures >= _failureThreshold && !_openIncidents.ContainsKey(result.TargetName))
            {
                var incident = new IncidentRecord(
                    Id: $"INC-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}",
                    TargetName: result.TargetName,
                    Url: result.Url,
                    Status: "OPEN",
                    Reason: result.Error ?? "Probe failed",
                    OpenedAtUtc: result.CheckedAtUtc,
                    ResolvedAtUtc: null,
                    DurationSeconds: null);

                _openIncidents[result.TargetName] = incident;
            }
            else if (result.IsHealthy && _openIncidents.TryRemove(result.TargetName, out var open))
            {
                var duration = Math.Max(0, Math.Round((result.CheckedAtUtc - open.OpenedAtUtc).TotalSeconds, 2));
                var resolved = open with
                {
                    Status = "RESOLVED",
                    ResolvedAtUtc = result.CheckedAtUtc,
                    DurationSeconds = duration
                };
                _incidentHistory.Enqueue(resolved);
            }
        }
    }

    public IReadOnlyList<TargetHealthSummary> GetStatuses() =>
        _latest.Values.OrderBy(t => t.TargetName, StringComparer.OrdinalIgnoreCase).ToList();

    public IReadOnlyList<IncidentRecord> GetOpenIncidents() =>
        _openIncidents.Values.OrderByDescending(i => i.OpenedAtUtc).ToList();

    public IReadOnlyList<IncidentRecord> GetAllIncidents()
    {
        var open = _openIncidents.Values.ToList();
        var closed = _incidentHistory.ToArray();
        return open.Concat(closed).OrderByDescending(i => i.OpenedAtUtc).ToList();
    }
}
