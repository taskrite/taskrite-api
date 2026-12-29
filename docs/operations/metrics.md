# TaskRite Metrics and Central Logging

## Strategy

TaskRite exposes vendor-neutral operational telemetry. Structured console logs remain the canonical log stream. The optional `/metrics` endpoint emits Prometheus-compatible text for customer-owned collectors. No commercial observability backend is required for startup.

## Configuration

Metrics are disabled by default:

```json
"Observability": {
  "Metrics": {
    "Enabled": false,
    "AllowPublic": false,
    "IncludeRuntime": true
  },
  "OpenTelemetry": {
    "Enabled": false,
    "Endpoint": ""
  }
}
```

Set `Observability__Metrics__Enabled=true` to expose `/metrics`. Keep `AllowPublic=false` unless a reverse proxy or private network policy protects the endpoint. The OpenTelemetry section is reserved as a vendor-neutral export boundary; this slice does not require an OTLP collector.

## Logs

Production uses JSON console logging with scopes. Development uses simple console output. Collect logs from stdout/stderr with Docker, systemd, IIS log forwarding, Promtail/Loki, Filebeat/Elastic, or a customer-owned collector. TaskRite does not deploy a central logging backend by itself.

Logs preserve `CorrelationId` from `X-Correlation-ID` and the ASP.NET `Activity` trace context where available. Do not put `UserId`, `ProductId`, URLs, tokens, or payloads into metric labels; keep those details in structured logs or restricted traces.

## Metrics

Current first-party metric families include:

- `taskrite_http_requests_total`
- `taskrite_http_request_duration_ms_count`
- `taskrite_http_request_duration_ms_sum`
- `taskrite_http_requests_active`
- `taskrite_health_checks_total`
- `taskrite_health_check_failures_total`
- `taskrite_signalr_connections_total`
- `taskrite_signalr_connections_active`
- `taskrite_auth_attempts_total`
- `taskrite_gitlab_requests_total`
- `taskrite_gitlab_request_duration_ms_count`
- `taskrite_runtime_process_working_set_bytes`
- `taskrite_runtime_gc_total_memory_bytes`
- `taskrite_runtime_thread_count`

Some business-operation metric methods are exported as stable instrumentation points before every call site is wired. New feature work should use these helpers rather than inventing metric names.

## Cardinality policy

Metric labels must stay low-cardinality. Allowed examples: `method`, `route`, `status`, `check`, `outcome`, `operation`, `worker`, `event_type`.

Forbidden labels include `UserId`, `ProductId`, `TaskId`, `GitLabConfigId`, `URL`, `CorrelationId`, `Email`, tokens, payload fields, destination URLs, and customer data.

## Privacy

Metrics never include request query strings, payloads, secrets, tokens, email addresses, TCKN/VKN values, or GitLab repository URLs.

## Incident use cases

API latency spike: inspect `taskrite_http_request_duration_ms_*` by route/status, then correlate logs using `CorrelationId`.

GitLab outage: inspect `taskrite_gitlab_requests_total` and duration metrics by operation/outcome, then review structured GitLab logs.

Readiness issue: inspect `/health/ready`, `taskrite_health_check_failures_total`, SQL logs, and schema readiness messages.

SignalR issue: inspect `taskrite_signalr_connections_active` and connection totals, then use hub logs by correlation/request context.

## Alert candidates

TaskRite does not include an alerting engine. Good external alert candidates are readiness unhealthy, 5xx rate, HTTP latency, GitLab external failure rate, and worker failure rate. Thresholds are deployment-specific and should be owned by the operator.

## Health vs metrics

Health endpoints answer whether the instance can serve traffic now. Metrics answer how the instance behaves over time. Keep both.


## Request and SQL measurement

HTTP measurement follows `Observability:Metrics:Enabled`; when disabled the request
middleware skips its timer and HTTP aggregates (unless SQL tracing is separately enabled).
The existing `/metrics` feature gate and local/public access rules are unchanged.
No deployment settings are changed by this feature.

`taskrite_http_endpoint_duration_ms` is a cumulative Prometheus histogram. Its labels
are the routing-owned template, a fixed HTTP method class, and 1xx–5xx/unknown status.
Unmatched paths use `unmatched`; templates are capped at 512 per process with `other`
overflow. The old request count/duration families remain available; legacy path-family
labels now use a fixed allowlist and `/other` fallback. Identical metric keys aggregate
by canonical label content rather than dictionary identity.

All new duration histograms use milliseconds: 1, 5, 10, 25, 50, 100, 250, 500, 1000,
2500, 5000, 10000, 30000, 60000, +Inf. Quantiles are bucket estimates, not exact
per-request percentiles. Example p95 (use 0.50/0.99 for p50/p99):

```promql
histogram_quantile(0.95, sum by (le, route, method) (rate(taskrite_http_endpoint_duration_ms_bucket[5m])))
```

SQL measurement is separately opt-in: `Observability__Sql__Enabled=true` (default false).
It uses Microsoft.Data.SqlClient 6.x typed DiagnosticListener events centrally for both
raw SqlCommand and Dapper paths, sync/async, without reading SQL text, parameters,
connection strings or exception messages. It does not change pooling, cancellation,
transactions, authorization, or SQL execution. No new package or agent is required.

- `taskrite_sql_commands_total{outcome}`: completed success/error/cancelled commands.
- `taskrite_sql_command_duration_ms_{bucket,count,sum}{outcome}`.
- `taskrite_sql_connection_opens_total{outcome}`.
- `taskrite_sql_connection_open_duration_ms_{bucket,count,sum}{outcome}`.
- `taskrite_sql_errors_total{operation,category}`: operation command/open; category sql/cancelled/other.
- `taskrite_sql_telemetry_dropped_total`: overflow or expired unmatched starts. Pending
  operations are capped at 8192, swept every minute, expired after five minutes.

Request-local SQL count, cumulative command duration, open count/duration and error
count are added as numeric `taskrite.sql.*` tags on the current ASP.NET Activity. This
retains the existing trace ID without adding it to metric labels. Parallel SQL duration
may exceed HTTP wall time. An Activity listener/exporter is required to retain trace
tags: the reserved OpenTelemetry settings alone do not export them. No command text,
exception message, user identity, request body or correlation ID is logged by this observer.

Coverage boundaries: provider events from this process only; command duration ends
when ExecuteReader/Scalar/NonQuery finishes, not when the caller drains an entire
reader. Connection-open duration includes pool acquisition and any connection/login
work, not an independently measured pure pool wait. Transactions, SqlBulkCopy, other
providers, server-side sub-statements/triggers, commands before hosted-service startup,
and out-of-process migration/tools are not separately counted. Background SQL contributes
to global metrics but not an HTTP request; work finishing after request disposal is not
retroactively attached. Missing end events are dropped rather than invented as success.
No production SQL latency or command trace has been collected.
