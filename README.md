# NetPulse Ops — Concurrent Health Monitor & Log Anomaly Analyzer (.NET 9)

A zero-dependency **C# / .NET 9** operations toolkit combining a **concurrent HTTP health probe engine**, **incident lifecycle tracker**, **Prometheus `/metrics` exporter**, **structured log anomaly analyzer**, **Docker/Compose deployment**, **AWS CloudFormation IaC**, and an **L1/L2 IT Support Runbook**.

## Architecture

```mermaid
flowchart LR
    Targets["Configured HTTP Targets (config/targets.json)"] --> Prober["HealthProbeService (SemaphoreSlim + Task.WhenAll)"]
    Prober --> Incidents["Incident Manager (OPEN / RESOLVED)"]
    Prober --> Metrics["Prometheus /metrics Endpoint"]
    Logs["Access Logs (CLI or POST /api/logs/analyze)"] --> Analyzer["LogAnalyzerService (p50/p95 + Anomalies)"]
    Analyzer --> Alerts["HIGH_5XX_RATE | AUTH_BRUTE_FORCE | HIGH_LATENCY_SPIKE"]
```

## Key Features
- **Bounded Concurrent Probing**: Uses `SemaphoreSlim` + `Task.WhenAll` with per-target `CancellationTokenSource` timeouts and `Stopwatch` latency measurements.
- **Incident Lifecycle State Tracking**: Thread-safe `ConcurrentDictionary` opens an incident after consecutive failures hit the threshold (default: `2`) and automatically resolves it with duration calculation on recovery.
- **Actionable Log Anomaly Detection**: Parses structured access logs, calculates `2xx/4xx/5xx` buckets and `p50/p95/max` latency, and detects:
  - `HIGH_5XX_RATE` (> 5% server errors)
  - `AUTH_BRUTE_FORCE` (≥ 5 `401/403` from one IP)
  - `HIGH_LATENCY_SPIKE` (`p95 > 800 ms` or single request `> 1500 ms`)
- **Cloud & Ops Ready**: Multi-stage `Dockerfile`, `docker-compose.yml`, AWS CloudFormation template (`infra/aws-cloudformation.yaml` for ECS Fargate, CloudWatch Logs, IAM, SNS alerts), and [`docs/RUNBOOK.md`](docs/RUNBOOK.md).

## Quick Start

Requires **.NET 9 SDK**.

```bash
# Build solution (warnings treated as errors)
dotnet build NetPulseOps.sln

# Run automated C# test suite
dotnet run --project tests/NetPulseOps.Tests

# Run CLI log analyzer on included sample incident log
dotnet run --project src/NetPulseOps -- --analyze-logs sample-data/access.log

# JSON output mode for scripts / pipelines
dotnet run --project src/NetPulseOps -- --analyze-logs sample-data/access.log --json

# Start monitoring web service & Prometheus metrics endpoint
dotnet run --project src/NetPulseOps
```

## HTTP Endpoints
| Method | Path | Description |
|---|---|---|
| `GET` | `/health` | Service readiness probe |
| `GET` | `/metrics` | Prometheus exposition metrics (`netpulse_target_up`, latency, active incidents) |
| `GET` | `/api/status` | Latest health status of all monitored targets |
| `GET` | `/api/incidents` | Open and resolved incident history |
| `POST` | `/api/logs/analyze` | Analyze raw access log text and return JSON anomaly report |

## Docker

```bash
docker compose up --build
```

## License
MIT
