using System.Text.Json;
using NetPulseOps.Models;
using NetPulseOps.Services;

namespace NetPulseOps;

public sealed class MonitorBackgroundService : BackgroundService
{
    private readonly HealthProbeService _probeService;
    private readonly IReadOnlyList<ServiceTarget> _targets;
    private readonly ILogger<MonitorBackgroundService> _logger;
    private readonly TimeSpan _interval;

    public MonitorBackgroundService(
        HealthProbeService probeService,
        IReadOnlyList<ServiceTarget> targets,
        ILogger<MonitorBackgroundService> logger,
        TimeSpan? interval = null)
    {
        _probeService = probeService;
        _targets = targets;
        _logger = logger;
        _interval = interval ?? TimeSpan.FromSeconds(15);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_targets.Count == 0)
        {
            _logger.LogInformation("No targets configured; skipping background probes.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var results = await _probeService.ProbeAllAsync(_targets, stoppingToken).ConfigureAwait(false);
                var upCount = results.Count(r => r.IsHealthy);
                _logger.LogInformation("Probe cycle finished: {Up}/{Total} targets healthy.", upCount, results.Count);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected error during probe cycle.");
            }

            await Task.Delay(_interval, stoppingToken).ConfigureAwait(false);
        }
    }
}

public partial class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static async Task<int> Main(string[] args)
    {
        // CLI mode: log analyzer
        var analyzeIdx = Array.IndexOf(args, "--analyze-logs");
        if (analyzeIdx >= 0)
        {
            if (analyzeIdx + 1 >= args.Length)
            {
                Console.Error.WriteLine("Usage: --analyze-logs <path-to-log-file> [--json]");
                return 2;
            }

            var logPath = ResolveRepoPath(args[analyzeIdx + 1]);
            if (!File.Exists(logPath))
            {
                Console.Error.WriteLine($"Log file not found: {args[analyzeIdx + 1]}");
                return 2;
            }

            var content = await File.ReadAllTextAsync(logPath);
            var report = new LogAnalyzerService().AnalyzeText(content);
            if (args.Contains("--json"))
            {
                Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
            }
            else
            {
                PrintHumanReport(logPath, report);
            }
            return 0;
        }

        // Web service mode
        var builder = WebApplication.CreateBuilder(args);
        var targetsPath = Environment.GetEnvironmentVariable("TARGETS_PATH") ?? Path.Combine("config", "targets.json");
        var targets = LoadTargets(targetsPath);

        builder.Services.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(10) });
        builder.Services.AddSingleton<IReadOnlyList<ServiceTarget>>(targets);
        builder.Services.AddSingleton<HealthProbeService>(sp =>
            new HealthProbeService(sp.GetRequiredService<HttpClient>(), failureThreshold: 2, maxConcurrency: 8));
        builder.Services.AddSingleton<LogAnalyzerService>();
        builder.Services.AddHostedService<MonitorBackgroundService>();

        var app = builder.Build();

        app.MapGet("/health", () => Results.Ok(new
        {
            status = "ok",
            service = "netpulse-ops",
            targetsConfigured = targets.Count,
            timestamp = DateTimeOffset.UtcNow
        }));

        app.MapGet("/metrics", (HealthProbeService probe) =>
        {
            var body = PrometheusMetricsFormatter.Format(probe.GetStatuses(), probe.GetOpenIncidents().Count);
            return Results.Text(body, "text/plain; version=0.0.4; charset=utf-8");
        });

        app.MapGet("/api/status", (HealthProbeService probe) => Results.Ok(new
        {
            targets = probe.GetStatuses(),
            activeIncidents = probe.GetOpenIncidents().Count
        }));

        app.MapGet("/api/incidents", (HealthProbeService probe) => Results.Ok(new
        {
            incidents = probe.GetAllIncidents()
        }));

        app.MapPost("/api/logs/analyze", async (HttpRequest request, LogAnalyzerService analyzer) =>
        {
            using var reader = new StreamReader(request.Body);
            var text = await reader.ReadToEndAsync();
            var report = analyzer.AnalyzeText(text);
            return Results.Ok(report);
        });

        await app.RunAsync();
        return 0;
    }

    private static string ResolveRepoPath(string path)
    {
        if (File.Exists(path)) return path;
        if (!Path.IsPathRooted(path))
        {
            var repoRelative = Path.GetFullPath(Path.Combine("..", "..", path));
            if (File.Exists(repoRelative)) return repoRelative;
        }
        return path;
    }

    private static IReadOnlyList<ServiceTarget> LoadTargets(string path)
    {
        var resolved = ResolveRepoPath(path);
        if (!File.Exists(resolved)) return [];
        var json = File.ReadAllText(resolved);
        var opts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        return JsonSerializer.Deserialize<List<ServiceTarget>>(json, opts) ?? [];
    }

    private static void PrintHumanReport(string path, LogAnalysisReport report)
    {
        Console.WriteLine($"=== NetPulse Ops Log Analysis: {path} ===");
        Console.WriteLine($"Lines: {report.TotalLines} (parsed: {report.ParsedLines}, malformed: {report.MalformedLines})");
        Console.WriteLine($"Status Buckets: 2xx={report.Status2xx} | 4xx={report.Status4xx} | 5xx={report.Status5xx}");
        Console.WriteLine($"Latency: p50={report.P50LatencyMs} ms | p95={report.P95LatencyMs} ms | max={report.MaxLatencyMs} ms");

        Console.WriteLine("\nTop Failing Endpoints:");
        foreach (var ep in report.TopFailingEndpoints)
            Console.WriteLine($"  - {ep.Endpoint}: {ep.Count} errors");

        Console.WriteLine("\nTop Error Client IPs:");
        foreach (var ip in report.TopErrorIps)
            Console.WriteLine($"  - {ip.IpAddress}: {ip.Count} errors");

        Console.WriteLine($"\nDetected Anomalies ({report.Anomalies.Count}):");
        foreach (var a in report.Anomalies)
            Console.WriteLine($"  [{a.Severity}] {a.Code}: {a.Summary} -> {a.Details}");
    }
}
