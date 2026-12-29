# TaskRite Production Observability

TaskRite uses the built-in `Microsoft.Extensions.Logging` pipeline and writes
application logs through the configured ASP.NET Core providers. The baseline is
vendor-neutral and works for on-prem deployments without a SaaS APM dependency.

## Correlation ID

Every HTTP request receives an `X-Correlation-ID` response header with a new ID,
which is also `HttpContext.TraceIdentifier`. A value sent by the client is not reused.

Ask users to include this value when reporting a `500` or unexpected API result.
Search logs for:

- `CorrelationId`
- `RequestMethod`
- `RequestPath`
- `UserId` when available in the current request context

## Health Endpoints

- `/health/live` answers whether the API process is running.
- `/health/ready` checks readiness dependencies, including SQL Server. RabbitMQ is
  included only when `Messaging:Provider` is configured as `RabbitMQ`.

Health responses include check names, status, and safe descriptions only. They do
not expose connection strings, credentials, tokens, or host secrets.

## Structured Field Vocabulary

Prefer these field names in operational logs:

- `CorrelationId`
- `UserId`
- `AccountId`
- `ProductId`
- `EntityId`
- `Operation`
- `DeliveryId`
- `GitLabConfigId`
- `WorkerName`

Avoid dumping request bodies, response bodies, all headers, authorization values,
JWTs, refresh tokens, PATs, payment
credentials, TCKN, or VKN values.

## Incident: User Reports A 500

1. Ask the user or frontend logs for `X-Correlation-ID`.
2. Search API logs for `CorrelationId=<value>`.
3. Inspect `RequestMethod`, `RequestPath`, `UserId`, status, and `FailureType`. Messages and stacks of exceptions are not logged, because
   they can contain user data. `FailureType` is the exception type, with the SQL Server
   error number for database errors.
4. If the request touches a product operation, continue with the operation log's
   `ProductId`, `EntityId`, or module-specific fields.

## Incident: GitLab Branch Missing

1. Search by task or product context: `TaskId`, `ProductId`, and branch name.
2. Use `CorrelationId` from the triggering request when available.
3. Inspect GitLab logs for configuration, authorization, remote HTTP, timeout, or
   reconciliation failure fields.
4. Never log or search for PAT values directly.

