# FrontHouse Proxy

A Rust HTTP reverse proxy that routes requests by host and path, distributes traffic across weighted backends, and temporarily takes failed servers out of rotation. The local example uses Tokio and Hyper. Redis is optional for tenant configuration and metrics.

## Watch failover on your own machine

From the repository root, run this with stable Rust, Cargo and Python 3.9 or later. The first build downloads the locked Rust dependencies.

```sh
python3 scripts/demo.py
```

The [demo](scripts/demo.py) starts two local HTTP servers and the real proxy on loopback ports assigned by the operating system. It gives A three slots for every one assigned to B, stops A, brings it back, then stops both. The script checks the response bodies and status codes, exits on any unexpected result and cleans up the processes. No Redis, cloud credentials or Python packages are needed.

| Phase | Requests reaching A | Requests reaching B |
| --- | ---: | ---: |
| Both available | 12 | 4 |
| A stopped | 0 | 16 |
| A restored after cooldown | 12 | 4 |

When both servers stop, the first failed request discovers the outage and returns **502**. The next request receives **503** while both targets are in cooldown. The demo also checks that an oversized body receives **413**. These are deterministic sequential requests, not a throughput benchmark.

## Follow a request

1. [Route selection](src/routes.rs) resolves the tenant and chooses the first matching host and path in priority order.
2. [Backend selection](src/loadbalancer.rs) uses simple round robin for equal weights and binary search over cumulative weights otherwise.
3. [HTTP forwarding](src/proxy.rs) limits the request body, reuses the HTTP client and permits one alternate target for eligible reads on transport failure.
4. [Health checks](src/health.rs) track failure, cooldown and recovery. The [design notes](docs/design.md) explain where these decisions can break down.

## Run the proxy separately

```sh
cargo run --locked
```

The supplied [configuration](fh-client.config) listens on `127.0.0.1:8080` and expects services on ports 8081 and 8082. Start both services yourself for this mode. The standalone demo above manages its own configuration and servers. Restart after editing local routes. See [configuration and testing](docs/operations.md) for the Redis settings, troubleshooting and CI commands.

## Scope and history

This repository extracts the Rust proxy from the FrontHouse project. Its 20 original proxy revisions date from 15–16 December 2025. The directory moved to the repository root, which changes Git object IDs. Original author and committer times, time zones, messages and co-author trailers are retained. The standalone changes are separate, newly dated commits. See the [history and changes](docs/history.md).

This is an engineering sample. It does not implement the rest of the FrontHouse firewall or management platform. The demo covers local HTTP. Review [trust boundaries and limitations](docs/design.md#deployment-boundaries) before connecting real services.
