using System.Net;
using System.Net.Sockets;
using System.Text;
using NetPulseOps.Models;
using NetPulseOps.Services;

int passed = 0;
int failed = 0;

void AssertTrue(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException($"Assertion failed: {message}");
}

void AssertEqual<T>(T expected, T actual, string message)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Assertion failed ({message}): expected '{expected}', got '{actual}'");
}

async Task RunTestAsync(string name, Func<Task> fn)
{
    try
    {
        await fn();
        passed++;
        Console.WriteLine($"[PASS] {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"[FAIL] {name} -> {ex.Message}");
    }
}

static (TcpListener Listener, CancellationTokenSource Cts) StartStubServer(Func<(int Status, string Body, int DelayMs)> handler, out string baseUrl)
{
    var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    baseUrl = $"http://127.0.0.1:{port}/";
    var cts = new CancellationTokenSource();

    _ = Task.Run(async () =>
    {
        while (!cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cts.Token);
            }
            catch
            {
                break;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    using (client)
                    using (var stream = client.GetStream())
                    {
                        var buffer = new byte[1024];
                        _ = await stream.ReadAsync(buffer, cts.Token);
                        var (status, body, delayMs) = handler();
                        if (delayMs > 0) await Task.Delay(delayMs, cts.Token);
                        var reason = status == 200 ? "OK" : status == 503 ? "Service Unavailable" : "Status";
                        var bodyBytes = Encoding.UTF8.GetBytes(body);
                        var response = $"HTTP/1.1 {status} {reason}\r\nContent-Type: text/plain\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
                        var headerBytes = Encoding.ASCII.GetBytes(response);
                        await stream.WriteAsync(headerBytes, cts.Token);
                        await stream.WriteAsync(bodyBytes, cts.Token);
                        await stream.FlushAsync(cts.Token);
                    }
                }
                catch
                {
                    // Client may have timed out and closed the connection intentionally.
                }
            });
        }
    });

    return (listener, cts);
}

await RunTestAsync("Concurrent probe checks healthy, unhealthy 503, and timeout targets", async () =>
{
    var okServer = StartStubServer(() => (200, "ok", 0), out var okUrl);
    var badServer = StartStubServer(() => (503, "down", 0), out var badUrl);
    var slowServer = StartStubServer(() => (200, "slow", 800), out var slowUrl);

    try
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        var service = new HealthProbeService(http, failureThreshold: 2, maxConcurrency: 4);
        var targets = new[]
        {
            new ServiceTarget("healthy-api", okUrl, 200, 1500),
            new ServiceTarget("failing-api", badUrl, 200, 1500),
            new ServiceTarget("slow-api", slowUrl, 200, 200)
        };

        var results = await service.ProbeAllAsync(targets);
        AssertEqual(3, results.Count, "probe result count");

        var ok = results.Single(r => r.TargetName == "healthy-api");
        var bad = results.Single(r => r.TargetName == "failing-api");
        var slow = results.Single(r => r.TargetName == "slow-api");

        AssertTrue(ok.IsHealthy && ok.StatusCode == 200, $"healthy-api should be healthy (status={ok.StatusCode}, err={ok.Error})");
        AssertTrue(!bad.IsHealthy && bad.StatusCode == 503, $"failing-api should fail with 503 (status={bad.StatusCode}, err={bad.Error})");
        AssertTrue(!slow.IsHealthy && (slow.Error?.Contains("timed out") ?? false), $"slow-api should time out (status={slow.StatusCode}, err={slow.Error})");
    }
    finally
    {
        okServer.Cts.Cancel();
        badServer.Cts.Cancel();
        slowServer.Cts.Cancel();
        okServer.Listener.Stop();
        badServer.Listener.Stop();
        slowServer.Listener.Stop();
    }
});

await RunTestAsync("Incident manager opens incident on threshold=2 and resolves on recovery", async () =>
{
    int statusCode = 503;
    var server = StartStubServer(() => (statusCode, "state", 0), out var url);
    try
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        var service = new HealthProbeService(http, failureThreshold: 2, maxConcurrency: 2);
        var target = new[] { new ServiceTarget("orders-api", url, 200, 1000) };

        await service.ProbeAllAsync(target);
        AssertEqual(0, service.GetOpenIncidents().Count, "1st failure should not open incident yet");

        await service.ProbeAllAsync(target);
        AssertEqual(1, service.GetOpenIncidents().Count, "2nd failure should open incident");
        AssertEqual("OPEN", service.GetOpenIncidents()[0].Status, "incident status should be OPEN");

        statusCode = 200;
        await Task.Delay(25);
        await service.ProbeAllAsync(target);
        AssertEqual(0, service.GetOpenIncidents().Count, "recovery should close open incident");

        var all = service.GetAllIncidents();
        AssertEqual(1, all.Count, "resolved incident retained in history");
        AssertEqual("RESOLVED", all[0].Status, "status should be RESOLVED");
        AssertTrue(all[0].DurationSeconds is >= 0, "duration should be non-negative");
    }
    finally
    {
        server.Cts.Cancel();
        server.Listener.Stop();
    }
});

await RunTestAsync("Log parser counts valid and malformed lines accurately", () =>
{
    var sample = """
        # comment line should be ignored
        2026-12-18T10:00:01Z INFO GET /health 200 12.5 10.0.0.1 ok
        not-a-valid-log-line
        2026-12-18T10:00:02Z WARN GET /api/orders 200 50.0 10.0.0.2 ok
        """;

    var report = new LogAnalyzerService().AnalyzeText(sample);
    AssertEqual(3, report.TotalLines, "total lines");
    AssertEqual(2, report.ParsedLines, "parsed lines");
    AssertEqual(1, report.MalformedLines, "malformed lines");
    AssertEqual(2, report.Status2xx, "2xx bucket");
    return Task.CompletedTask;
});

await RunTestAsync("Log analyzer computes p50/p95 and flags HIGH_5XX_RATE, AUTH_BRUTE_FORCE, HIGH_LATENCY_SPIKE", () =>
{
    var lines = new List<string>();
    for (int i = 0; i < 10; i++)
        lines.Add($"2026-12-18T10:00:{i:D2}Z INFO GET /health 200 {20 + i} 10.0.0.1 ok");
    for (int i = 0; i < 3; i++)
        lines.Add($"2026-12-18T10:01:{i:D2}Z ERROR POST /api/orders 502 180 10.0.0.2 bad-gateway");
    for (int i = 0; i < 6; i++)
        lines.Add($"2026-12-18T10:02:{i:D2}Z WARN POST /api/auth/login 401 40 203.0.113.45 invalid-pass");
    lines.Add("2026-12-18T10:03:00Z WARN GET /api/reports 200 2200 10.0.0.9 slow-query");

    var report = new LogAnalyzerService().AnalyzeText(string.Join('\n', lines));
    AssertEqual(20, report.ParsedLines, "parsed count");
    AssertEqual(3, report.Status5xx, "5xx count");
    AssertEqual(6, report.Status4xx, "4xx count");
    AssertTrue(report.P50LatencyMs > 0 && report.P95LatencyMs >= report.P50LatencyMs, "valid percentiles");
    AssertEqual(2200, report.MaxLatencyMs, "max latency");

    var codes = report.Anomalies.Select(a => a.Code).ToHashSet();
    AssertTrue(codes.Contains("HIGH_5XX_RATE"), "should detect HIGH_5XX_RATE");
    AssertTrue(codes.Contains("AUTH_BRUTE_FORCE"), "should detect AUTH_BRUTE_FORCE");
    AssertTrue(codes.Contains("HIGH_LATENCY_SPIKE"), "should detect HIGH_LATENCY_SPIKE");
    return Task.CompletedTask;
});

await RunTestAsync("Log analyzer emits zero anomalies for clean traffic", () =>
{
    var clean = string.Join('\n', Enumerable.Range(1, 20)
        .Select(i => $"2026-12-18T10:00:{i:D2}Z INFO GET /health 200 {10 + i} 10.0.0.1 ok"));
    var report = new LogAnalyzerService().AnalyzeText(clean);
    AssertEqual(0, report.Anomalies.Count, "clean logs should produce no anomalies");
    return Task.CompletedTask;
});

await RunTestAsync("Prometheus formatter produces valid HELP, TYPE, and metric lines", () =>
{
    var statuses = new[]
    {
        new TargetHealthSummary("orderflow", "http://127.0.0.1:3000/health", true, 200, 14.25, 0, null, DateTimeOffset.UtcNow),
        new TargetHealthSummary("billing", "http://127.0.0.1:4000/health", false, 503, 120.5, 2, "503", DateTimeOffset.UtcNow)
    };

    var output = PrometheusMetricsFormatter.Format(statuses, activeIncidents: 1);
    AssertTrue(output.Contains("# TYPE netpulse_target_up gauge"), "missing metric TYPE");
    AssertTrue(output.Contains("netpulse_target_up{target=\"orderflow\"} 1"), "missing healthy gauge");
    AssertTrue(output.Contains("netpulse_target_up{target=\"billing\"} 0"), "missing down gauge");
    AssertTrue(output.Contains("netpulse_target_latency_ms{target=\"orderflow\"} 14.25"), "missing latency gauge");
    AssertTrue(output.Contains("netpulse_active_incidents 1"), "missing incident gauge");
    return Task.CompletedTask;
});

Console.WriteLine($"\nTest Summary: {passed} passed, {failed} failed.");
return failed > 0 ? 1 : 0;
