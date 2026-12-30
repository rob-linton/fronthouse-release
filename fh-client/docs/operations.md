# Running and checking the proxy

## Local settings

Run the binary from a directory containing `fh-client.config`. The file is TOML. The example binds only to loopback. A listener port of zero requests a free local port. The log shows the assigned address.

| Key | Behavior |
| --- | --- |
| `server.listen_address` | Socket address used at startup |
| `redis.enabled` | False in the included example. Older configs with this field omitted still enable Redis. |
| `redis.routes_enabled` | Controls dynamic route loading when Redis is enabled. Turning this off by itself does not disable Redis metrics. |
| `tenant.id` | The default value enables host-based lookup. A specific ID selects the single-tenant path. |
| `routes[].priority` | Higher numbers take precedence. Use distinct values for overlapping routes. |
| `routes[].upstreams` | HTTP or HTTPS origins with integer weights. Supply origins without a path prefix. |
| `loadbalancer.failures_until_dead` | Consecutive failures before cooldown |
| `loadbalancer.dead_upstream_cooldown` | Seconds before a failed target becomes eligible for another request |
| `loadbalancer.max_retries` | Zero disables fallback. A positive value allows one alternate attempt on an eligible read. |
| `loadbalancer.max_body_size` | Accepted body size in bytes |

Restart after local edits. The file watcher can reload a configuration object, but it does not rebuild every active pool and listener. The [original Redis schema](../REDIS.md) also documents the larger platform. Treat it as historical context. Some keys refer to other FrontHouse services.

## Verification

Run these commands from `fh-client/`. The demo assumes Cargo builds for the default host target.

```sh
cargo fmt --check
cargo clippy --locked --all-targets -- -D warnings
cargo test --locked
python3 scripts/demo.py
```

These are the [CI checks](../../.github/workflows/ci.yml). The Rust tests cover weighted and uniform selection, host patterns, state transitions and the all-down case. The Python check builds the debug binary and sends requests over real local sockets. It creates all configuration in a temporary directory.

## Troubleshooting

- **No route or 403.** Check the incoming Host header, tenant mode, route priorities and path prefix. Domain-based routing depends on the active registry.
- **502 followed by 503.** Check both backends directly. The proxy can return 503 until a target is eligible again. A 502 during the first transport failure is expected in the all-down demo.
- **Connection refused on port 8080.** The demo shuts down automatically and uses a random port. Use `cargo run --locked` to start the persistent local listener.
- **Build fails while offline.** The first run needs crates.io access or a populated Cargo cache. Cargo uses the committed lockfile.
