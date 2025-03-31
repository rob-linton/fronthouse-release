Here is your updated and complete **`README.md`** with the enhanced, full feature list fully integrated in place of the old one:

---

# 🏠 FrontHouseClient

**FrontHouseClient** is a modular, high-performance reverse proxy with smart request filtering, traffic control, mTLS support, and adaptive behavior based on real-time analytics. Built for privacy-aware routing, resilience to abuse, and observability across distributed environments.

---

## 📦 Summary

- ⚡ HTTP(S) + WebSocket reverse proxy
- 📊 Per-IP behavior tracking + learning
- ☁️ Distributed Redis-backed state
- 🔄 Self-healing config + cert reload
- 🧠 Training/production behavior switching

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

- 🧠 Stores total and blocked requests per IP
- 🧠 Tracks allow flags for IPs that regain trust
- 🧠 Stores whitelisted/blacklisted URLs
- 🧠 Tracks global 5xx response patterns for learning suppression
- 🧠 Respects Redis TTLs for request counters (sliding expiration)

---

### 🔧 Configuration & DevOps

- ✅ **All runtime config from `.env`**
  - API keys, Redis config, thresholds, and learning logic
- ✅ **Route configuration from `config.json`**
- 🔄 **Hot-reloads config.json** on file change
- 🔄 **Hot-reloads mTLS certificates** automatically
- ✅ **Modular startup** via ASP.NET `Startup.cs` and Kestrel
- ✅ **Minimal NuGet dependencies** for performance and portability

---

### ⚙️ Observability & Logging

- ✅ Console logging of:
  - Routing decisions
  - Circuit state changes
  - Learning actions
  - IP credibility status
- ✅ Training logs show each allow/block decision and learning action
- ✅ Logs clearly differentiate training/production behaviors

---

### 📤 Remote Blacklist Syncing

- ✅ Syncs blacklist from `https://fronthouse.example.invalid/api/lookup/urls`
- ✅ Authenticated using `KEY` and `TOKEN`
- 🔁 Auto-refreshes every 60 seconds
- ✅ Ignores duplicates and trims URLs
- ✅ Fails gracefully with logging

---

### ☁️ Distributed Ready

- 💾 All state shared via Redis — supports horizontal scaling
- 🧊 Stateless proxy instance — restart-safe
- ✅ Shared circuit breaking, load balancing, blacklisting across nodes

---

### 🛡️ Anti-Abuse Design

- ✅ First-10-request rule prevents false positives for new IPs
- ✅ Behavior-based IP trust, not IP allowlists
- ✅ Bans only occur after bad behavior ratio is proven
- ✅ Multiple fallback checks (whitelist, remote blacklist, local blacklist)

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

This file contains **route configuration only**. All sensitive/configurable runtime settings live in `.env`.

### 🧾 Schema

```json
{
  "Routes": [
    {
      "PathRegex": "^/api",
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

## 🧠 Learning System

See feature list above for full learning + rate limiting + safety mechanisms.

---

## 🧠 Redis Keys

| Redis Key | Purpose |
|-----------|---------|
| `CLIENT:req:total:{ip}` | All requests from IP |
| `CLIENT:req:blocked:{ip}` | Blocked requests from IP |
| `CLIENT:req:allow:{ip}` | IP is trusted even if matching blacklist |
| `CLIENT:urls:whitelist` | Known good URLs |
| `CLIENT:urls:blacklist` | Known bad URLs |
| `CLIENT:learning:lock:{ip}:{path}` | Rate limiter for learning updates |
| `CLIENT:learning:global5xx` | Timestamped list of 5xxs |
| `CLIENT:learning:paused` | Indicates system-wide learning pause |
| `CLIENT:config:mode` | Current operational mode |

> `CLIENT:` is configurable via `.env` as `REDIS_CLIENT_PREFIX`.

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
| `REDIS_CONNECTIONSTRING` | Connection string to Redis | *(required)* |
| `REDIS_CLIENT_PREFIX` | Prefix for proxy Redis keys | `CLIENT:` |
| `REDIS_RATELIMITPREFIX` | Prefix for rate limiting keys | `ratelimit:` |

### 🚫 Blocking

| Key | Type | Default | Description |
|-----|------|---------|-------------|
| `BLOCK_THRESHOLD` | `double` | `0.5` | If credibility ≥ this, allow IP |
| `BLOCK_HARD_THRESHOLD` | `double` | `0.2` | Below this → block even if unknown |

### 🧠 Learning

| Key | Type | Default | Description |
|-----|------|---------|-------------|
| `LEARNING_RATE_LIMIT_SECONDS` | `int` | `30` | Delay between updates for same IP+URL |
| `LEARNING_GLOBAL_5XX_THRESHOLD` | `int` | `20` | Max 5xxs before pause triggered |
| `LEARNING_GLOBAL_5XX_WINDOW_SECONDS` | `int` | `60` | Time window to evaluate 5xx threshold |
| `LEARNING_PAUSE_DURATION_SECONDS` | `int` | `300` | Pause duration once threshold is hit |

