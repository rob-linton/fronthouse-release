# 🏠 FrontHouseClient

**FrontHouseClient** is a modular, high-performance reverse proxy with smart request filtering, rate limiting, mTLS support, and adaptive behavior based on real-time analytics. Built for privacy-aware routing, resilience to abuse, and observability across distributed environments.

---

## 📦 Summary

- ⚡ HTTP(S) + WebSocket + gRPC reverse proxy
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
- ✅ Global per-route rate limit (shared across all IPs)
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
- 🔄 **Smart circuit breaker** per route:
  - Opens after N failures within time window
  - Auto-close after configured timeout
  - Resets on any successful request
  - Ignores client errors (4xx)
  - Only counts server errors (5xx)
- 🔁 **Retry policy** with configurable delay and attempt count
- 🛠️ **URL Path Handling**:
  - `PreserveRequestPath`: Keep original request path when forwarding (default: false)
  - `PreserveQueryString`: Maintain query parameters when forwarding (default: true)

---

### 🔒 Security & TLS

- ✅ **TLS termination** via:
  - Base64-encoded certificate in `config.json`
  - Legacy support: cert file path + password from `.env`
- ✅ **mTLS support**:
  - Each route can specify a client certificate
  - Certificates are hot-reloaded on change
- 🔐 **Header forwarding** is clean and controllable (inject or strip as needed)

---

### 🌐 Protocol Support

- ✅ **HTTP**
- ✅ **HTTPS**
- ✅ **WebSocket** pass-through support
- ✅ **gRPC** with streaming support
- ✅ **Chunked and large file uploads/downloads** using streamed proxying

---

### 📡 Health Checking

- ✅ Per-target health checks (optional)
  - Supports HTTP health endpoints (`/health`)
  - Supports TCP connection checks (e.g., port 443 alive)
  - Supports gRPC health checks (`grpc.health.v1.Health/Check`)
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
  "Tls": {
    "CertificateBase64": "base64-encoded-cert-data", // Optional: Load certificate from base64 string
    "CertificatePassword": "your-cert-password"      // Required if using base64 certificate
  },
  "Routes": [
    {
      "PathRegex": "^/api",
      "RateLimitPerMinute": 30,          // Global limit for this route across all IPs
      "LoadBalancing": "WeightedRoundRobin",
      "PreserveRequestPath": false,
      "PreserveQueryString": true,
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
        "FailureThreshold": 10,           // Increased threshold for stability
        "OpenPeriodSeconds": 30,          // How long circuit stays open
        "FailureWindowSeconds": 60        // Time window for counting failures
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
    },
    {
      "PathRegex": "^/grpc/.*",
      "LoadBalancing": "RoundRobin",
      "GrpcConfig": {
        "MaxMessageSize": 4194304,        // Maximum message size (4MB)
        "EnableCompression": true,        // Enable gRPC compression
        "KeepAliveInterval": 60          // Keep-alive interval in seconds
      },
      "RetryPolicy": {
        "MaxRetries": 2,
        "RetryDelayMs": 200
      },
      "CircuitBreaker": {
        "FailureThreshold": 10,
        "OpenPeriodSeconds": 30,
        "FailureWindowSeconds": 60
      },
      "Targets": [
        {
          "Url": "https://grpc.example.invalid:50051",
          "Weight": 1,
          "HealthCheck": {
            "Type": "grpc",               // gRPC health check
            "Path": "/grpc.health.v1.Health/Check",
            "IntervalSeconds": 10
          }
        }
      ]
    }
  ]
}
```

### 🔄 Circuit Breaker Behavior

The circuit breaker now features smarter failure detection:

1. **Failure Counting**:
   - Only counts failures within a configurable time window
   - Resets count if failures are too far apart
   - Ignores client errors (4xx responses)
   - Only considers server errors (5xx) and connection failures

2. **Success Handling**:
   - Any successful request resets the failure count
   - Helps prevent unnecessary circuit opening

3. **Configuration**:
   - `FailureThreshold`: Number of failures needed to open (default: 10)
   - `OpenPeriodSeconds`: How long circuit stays open (default: 30)
   - `FailureWindowSeconds`: Time window for counting failures (default: 60)

4. **Recovery**:
   - Circuit closes automatically after `OpenPeriodSeconds`
   - Successful requests keep circuit closed
   - Gradual recovery with retry policy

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

### 🔐 TLS Configuration

#### Config.json Method (Recommended)
- Configure TLS in `config.json` using base64-encoded certificates:
```json
{
  "Tls": {
    "CertificateBase64": "base64-encoded-cert-data",
    "CertificatePassword": "your-cert-password"
  }
}
```

#### Legacy .env Method
| Key | Description |
|-----|-------------|
| `SSL_CERT_PATH` | Path to TLS certificate file (legacy support) |
| `SSL_CERT_PASSWORD` | Password for the certificate |

> Note: The `config.json` method is preferred for cloud deployments and container environments. The `.env` file method is maintained for backward compatibility.

### ☁️ Redis

| Key | Description | Default |
|-----|-------------|---------|
| `REDIS_CONNECTION` | Redis connection string | *(required)* |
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

## Environment Variables

### Redis Configuration
- `REDIS_CONNECTION`: Redis connection string (default: redis://localhost:6379)

### 🔄 gRPC Support

- ✅ **Full gRPC protocol support**:
  - Unary calls
  - Server streaming
  - Client streaming
  - Bidirectional streaming
- 🔧 **Configurable settings**:
  - Maximum message size
  - Compression options
  - Keep-alive intervals
- 🏥 **Health checking**:
  - Native gRPC health protocol support
  - Automatic service discovery
- 🔄 **Protocol handling**:
  - Automatic HTTP/2 upgrade
  - Header forwarding
  - Status code mapping
- ⚡ **Performance optimizations**:
  - Streaming message handling
  - Connection pooling
  - Multiple HTTP/2 connections
- 🔐 **Security**:
  - TLS 1.2/1.3 support
  - Custom certificate validation
  - Header sanitization

