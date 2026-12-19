# NetPulse Ops — L1/L2 Support & Incident Triage Runbook

Practical troubleshooting guide for on-call IT Support, Service Desk, and Junior Cloud/DevOps engineers monitoring HTTP services with `netpulse-ops`.

## 1. First 5 Minutes — Triage Checklist
1. Check service overview: `GET /api/status` or scrape `/metrics`.
2. Check active incidents: `GET /api/incidents`.
3. Verify connectivity from the host machine:
   - **Windows PowerShell:** `Test-NetConnection -ComputerName api.internal -Port 443`
   - **Linux:** `curl -sS -o /dev/null -w "%{http_code} %{time_total}s\n" https://api.internal/health`
4. Run log anomaly analysis:
   `dotnet run --project src/NetPulseOps -- --analyze-logs sample-data/access.log`

## 2. Diagnostic Commands Cheatsheet
| Check | Linux CLI | Windows PowerShell |
|---|---|---|
| DNS lookup | `dig +short api.internal` | `Resolve-DnsName api.internal` |
| TCP port reachability | `nc -zv api.internal 443` | `Test-NetConnection api.internal -Port 443` |
| TLS certificate expiry | `openssl s_client -connect api.internal:443 </dev/null 2>/dev/null \| openssl x509 -noout -dates` | `curl.exe -vI https://api.internal` |
| Process / port listener | `ss -tulpn \| grep 8080` | `Get-NetTCPConnection -LocalPort 8080` |

## 3. Responding to Automated Log Anomalies
### `HIGH_5XX_RATE` (Severity: CRITICAL)
- **Meaning:** More than 5% of HTTP requests returned `5xx`.
- **Action:** Check recent deployments, database locks/connection pool exhaustion, and upstream gateway status (`502/503`). Roll back or restart only after capturing logs.

### `AUTH_BRUTE_FORCE` (Severity: HIGH)
- **Meaning:** Same client IP generated ≥ 5 `401/403` auth failures.
- **Action:** Confirm IP is not an internal monitor or NAT gateway with stale credentials. If external/malicious, rate-limit or block at WAF/firewall and notify Security.

### `HIGH_LATENCY_SPIKE` (Severity: WARNING)
- **Meaning:** `p95 > 800 ms` or individual requests exceeded `1500 ms`.
- **Action:** Identify slowest endpoints from the report, inspect CPU/memory saturation, and escalate slow SQL queries to Backend Engineering.

## 4. Escalation Template
```text
Incident ID: INC-XXXXXXXX
Severity: CRITICAL | HIGH | WARNING
Affected Service / URL: ...
Start Time (UTC): ...
Symptoms / Anomaly Code: ...
Checks Performed: DNS / TCP / HTTP / Logs
Current Impact: ...
Requested Action from L2/L3: ...
```
