Absolutely! Here's your **updated and complete `README.md`**, now including:

- ✅ All recent rate limiting changes:
  - Global
  - Per-IP
  - Per-route
- ✅ `.env` options for rate limits
- ✅ `config.json` updates for per-route limits
- ✅ Redis keys used by the limiter

---

# 🏠 FrontHouseClient

**FrontHouseClient** is a modular, high-performance reverse proxy with smart request filtering, rate limiting, mTLS support, and adaptive behavior based on real-time analytics. Built for privacy-aware routing, resilience to abuse, and observability across distributed environments.

---

## 📦 Summary

- ⚡ HTTP(S) + WebSocket reverse proxy
- 📊 Per-IP behavior tracking + learning
- ☁️ Distributed Redis-backed state
- 🔄 Self-healing config + cert reload
- 🔐 TLS termination and mTLS upstream
- 🧠 Training/production mode switching
- 🚦 Integrated Redis-based rate limiting

---

## 🚀 Full Feature List

### 🧠 Smart Request Filtering & Learning

- ✅ **Training mode** (learn-only): observes request outcomes without blocking
- ✅ **Production mode** (enforce): blocks based on credibility and blacklists
- ✅ **URL whitelisting** on successful responses (2xx, 3xx)
- ✅ **URL blacklisting** on repeated client-side failures (4xx)
- ❌ **Ignores 5xx** responses to avoid poisoning the blacklist
- 🔁 **Global learning pause** if 5xx errors spike (configurable window and threshold)
- 🧯 **Rate-limited learning** (per IP and URL) to prevent Redis overuse or DDoS abuse
- 🔄 **Graceful IP adaptation**:
  - Allows first 10 requests per new IP
  - Tracks request outcome ratio per IP
  - Blocks IPs falling below credibility thresholds
  - Automatically unblocks well-behaved IPs

---

### 🚦 Rate Limiting (Redis-Based)

- ✅ Global per-IP rate limit (e.g. 100 req/min)
- ✅ Per-IP independent rate limit (separate from routing)
- ✅ Per-route rate limit per IP (e.g. `/admin` can be 10/min)
- ✅ Configurable via `.env` and `config.json`
- ✅ Efficient fixed-window algorithm using Redis keys
- ✅ Bucket expiration to prevent memory bloat
- ✅ Clear console logging when rate limits are hit

---

### 🧩 Routing & Load Balancing

- ✅ **Path-based routing** using full regex (`^/api`, `^/admin`, etc.)
- 🎯 **Multiple upstream targets** per route
- ⚖️ **Round-robin or weighted round-robin** strategies
- 🧬 **Sticky sessions** via:
  - IP Hash
  - Cookie strategy with custom name
- 🔄 **Circuit breaker** per route:
  - Open after N failures
  - Auto-close after configured timeout
- 🔁 **Retry policy** with configurable delay and attempt count

---

### 🔒 Security & TLS

- ✅ **TLS termination** via cert path + password from `.env`
- ✅ **mTLS support**:
  - Each route can specify a client certificate
  - Certificates are hot-reloaded on change
- 🔐 **Header forwarding** is clean and controllable (inject or strip as needed)

---

### 🌐 Protocol Support

- ✅ **HTTP**
- ✅ **HTTPS**
- ✅ **WebSocket** pass-through support
- ✅ **Chunked and large file uploads/downloads** using streamed proxying

---

### 📡 Health Checking

- ✅ Per-target health checks (optional)
  - Supports HTTP health endpoints (`/health`)
  - Supports TCP connection checks (e.g., port 443 alive)
- ⛔ Unhealthy targets are automatically excluded from routing

---

### 🧠 Redis-Backed Intelligence

- 🧠 Tracks total and blocked requests per IP
- 🧠 Maintains allow-list flags for trusted IPs
- 🧠 Stores whitelisted/blacklisted URLs
- 🧠 Tracks global 5xx patterns for learning suppression
- 🧠 TTL-based counters (sliding expiration) for IP stats and limits

---

### 🔧 Configuration & DevOps

- ✅ **Runtime config from `.env`**
  - API keys, Redis config, thresholds, TLS, and rate limits
- ✅ **Route configuration from `config.json`**
  - Regex routes, upstreams, sticky session, circuit breaker
- 🔄 **Hot-reloads `config.json`** on file change
- 🔄 **Hot-reloads mTLS certificates** automatically
- ✅ Minimal NuGet dependencies for performance and portability

---

### ☁️ Distributed Ready

- 💾 All state shared via Redis — supports horizontal scaling
- 🧊 Stateless proxy instance — restart-safe
- ✅ Shared circuit breaking, load balancing, blacklisting across nodes

---

## 🚫 Blocking Rules (Detailed)

In **production mode**, the proxy evaluates each request against a set of escalating filters:

1. **Training Mode?**
   - ✅ Allow all traffic (no blocking).
   - 🔁 Still observe outcomes for learning.

2. **New IP?**
   - If fewer than 10 total requests seen → ✅ Allow.

3. **Credibility Score**
   - Calculated as:  
     `Credibility = 1.0 - (blocked_requests / total_requests)`
   - If `credibility >= BLOCK_THRESHOLD` → ✅ Allow

4. **URL in Local Whitelist?**
   - ✅ Allow and log

5. **URL in Local Blacklist?**
   - ❌ Block and log

6. **URL in Remote Blacklist?**
   - ❌ Block and log

7. **Credibility < BLOCK_HARD_THRESHOLD?**
   - If URL not in any list → ❌ Block

8. **Final fallback**
   - ✅ Allow, but log as "borderline credibility"

---

## 🔧 Modes of Operation

### 🔨 `training`
- Proxy **never blocks**
- It **observes** request outcomes:
  - ✅ Adds 2xx/3xx URLs to whitelist
  - ❌ Adds 4xx URLs to blacklist

### 🚨 `production`
- Proxy enforces full blocking rules
- Uses Redis-stored whitelist, blacklist, and IP reputation

> Controlled by Redis key: `CLIENT:config:mode`

---

## ⚙️ `config.json` Structure

This file contains **route-specific configuration**. All sensitive settings are in `.env`.

### 🧾 Example Schema

```json
{
  "Routes": [
    {
      "PathRegex": "^/api",
      "RateLimitPerMinute": 30,
      "LoadBalancing": "WeightedRoundRobin",
      "StickySession": {
        "Enabled": true,
        "Strategy": "Cookie",
        "CookieName": "STICKY"
      },
      "RetryPolicy": {
        "MaxRetries": 2,
        "RetryDelayMs": 200
      },
      "CircuitBreaker": {
        "FailureThreshold": 5,
        "OpenPeriodSeconds": 30
      },
      "ClientCertificate": {
        "CertPath": "certs/client.pfx",
        "CertPassword": "secret"
      },
      "Targets": [
        {
          "Url": "https://api-backend-1.internal",
          "Weight": 3,
          "HealthCheck": {
            "Type": "http",
            "Path": "/health",
            "IntervalSeconds": 10
          }
        },
        {
          "Url": "https://api-backend-2.internal",
          "Weight": 2
        }
      ]
    }
  ]
}
```

---

## 🧠 Redis Keys

| Redis Key | Purpose |
|-----------|---------|
| `CLIENT:req:total:{ip}` | All requests from IP |
| `CLIENT:req:blocked:{ip}` | Blocked requests from IP |
| `CLIENT:req:allow:{ip}` | IP is trusted even if matching blacklist |
| `CLIENT:urls:whitelist` | Known good URLs |
| `CLIENT:urls:blacklist` | Known bad URLs |
| `CLIENT:config:mode` | Current operational mode |
| `ratelimit:{ip}:{minute}` | Global rate limit bucket per IP |
| `ratelimit:ip:{ip}:{minute}` | Per-IP general bucket |
| `ratelimit:{ip}:{path}:{minute}` | Per-route rate bucket |

> Prefixes (`CLIENT:` and `ratelimit:`) are configurable in `.env`.

---

## 🧾 .env Configuration

### 🔐 Credentials

| Key | Description |
|-----|-------------|
| `KEY` | API key for remote blacklist URL lookup |
| `TOKEN` | API token for remote API auth |

### 🔐 TLS

| Key | Description |
|-----|-------------|
| `SSL_CERT_PATH` | Path to TLS certificate file |
| `SSL_CERT_PASSWORD` | Password for the certificate |

### ☁️ Redis

| Key | Description | Default |
|-----|-------------|---------|
| `REDIS_CONNECTIONSTRING` | Redis connection string | *(required)* |
| `REDIS_CLIENT_PREFIX` | Prefix for proxy Redis keys | `CLIENT:` |
| `REDIS_RATELIMIT_PREFIX` | Prefix for rate limiting keys | `ratelimit:` |

### 🚫 Blocking

| Key | Type | Default | Description |
|-----|------|---------|-------------|
| `BLOCK_THRESHOLD` | `double` | `0.5` | If credibility ≥ this, allow IP |
| `BLOCK_HARD_THRESHOLD` | `double` | `0.2` | Below this → block even if URL is clean |

### 🚦 Rate Limiting

| Key | Type | Default | Description |
|-----|------|---------|-------------|
| `RATE_LIMIT_ENABLED` | `bool` | `true` | Enable/disable all rate limiting |
| `RATE_LIMIT_GLOBAL_PER_MINUTE` | `int` | `100` | Max requests per IP across all paths |
| `RATE_LIMIT_PER_IP_PER_MINUTE` | `int` | `200` | Max requests per IP (independent of route) |
| *config.json* → `RateLimitPerMinute` | `int?` | *per route* | Per-IP limit for each route |

---

Let me know if you'd like this dropped into a new file, ZIP, or canvas!