# FrontHouse

**Rob Linton** · HTTP routing, request filtering and traffic analysis

FrontHouse includes two reverse proxies, a management dashboard and services for collecting and analysing request data. The [Rust proxy](fh-client/) can run entirely on loopback. The [.NET proxy](FrontHouseClient/) has a separate implementation, with request filtering, connection tracking and a ModSecurity integration.

## Reproduce a failure on loopback

Use stable Rust with Cargo and Python 3.9 or later. From the repository root on Linux or macOS, run the following command with Cargo's default host target. The first build downloads the locked dependencies unless they are already cached.

```sh
python3 fh-client/scripts/demo.py
```

The [demo](fh-client/scripts/demo.py) starts the Rust proxy and two local HTTP servers on temporary ports. It gives A three slots for every one assigned to B. The script verifies each batch of 16 sequential requests, stops and restarts A, then stops both servers. It creates its own temporary configuration and cleans up the processes. It needs no Redis instance, cloud account or application credentials.

| State | Requests to A | Requests to B |
| --- | ---: | ---: |
| Both available | 12 | 4 |
| A stopped | 0 | 16 |
| A restored after cooldown | 12 | 4 |

After both servers stop, the request that discovers the outage returns **502**. During cooldown the next request returns **503** because neither target is eligible. The script also checks **413** for an oversized request body. The results describe sequential behaviour. They give no throughput or latency guarantee.

## Trace a request

1. Start with the [Rust entry point](fh-client/src/main.rs) and [configuration](fh-client/src/config.rs). The listener needs a route table and backend pools.
2. Follow [route matching](fh-client/src/routes.rs) and [backend selection](fh-client/src/loadbalancer.rs). Matching chooses a pool. Weighting chooses a target inside that pool.
3. Read [proxy forwarding](fh-client/src/proxy.rs) beside [backend health](fh-client/src/health.rs). Distinguish an upstream HTTP response from a connection failure when reasoning about retries.

The [design notes](fh-client/docs/design.md) explain when a request may be retried, what the proxy buffers and how failed targets return to service. The [operating notes](fh-client/docs/operations.md) list the same checks as the [proxy workflow](.github/workflows/ci.yml).

## Explore the rest of the application

| Area | Where to start | What the code does |
| --- | --- | --- |
| Tenant administration | [Flutter UI](fh-admin/lib/main.dart) and [Dart services](fh-admin/server/server.dart) | Manage tenants, domains, routes and quotas, and display metrics. The [Redis schema](fh-client/REDIS.md) describes how the data fits together. |
| Request filtering | [.NET middleware](FrontHouseClient/ProxyMiddleware.cs) and [connection tracking](FrontHouseClient/Services/ConnectionTracker.cs) | Inspect requests, track connections and forward traffic. The [Compose configuration](FrontHouseClient/docker-compose.yml) also describes a ModSecurity service. |
| Management API | [API](FrontHouseApi/Program.cs) and [shared helpers](FrontHouse.Common/) | Expose authenticated operations and integrate Redis, S3 and other services. |
| Event collection | [Log agent](FrontHouseAgent/FrontHouseAgent/Program.cs) and [honeypot](FrontHouseHoneyPot/Program.cs) | Collect records and send them to Kinesis. |
| Stream processing | [Processor](FrontHouseProcessor/Program.cs) and [terminal viewer](FrontHouseTui/Program.cs) | Process Kinesis shards, update Redis data and inspect connection statistics. |
| Configuration and commands | [Git service](FrontHouseGitServer/Program.cs) and [Slack router](FrontHouseSlackServer/SlackCommandRouter.cs) | Handle Git requests and Slack commands with external storage and authentication. |
| Certificates and test traffic | [ACME service](FrontHouseLetsEncrypt/AcmeCertManager.cs) and [test API](FrontHouseTestApi/Program.cs) | Manage certificate challenges and provide a sample HTTP target. |

## Scope and operating assumptions

The demo and CI exercise the Rust HTTP path. They leave the Flutter and .NET services, TLS termination, WebSocket interoperability, tenant isolation and production capacity unverified. Read the [deployment boundaries](fh-client/docs/design.md#deployment-boundaries) and [admin notes](fh-admin/README.md) before connecting other components.

The other services include deployment scripts, public listener settings and cloud integrations. Some scripts publish container images. The [container setup notes](FrontHouseClient/README.md#container-setup-boundaries) cover certificate storage and ACME. The [Git service notes](FrontHouseGitServer/README.md#tenant-access) cover enrolment and token handling. Treat the component guides as engineering references. Use isolated test resources, keep secrets outside Git and avoid running service startup or publishing scripts for the loopback demo.

## History and licensing

The [proxy history](fh-client/docs/history.md) distinguishes the December 2025 implementation from the later loopback and failover work. First-party code is by Rob Linton and covered by the [MIT licence](LICENSE). The [third-party notices](THIRD_PARTY.md) cover the included OWASP rules and explain the ModSecurity files.
