# Development history

| Period | Work |
| --- | --- |
| 15 December 2025 | First Rust proxy, Redis-backed dynamic routes, weighted routing, request buffering, metrics, forwarding headers and HTTPS upstream support |
| 16 December 2025 | Per-tenant settings, Redis data model and domain-first tenant lookup |
| 30 December 2026 | Local-only defaults, connection reuse, request limits, restricted retries, all-down handling, integration demo and CI |

The original `fh-client/` directory changed in 20 revisions on 15–16 December 2025. Later work on the standalone proxy returned to this directory in three changes. These added loopback defaults, a local demo and CI, then refined body error handling and route sorting. The proxy workflow runs from the repository root with `fh-client/` as the working directory for commands.

Earlier snapshots describe the wider platform and use different configuration defaults. Follow the current [operations guide](operations.md) for the local proxy. The [main README](../../README.md) links to the other components.
