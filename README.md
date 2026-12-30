# FrontHouse

*System design and experimental results · Rob Linton*

## Introduction

FrontHouse gives operators a way to change how requests reach an application without changing the application itself. A service can move between backends, receive a different share of traffic or go offline for maintenance while its public hostname and URLs stay the same. At the same boundary, a gateway can decide which requests to admit and record what happened to them.

The project explores three engineering goals.

- **Keep public URLs stable.** Choose a backend independently for each route. In the Rust path, preserve the original host, path, query and forwarding context at the origin.
- **Contain failures.** Keep serving traffic when a backend disappears, limit the cost of buffering requests and avoid replaying a write whose outcome is unknown.
- **Use traffic history to inform policy.** Combine request outcomes, rate limits and observations from other services. Distinguish a client error from an application outage so that a failing backend does not damage a caller's reputation.

## Design summary

FrontHouse has **two independent reverse proxies**. Despite the word “client” in both names, each accepts traffic on the server side and forwards it directly to an application. Deploy either one on its own.

| Design decision | [Rust · fh-client](fh-client/) | [.NET 8 · FrontHouseClient](FrontHouseClient/) |
| --- | --- | --- |
| Primary job | Route traffic across healthy backends with a small local configuration | Apply admission policy and learn from request outcomes |
| Ingress | HTTP/1 behind a trusted edge | Kestrel with TLS, HTTP/1.1 and HTTP/2 |
| Upstream host | Preserve the incoming `Host` | [Set `Host` to the target host](FrontHouseClient/ProxyMiddleware.cs#L281-L282) |
| Route selection | Tenant, host and path prefix in priority order | First matching path regular expression |
| Backend selection | Round robin or weighted round robin, with per-target cooldown | Healthy targets, round robin or weights, optional IP or cookie affinity |
| Failure handling | One alternate attempt for eligible reads on transport failure | Route circuit breaker and a retry policy on the selected target |
| Configuration | Local TOML, optional Redis tenant data and Flutter dashboard | Tenant JSON retrieved through the management API, Redis policy state |

The [local demonstration](#reproduce-a-failure-on-loopback) runs the Rust path with two disposable backends. The [benchmark](#performance-benchmarks) measures the same proxy against a single direct origin and records where the test began to fail.

## Index

1. [System architecture](#system-architecture)
2. [Rust request path](#rust-request-path)
3. [Tenant administration and Redis](#tenant-administration-and-redis)
4. [The .NET gateway](#the-net-gateway)
5. [Configuration and traffic analysis](#configuration-and-traffic-analysis)
6. [Performance benchmarks](#performance-benchmarks)
7. [Reproduce a failure on loopback](#reproduce-a-failure-on-loopback)
8. [Verification and deployment boundaries](#verification-and-deployment-boundaries)
9. [History and licensing](#history-and-licensing)

## System architecture

The original .NET gateway brings routing, request inspection and reporting together. The later Rust implementation isolates the routing problem. Its [original design](https://github.com/rob-linton/fronthouse-release/blob/e36fa9a2c08f6c9683fa1be15922ec3de6f49ccb/fh-client/README.md#L1-L25) placed it between an existing edge such as Cloudflare and an origin such as an AWS Application Load Balancer. The checked-in example reduces that topology to loopback HTTP.

```mermaid
flowchart LR
    subgraph R["Rust deployment"]
        direction LR
        Edge["Trusted edge"] --> Rust["fh-client"]
        Rust --> A["Origin A"]
        Rust --> B["Origin B"]
        Admin["Flutter and Dart"] -.-> Tenant["Tenant data in Redis"]
        Tenant -.-> Rust
        Rust -.-> Tenant
    end
    subgraph D[".NET deployment"]
        direction LR
        Caller["HTTPS client"] --> Gateway["FrontHouseClient"]
        Gateway --> App["Application"]
        Gateway --> WAF["Optional ModSecurity check"]
        API["FrontHouseApi"] -.-> Gateway
        Gateway -.-> API
        Gateway -.-> Policy["Policy state in Redis"]
    end
```

Solid arrows show request traffic, including the optional firewall check. Dashed arrows show configuration, state and reporting. The proxies use different route formats and Redis keys. The Flutter editor manages Rust routes. The .NET gateway gets its policy through the API.

Consider an application that answers a request with **HTTP 503**. Rust received a valid HTTP response, so it forwards the status, clears the target's transport failure count and records a server error when metrics are enabled. The .NET gateway forwards that response too. It counts the failure against the route's circuit breaker and omits it from client and URL learning. A service can be reachable while failing to do its job. Neither condition tells us the caller did anything wrong.

## Rust request path

For a request such as `GET /catalog/items?page=2` on `shop.example.com`, the [Tokio listener](fh-client/src/main.rs) passes the host and path to the [route table](fh-client/src/routes.rs). Four decisions determine what reaches the application.

1. **Resolve the tenant and route.** A configured tenant ID can pin the instance to one tenant. Otherwise the domain registry maps the host to a tenant whose routes load on demand. With an empty registry, lookup falls back to the shared route table. A pinned instance can also fall back to this table when tenant data is unavailable or disabled. Routes match an exact host, a wildcard suffix or any host, then a literal path prefix. Higher priorities win. A rule for `/catalog` selects a pool while the entire path and query continue upstream.
2. **Bound the body.** The [forwarder](fh-client/src/proxy.rs) reads the request into a buffer, rejecting oversized bodies with **413**. The default limit is 10 MiB per request. Buffering permits a second attempt, and the total memory cost grows with the number and size of concurrent requests.
3. **Select a target.** Each route owns a [load balancer](fh-client/src/loadbalancer.rs). When every effective weight is one, selection uses an atomic counter and an array index. Zero counts as one. Other weights use a binary search over cumulative thresholds. Weights of 3 and 1 yield `A A A B` in a sequential run. This apportions requests regardless of their cost. Skipping unavailable targets can take up to a full cycle of the combined weight.
4. **Forward and stream.** A shared Hyper client reuses upstream connections. The proxy preserves `Host`, extends `X-Forwarded-For`, sets forwarding headers and streams the response back. HTTPS origins use Rustls and the system trust roots. [WebSocket upgrades](fh-client/src/websocket.rs) follow a separate path.

### Failure and recovery

A failed connection leaves the proxy uncertain whether an application received a request. The [failure policy](fh-client/docs/design.md#failure-policy) limits replay to `GET`, `HEAD` and `OPTIONS`. A positive `max_retries` allows **one** alternate target. A write could already have taken effect before a connection was lost.

| Observation | Decision |
| --- | --- |
| Domain lookup in a populated registry | Return 403 for an unknown host, 503 for a disabled tenant and 404 when no route matches. |
| Upstream transport error | Probe the configured health path if present. A passing probe clears the failure and the original request still fails. Otherwise count the failure and consider an eligible retry. |
| Failure threshold reached | Exclude the target from selection. Defaults are three failures and 30 seconds of cooldown. |
| All attempts fail, or no target is eligible at selection time | Return 502 for failed attempts and 503 for an empty selection. |
| Cooldown expires | Allow a request to try the target again. Success resets its failure count. |

The optional [background checker](fh-client/src/health.rs) monitors failed targets in the initial pools. Pools added later through Redis can have a different lifecycle. Cooldown controls eligibility, so it cannot guarantee a particular recovery time.

## Tenant administration and Redis

The [example configuration](fh-client/fh-client.config) binds to `127.0.0.1:8080`, uses backends on ports 8081 and 8082 and disables Redis. Restart after local edits. The file watcher can reload settings without rebuilding the running listener or every active pool.

For multi-tenant operation, the [Flutter dashboard](fh-admin/lib/main.dart) calls a [Dart Shelf service](fh-admin/server/server.dart) that manages tenants, domains, routes and quotas in Redis. The proxy caches tenant data locally and subscribes to change notifications. Two details matter when connecting the [original Redis design](fh-client/REDIS.md) to this implementation.

- **Route updates.** The [editor](fh-admin/server/handlers/route_handlers.dart) writes `fh:tenant:{id}:routes` and publishes `route_updated` on an edit. The [subscriber](fh-client/src/routes.rs#L866-L946) handles actions including `tenant_updated` and `reload`. A successful save can leave the proxy serving cached routes.
- **Metrics.** The [Rust writer](fh-client/src/state.rs) uses `fh:tenant:{id}:metrics:*` while the [dashboard reader](fh-admin/server/handlers/metrics_handlers.dart) queries `fh:metrics:tenant:{id}:*`. The [HTTP handler](fh-client/src/main.rs#L392-L445) records elapsed whole milliseconds before the response finishes streaming and supplies zero for the byte counts. The benchmarks below measure at the client.

## The .NET gateway

[Kestrel](FrontHouseClient/Program.cs) accepts the connection. [Connection tracking](FrontHouseClient/Middleware/ConnectionTrackingMiddleware.cs) wraps the [proxy middleware](FrontHouseClient/ProxyMiddleware.cs), grouping requests by client IP and measuring time and bytes. Several people behind a shared address can appear as one session. The proxy selects the first matching `PathRegex` and returns **502** if none matches. WebSockets and unary gRPC branch off here, before the ordinary HTTP filters.

### Admission and forwarding

For ordinary HTTP the order of the decisions matters. Each stage can end the request before it reaches the application.

1. **Limit request rates.** The [rate limiter](FrontHouseClient/RateLimiter.cs) increments Redis counters in fixed UTC minute windows. Two limits are keyed by IP. A route can add a limit shared across callers for the same path. Enforcement returns **429**.
2. **Evaluate reputation.** The [policy service](FrontHouseClient/Services/BlacklistService.cs) checks explicit IP blocks first. After the initial ten observations, it uses `1 − blocked / total` together with local and remote URL lists. Training mode bypasses reputation enforcement and records potential rate and circuit violations. Explicit IP blocks and firewall checks still apply.
3. **Check the route and select a target.** An open circuit can return **503**. The [route model](FrontHouseClient/Models/ProxyRoute.cs) filters targets by health, then uses round robin, a list expanded by weight or a hash of an IP address or cookie. The retry loop reuses the selected URL and request message. It provides no guarantee of delivery to a second backend.
4. **Inspect and forward.** With the [ModSecurity service](FrontHouseClient/docker-compose.yml) enabled, the gateway sends a separate validation request using the OWASP Core Rule Set. HTTP 200 permits forwarding and other responses cause **403**. A transport exception **fails open**. The gateway buffers the request for inspection and forwarding. The tracking middleware also holds the response in memory before copying it back to the client.

### Learning from the response

The [outcome handling](FrontHouseClient/ProxyMiddleware.cs#L426-L464) updates two independent kinds of state. A 2xx or 3xx response clears the circuit failure count and contributes a positive observation. A 4xx contributes a negative observation for the caller and path while leaving the circuit alone. A 5xx contributes a circuit failure only. This separation lets the gateway learn from application responses without turning an outage into a burst of client penalties.

## Configuration and traffic analysis

The gateway consults Redis and the optional firewall while serving HTTP. It sends session summaries and audit records to the API separately, keeping the cost of log analysis off the request path.

### Publishing a configuration

The [Git service](FrontHouseGitServer/Program.cs#L346-L426) validates a tenant's `config.json` and stores valid configuration in S3. The [management API](FrontHouseApi/Program.cs) exposes `/config/{key}`. Its [authentication helper](FrontHouseApi/AuthHelper.cs) checks a tenant key and token using a Redis cache backed by S3. The [gateway loader](FrontHouseClient/Models/Config/ConfigLoader.cs) retrieves configuration at startup. The [refresh loop](FrontHouseClient/ProxyConfig.cs) polls every two minutes and downloads rule files when configuration changes.

### Three paths for observations

| Source | Processing | Consumer |
| --- | --- | --- |
| [Log agent](FrontHouseAgent/FrontHouseAgent/Program.cs) and [honeypot](FrontHouseHoneyPot/Program.cs) | The [Kinesis processor](FrontHouseProcessor/Program.cs#L60-L94) extracts configured JSON fields, adds new values to Redis sets and publishes `lookupUpdates`. | The API exposes URL observations at `/lookup/urls` for the gateway's remote list. |
| [IP sessions](FrontHouseClient/Services/ConnectionTracker.cs) | The [reporter](FrontHouseClient/Services/ConnectionDataReporterService.cs) batches active and closed sessions. The API stores [snapshots](FrontHouseApi/Program.cs#L786-L855) with a 24-hour expiry. | The API's [connection endpoints](FrontHouseApi/Program.cs#L867-L923) serve active sessions and summary statistics. |
| [Firewall audit files](FrontHouseClient/Services/LogFileWatcherService.cs) | The [audit endpoint](FrontHouseApi/Program.cs#L563-L670) acknowledges receipt with **202** and processes the record in the background. | The service can archive logs in S3, post summaries to Slack and request Amazon Bedrock analysis for a newly seen rule and path. This analysis happens after the admission decision. |

The processor matches JSON property names exactly. Its [default mapping](FrontHouseProcessor/Program.cs#L182-L201) expects `url` and `source_ip`. For [honeypot records](FrontHouseHoneyPot/Program.cs#L113-L128), configure `LOOKUP_TABLES` to match `Url` and `SourceIp`.

The [terminal viewer](FrontHouseTui/Program.cs#L400-L418) reads the per-IP request and block counters directly from Redis. The [Slack command router](FrontHouseSlackServer/SlackCommandRouter.cs) provides an operator interface to the API. [Shared .NET helpers](FrontHouse.Common/), the [ACME certificate service](FrontHouseLetsEncrypt/AcmeCertManager.cs) and a [test API](FrontHouseTestApi/Program.cs) support these deployments.

## Performance benchmarks

The Rust design aims to keep routine forwarding inexpensive by reusing connections, caching routes and streaming response bodies. The benchmark measures the effect of adding one proxy hop to a local HTTP request. The release history contains no comparable throughput or latency series for the .NET gateway.

### Direct origin and Rust proxy

On 30 December 2026, at eight connections, the Rust proxy handled **58,336 requests/s** against **89,286 requests/s** direct to the same origin. Client-side p50 latency rose from **71.5 µs** to **126.5 µs**. The client, proxy, logging and origin shared a machine, so the difference includes competition for CPU time.

| Client connections | Request path | Median requests/s | Median p50 | Range of p99s |
| ---: | --- | ---: | ---: | ---: |
| 1 | Direct | 33,833 | 27 µs | 45–1,580 µs |
| 1 | Rust proxy | 14,229 | 67.5 µs | 100–107 µs |
| 8 | Direct | 89,286 | 71.5 µs | 176–257 µs |
| 8 | Rust proxy | 58,336 | 126.5 µs | 231–259 µs |

Each row summarises [four measurements of five seconds each](fh-client/docs/loopback.csv). The table reports the median of the four rates and the median of the four client-side p50s. The p99 range includes the unusually slow direct sample. All 16 windows completed without reported socket errors or responses outside 2xx/3xx.

- **Machine and build.** Apple M3 Pro, macOS 27.3.1, Rust 1.95.0, locked release build of [the measured revision](https://github.com/rob-linton/fronthouse-release/commit/2c3607343a19458533e3d140649224e53e3397e6), Node.js 22.16.0 and wrk 4.2.0.
- **Workload.** One wrk thread sent HTTP/1.1 keep-alive requests to `GET /bench` over IPv4 loopback. A single Node.js origin returned a fixed 1 KiB body. The proxy used one static route with Redis disabled. The runner drained the normal per-request log output.
- **Procedure.** Warm each path for two seconds at each connection count. Alternate the order of the two paths across rounds. Verify HTTP 200 and the exact body once before each window. Reject the series if wrk reports socket errors or responses outside 2xx/3xx.

### Limit observed at 16 connections

Two exploratory series stopped during the second proxied window. In the first, wrk reported **190,124 of 406,463** responses outside 2xx/3xx. In the repeat it reported **65,260 of 341,816**. Both incomplete series are excluded from the table.

The repeat logged upstream connection errors and ended with 16,319 TCP entries in `TIME_WAIT` involving the origin port. The [connection pool](fh-client/src/proxy.rs#L109-L114) keeps up to ten **idle** connections per host. That setting does not cap active requests. The observations are consistent with connection churn and local port pressure. The cause remains unconfirmed. These short runs establish neither a concurrency ceiling nor a production capacity figure.

### Run the comparison

From the repository root on macOS or Linux, use stable Rust with Cargo, Python 3.9 or later, Node.js and wrk. The [benchmark script](fh-client/scripts/benchmark.py) builds the release binary, uses temporary loopback ports and writes CSV to standard output. The default series uses one and eight connections. Keep the output only if the process exits successfully.

```sh
python3 fh-client/scripts/benchmark.py > loopback.csv
```

This workload excludes TLS, tenant lookups, the firewall, remote networks and large transfers. Comparing the two proxies would require running both against the same origin with equivalent routing and inspection settings.

## Reproduce a failure on loopback

The [failover demonstration](fh-client/scripts/demo.py) checks correctness with two origins. It runs independently of the benchmark and requires only stable Rust with Cargo and Python 3.9 or later. Run from the repository root on macOS or Linux with Cargo's default host target. The first build downloads locked dependencies unless they are cached.

```sh
python3 fh-client/scripts/demo.py
```

The demo starts the debug proxy and two temporary HTTP servers. It configures a 3:1 weighting, one failure before cooldown and a two-second cooldown. It checks which origin answered each of 16 sequential requests per phase.

| Observed state | Requests to A | Requests to B |
| --- | ---: | ---: |
| Both available | 12 | 4 |
| A stopped | 0 | 16 |
| A restored after cooldown | 12 | 4 |

After both servers stop, the first request discovers the outage and returns **502**. The next returns **503** because both targets are in cooldown. A separate 4,097-byte POST against the demo's 4,096-byte limit returns **413**. The script cleans up its processes and configuration. Neither local experiment requires cloud credentials or a Redis instance.

## Verification and deployment boundaries

| Component | Local checks performed | Outside those checks |
| --- | --- | --- |
| [Rust proxy](fh-client/docs/operations.md#verification) | Formatting, Clippy with warnings denied, 13 tests, the HTTP demo and release benchmark | Tenant isolation, WebSocket interoperability, Redis recovery and TLS deployment |
| [.NET gateway](FrontHouseClient/README.md#container-setup-boundaries) | Release build of `FrontHouseClient.csproj` | Live API, firewall, certificates, learning and end-to-end forwarding |
| [Dashboard](fh-admin/README.md#local-checks) | Flutter analysis, four tests and a web build | A complete tenant edit and metrics cycle against Redis |

The [proxy workflow](.github/workflows/ci.yml) defines the Rust checks and demo. Review the [deployment notes](fh-client/docs/design.md#deployment-boundaries), [Git service access model](FrontHouseGitServer/README.md#tenant-access) and [security guidance](SECURITY.md) before connecting other services.

- Accept forwarding headers only from a trusted ingress. Restrict the dashboard's raw Redis commands and protect request logs, audit bodies and tenant data.
- The .NET configuration model includes per-route client certificates. The [ordinary HTTP handler](FrontHouseClient/ProxyMiddleware.cs#L208-L218) does not attach them to its outbound client. Verify mutual TLS independently before relying on it.
- Use isolated service credentials and keep them outside Git. Some deployment scripts publish images, some listeners bind beyond loopback and the ACME helper can contact a live certificate authority.

## History and licensing

The first log agent, stream processor and API arrived on 21 March 2025. The honeypot and .NET gateway followed that month. The [Rust history](fh-client/docs/history.md) records the routing and tenancy work of 15–16 December 2025 and the later changes to local defaults, body limits, connection reuse and failover.

First-party code by Rob Linton is covered by the [MIT licence](LICENSE). The [third-party notices](THIRD_PARTY.md) cover the bundled OWASP rules and ModSecurity configuration.
