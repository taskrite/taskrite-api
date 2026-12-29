# Client IP through Cloudflare, reverse proxy and Docker

TaskRite records the resolved `HttpContext.Connection.RemoteIpAddress` for
audit evidence. IPv4-mapped IPv6 is stored as plain IPv4; native
IPv6 is preserved. Normalization does not recover an address lost by NAT.

The forwarding middleware is already before auth, rate limiting and controllers.
Do not read raw `X-Forwarded-For` or `CF-Connecting-IP` in registration code.

## Required deployment configuration

1. Identify the proxy that actually forwards requests to the API. The frontend
   Nginx server that only has `root` and `try_files ... /index.html` is not this proxy.
2. At that API ingress, recover the visitor address only from verified upstreams.
   For Cloudflare, trust its current published IP ranges and then use
   `CF-Connecting-IP`; do not trust that header on arbitrary Internet requests.
   References: https://developers.cloudflare.com/support/troubleshooting/restoring-visitor-ips/restoring-original-visitor-ips/
   and https://www.cloudflare.com/ips/ .
3. Forward the resolved visitor address to the API in a single `X-Forwarded-For`
   header, and the original request scheme in `X-Forwarded-Proto`. Preserve the
   API's existing routing, WebSocket and TLS configuration.
4. Configure the API container to trust only its actual immediate ingress IP:

   ```dotenv
   # Example ONLY if 172.20.0.1 is confirmed to represent the API ingress.
   ReverseProxy__TrustedProxies__0=172.20.0.1
   ReverseProxy__ForwardLimit=1
   ```

   The Docker-published API port must be reachable only through that ingress.
   If arbitrary clients can reach it through the same NAT gateway, trusting the
   gateway lets those clients forge forwarded headers. Restrict API port access
   or use a dedicated private proxy-to-API network before trusting the address.
   Never add all private address ranges or all Internet addresses as trusted.
5. Restart the API after changing its environment. A forwarded IP is accepted
   only when the request's immediate peer is trusted. `X-Forwarded-For` and
   `X-Forwarded-Proto` may have different entry counts: a visitor can send its own
   `X-Forwarded-For`, and an ingress that appends to it makes that header longer.
   The API reads both headers from the right, at most `ForwardLimit` entries and
   only as long as the entry before came from a trusted proxy, so an address the
   visitor sent is never used. Replacing the header at the ingress stays the
   safer choice. Multi-hop deployments require their actual trusted chain, rather
   than increasing `ForwardLimit` until an arbitrary leftmost value is selected.

## Verification

Register from two distinct networks and check the new acceptance rows. Each
should contain the corresponding public client IP, not `172.20.0.1` or a
Cloudflare edge address. Requests with forged forwarded/vendor headers from an
untrusted peer must not change the recorded IP. Previous rows cannot be
reconstructed from a NAT address and must not be backfilled with guessed values.

Pipeline tests: `ClientIpEvidenceTests`,
`RequestTrustTests.Forwarded_headers_only_change_identity_from_known_peer` and
`RequestTrustTests.Forwarded_address_sent_by_the_visitor_is_neither_used_nor_able_to_hide_the_real_one`.
These tests do not verify the live ingress configuration.

## Direct Cloudflare to Docker API (no Nginx in the API path)

This section applies when Cloudflare proxies the API host (for example `api.example.com`),
there is no API Nginx, and the API sees for example `::ffff:172.20.0.1` as its transport peer.
The frontend Nginx configuration is unrelated. No new Nginx is required.

Before enabling gateway trust, restrict access to the origin API port to the
current Cloudflare ranges at the hosting/provider firewall or a Docker-aware
firewall. Account for both IPv4 and IPv6, and verify the published container port
cannot bypass those rules. NAT hides the sender from the application, so the
application cannot establish Cloudflare identity from this gateway IP alone.

Then set these environment variables on the **API container** and recreate it:

```dotenv
ReverseProxy__TrustedProxies__0=172.20.0.1
ReverseProxy__ForwardedForHeaderName=CF-Connecting-IP
ReverseProxy__ForwardLimit=1
```

This selects Cloudflare's single original-visitor header through the existing
trusted forwarding middleware. It does not read arbitrary vendor headers in
registration code and does not trust all proxies. Keep Cloudflare Pseudo IPv4
`Overwrite Headers` disabled if preserving original IPv6 addresses is required.
These are deployment instructions; no live environment/firewall was changed.
