# Realtime authorization revocation

By default the API keeps presence and call state in memory and delivers realtime events inside one process.

## One instance

In SaaS mode a SQL session lock allows one API instance per database. A second instance refuses to start. The lock is
checked before group joins, publishes and revocations. When its connection is lost the instance takes the lock again;
while another instance holds it, realtime calls fail and `/health/ready` reports `realtime` as unhealthy. The SQL login
must be allowed to use `sp_getapplock` and `APPLOCK_MODE`. In Enterprise mode the lock is not used.

## Several instances

Set `Deployment__MultiInstance=true` to run several instances on one database. The API refuses to start unless all of
these hold:

| Setting | Value |
| --- | --- |
| `Realtime__Backplane` | `Redis` |
| `Realtime__Redis__ConnectionString` | address of the Redis server |
| `DataProtection__KeyRingPath` | a folder shared by every instance |
| `Storage__Provider` | `R2` |
| `CLOUDFLARE_TURN_ENABLED` | not `true`; voice calls work with one instance only |

`Realtime__Redis__Environment` separates installations that share a Redis server. Its default is `ASPNETCORE_ENVIRONMENT`.

## Behaviour

Deploy by stopping the old API before starting the updated one; an older binary
does not participate in the lease. Verify the actual topology in the deployment
review. This change does not configure or deploy production.

Product/chat membership writes, fresh SQL group joins and group publish enqueueing
are ordered by one process-wide gate. Product removal revokes product, chat
and scoped-call group memberships for every connection of the
user. Chat removal preserves other valid groups. Call owner/direct payloads are
also checked against current chat membership. Every group send rechecks authority
without the product cache. Cleanup continues after a caller cancellation following
a successful commit. Slow group writes are bounded to ten seconds.

Presence membership is maintained at the transport boundary, preserving existing
multi-tab revision semantics. No frontend security decision is trusted. Existing
join RPC names and event payloads are unchanged.

Revocation linearizes at the guarded membership mutation/cleanup boundary. Payloads
already sent/enqueued while membership was still valid cannot be recalled from
the network or client; no new group payload is enqueued for a revoked member after
that boundary. Out-of-band SQL/admin changes are checked on the next send, but are
not a substitute for the guarded application mutation when exact ordering matters.

Migration 0023 only adds the nullable legacy Product_Users.Updated_Date field when
missing. Clean-schema SQL acceptance found existing membership removal already
writes it. Existing columns/data and migration history remain unchanged. Apply
migrations through the standard reviewed deployment procedure.

Real SQL/Kestrel/JWT/WebSocket acceptance lives in
Tests/TaskRite.Api.IntegrationTests/RealtimeRevocationIntegrationTests.cs
(Category=Realtime). It uses the existing isolated SQL fixture; SMTP, external
GitLab, workers and production startup are not exercised by this test host.
