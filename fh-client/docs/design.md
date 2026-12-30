# Routing and failure handling

## Request path

```text
HTTP/1 client
    |
    v
listener --> tenant / host / path --> route's load balancer
                       ^                    |       |
                       |                    v       v
             local TOML or Redis            A       B
```

Each route owns a backend pool. Requests share a Hyper client so connections can be reused across requests. The HTTP body is bounded while reading and buffered before forwarding. This makes a retry possible, with memory cost proportional to the accepted request size multiplied by concurrent requests. The default limit is 10 MiB per request. Responses stream back from the selected target.

## Selection

The uniform path increments a counter and indexes the backend list. For nonuniform weights, cumulative thresholds map positions in a repeating sequence to backends. Weights 3 and 1 produce A, A, A, B. A weight of zero is treated as one. The sequence can be bursty. It controls request counts, regardless of request cost or response latency.

One weighted lookup takes a binary search. Skipping targets in cooldown can require several lookups, up to the total weight in one selection. Use small integer ratios. A concurrent workload can interleave counter increments, so the demonstration's exact per-batch counts only describe a sequential run.

## Failure policy

| Observation | Decision |
| --- | --- |
| An upstream returns an HTTP response, including a 5xx | Forward it. An HTTP application error does not on its own trigger a transport retry. |
| Transport fails | Check the configured health path if present. A failed check counts toward the failure threshold. |
| Alternate backend available | Permit at most one retry of GET, HEAD or OPTIONS when configured. Avoid replaying writes after an ambiguous failure. |
| No eligible backend at selection time | Return 503. The previous implementation tried the first unavailable backend during cooldown. |
| Cooldown expires | A new request can try the target again. A successful request clears the failure counter. |

The optional background checker polls the initial pools. It can move a dead target to suspected after a successful probe. It does not continuously probe healthy servers. Pools discovered later through Redis can have a different lifecycle. The demo validates recovery after the configured cooldown and does not claim a guaranteed failover time.

## Deployment boundaries

- The listener speaks HTTP/1. TLS to HTTPS backends uses native trust roots. Terminate incoming TLS separately if needed.
- Treat incoming host and forwarding headers as untrusted. The proxy preserves supplied forwarding information. The example is intended for loopback or a controlled ingress.
- Redis configuration controls destinations and may receive request metadata. Use a dedicated instance with restricted access. Keep credentials out of Git and avoid sensitive content in paths.
- The [WebSocket path](../src/websocket.rs) has separate upgrade handling. The HTTP demo does not verify WebSocket interoperability, Redis failover, tenant isolation, TLS deployment or performance under load.
- The service has no standalone administrative login, public-edge hardening guarantee or production service-level target.
