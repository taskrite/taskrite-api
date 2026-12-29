# Owned controller/SQL performance harness

No production `Program`, WebApplication builder, Kestrel, HTTP client, worker,
dotenv, appsettings or environment configuration provider is started/loaded.
This is a direct **TasksController.GetSummary + response serialization** slice,
using the actual DTO, business-timestamp converters and existing
TaskRiteMetricsMiddleware/SqlPerformanceObserver. It excludes routing, MVC filters,
JWT/session middleware, sockets and client network latency. It is not a full HTTP
API load test or an authorization test.

Build from the backend root:

```powershell
dotnet build Tests/TaskRite.Api.ApiPerformance/TaskRite.Api.ApiPerformance.csproj -c Release -p:UseAppHost=false
dotnet Tests/TaskRite.Api.ApiPerformance/bin/Release/net10.0/TaskRite.Api.ApiPerformance.dll synthetic
```

`synthetic` uses an in-memory query implementation, 100/1,000/10,000 task fixtures,
pages of at most 250, and a fixed synthetic identity. Its output says
`sqlMeasured:false`; SQL counts/durations are zero, never evidence of SQL speed.
The controller itself is real. MemoryStream response buffering is part of this
harness's allocation and GC overhead; it does not model Kestrel buffer pooling.

Each case records a first invocation, 5 warmups and 100 measured calls. First
invocation is NOT a cold server/SQL-cache experiment. Configured concurrency is
1/5/10. `--include-25` adds 25 only with >=4 logical processors and >=1 GiB runtime
memory availability. Peak observed in-flight concurrency is reported separately;
the scheduler need not reach the configured maximum. This is not a user-session
simulation. p50/p95/p99 are nearest-rank sample percentiles; 100 observations are
insufficient to establish production tail-latency SLOs.

Output includes response bytes, errors, request SQL command count/total SQL time,
batch process allocation, process CPU, generation 0/1/2 collection deltas and a
working-set snapshot. Process allocation is batch-scoped, not per-request thread
allocation; native allocations and peak working set are not measured. Activity
tags retain only SQL counts/durations. Metric labels use a fixed route template,
method and status class; payload/claim/query/connection values are never labels.
Only positive fixture cases are measured. Any failed request aborts nonzero;
the successful-case error counter is not an endpoint error-rate load experiment.

## Native-owned real SQL mode

```text
dotnet TaskRite.Api.ApiPerformance.dll owned-sql <fixtureProductId> <fixtureUserId> <expectedTaskCount> [--include-25]
```

This command MUST run inside the existing signed `DockerAdmission` environment
with the **current entry assembly's** artifact/PID/namespace grant. A VSTest grant,
loopback hostname, env boolean, container name or arbitrary connection string is
not accepted. The runner must attest/include this new entry assembly in its
read-only artifact image; this README does not issue grants or start a container.

Before any connection it calls DockerTestEnvironment.Require, obtains only the
signed run's RootConnection and verifies actual DB catalog/host/run/nonce. Every
measured request revalidates the process grant. No URL/connection-string parameter
exists. Missing admission fails nonzero and never falls back to synthetic mode.
No production host configuration is loaded, even if inherited environment settings
contain connection strings.

The signed disposable catalog must already contain the current schema and a
synthetic product/user membership with exactly the declared 1–10,000 nondeleted
tasks. This executable does not create schemas, run migrations, seed data, clear
SQL caches, create indexes or modify rows. Fixture preparation must be a separately
reviewed disposable-environment operation under the existing test lifecycle.
Scope/count/page mismatch or any controller/storage failure aborts nonzero. Only
summary reads and native ownership identity SELECTs are issued by this executable.

Owned mode measures real TaskListQueryService/Dapper reads plus controller/JSON
work. It still excludes JWT/session/routing/network latency; do not call it full
API latency. Other dashboard/chat/report workloads, actual execution plans and
full authenticated HTTP acceptance need the existing admitted integration host.
No native positive acceptance was available on the Windows development machine.
