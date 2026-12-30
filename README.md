# FrontHouse

FrontHouse includes an HTTP request path, a management plane and operational services. The Rust reverse proxy lives under [fh-client](fh-client/). It has its own Cargo manifest and lockfile. [FrontHouseClient](FrontHouseClient/) is a separate component.

## Trace a request

1. Start with the [Rust entry point](fh-client/src/main.rs) and [configuration](fh-client/src/config.rs). The listener needs a route table and backend pools.
2. Follow [route matching](fh-client/src/routes.rs) and [backend selection](fh-client/src/loadbalancer.rs). Matching chooses a pool. Weighting chooses a target inside that pool.
3. Read [proxy forwarding](fh-client/src/proxy.rs) beside [backend health](fh-client/src/health.rs). Distinguish an upstream HTTP response from a connection failure when reasoning about retries.

The [original client instructions](fh-client/README.md) and [Redis notes](fh-client/REDIS.md) describe the version in this repository. Review configuration privately before using it. Keep keys, environment files and service integrations out of demonstrations.

## Reproduce a failure on loopback

The [standalone Rust proxy](https://github.com/rob-linton/fronthouse/tree/main/fh-client) contains the 20 proxy revisions from 15–16 December 2025. Follow its [history notes](https://github.com/rob-linton/fronthouse/blob/main/fh-client/docs/history.md) for the later changes to defaults, retries and recovery. The commands below apply to that checkout.

With stable Rust, Cargo and Python 3.9 or later, run `python3 scripts/demo.py`. The script starts two local HTTP servers, stops the preferred one, restores it and then takes both offline. The expected counts for three batches of 16 sequential requests are 12 and 4, then 0 and 16, then 12 and 4. A failed connection to both servers produces 502 and the next request during cooldown produces 503.

These results cover the standalone HTTP path. They leave TLS termination, external services, multi-tenant isolation and production capacity untested. See the [operating notes](https://github.com/rob-linton/fronthouse/blob/main/fh-client/docs/operations.md) and [design limitations](https://github.com/rob-linton/fronthouse/blob/main/fh-client/docs/design.md) before using the sample outside the demo.
