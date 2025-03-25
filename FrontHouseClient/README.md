Here you go — the full `README.md` written in Markdown format:

---

```markdown
# 🛡️ FrontHouseClient — Reverse Proxy

FrontHouseClient is a high-performance, extensible reverse proxy written in C# using ASP.NET Core.  
It supports intelligent request routing, blacklist enforcement, TLS termination, mTLS upstreams, Redis-backed tracking, and more.

---

## 🔧 Features

- 🔁 Load balancing (Round Robin, Weighted Round Robin)
- 🧠 URL blacklist fetched from remote API
- 🛑 Per-IP conditional blocking with Redis
- 🎯 Sticky sessions via cookie or IP hash
- 🔁 Retry policy + circuit breaker support
- 🔍 Health checks (HTTP or TCP)
- 🔐 TLS termination and mutual TLS upstreams
- ⚡ Hot-reloading config and certs

---

## ⚙️ `.env` Configuration

All global runtime config is defined in `.env`.

```
\# ==========================================  
\# 🔐 BLACKLIST FETCHING  
\# ==========================================  

\# Required API key for authenticating with the Fronthouse API  
KEY=APIKEY  

\# Required token for Authorization header  
TOKEN=TOKEN  

\# Threshold for disabling blacklist per IP  
\# If > this percentage of requests from an IP are NOT blocked, then stop blocking that IP  
\# Example: 0.5 means “disable blacklist if over 50% of requests are good”  
BLOCK_THRESHOLD=0.5  


\# ==========================================  
\# 🔒 SSL / TLS CONFIGURATION  
\# ==========================================

\# Path to the proxy's TLS certificate for handling HTTPS requests  
SSL_CERT_PATH=./certs/proxy.pfx  

\# Password for the TLS certificate file  
SSL_CERT_PASSWORD=password  


\# ==========================================    
\# 🧠 REDIS CONFIGURATION  
\# ==========================================  

\# Connection string for Redis (used for request tracking and per-IP block history)  
REDIS_CONNECTIONSTRING=localhost:6379  

\# Prefix for Redis keys used to store request/ratelimit data  
\# You can change this to avoid conflicts across multiple deployments  
REDIS_RATELIMITPREFIX=ratelimit:  
```

> ✅ These values are loaded using DotNetEnv and used throughout startup and services.


## 📘 `config.json` – Detailed Route Configuration Guide

Each entry in the `"routes"` array defines a proxy rule. Here’s a breakdown of every available option.

---

### 🔁 Example Route (Full)

```json
{
  "pathRegex": "^/api",
  "loadBalancing": "WeightedRoundRobin",
  "stickySession": {
    "enabled": true,
    "strategy": "Cookie",
    "cookieName": "STICKY"
  },
  "retryPolicy": {
    "maxRetries": 2,
    "retryDelayMs": 250
  },
  "circuitBreaker": {
    "failureThreshold": 5,
    "openPeriodSeconds": 30
  },
  "clientCertificate": {
    "certPath": "certs/client.pfx",
    "certPassword": "changeit"
  },
  "targets": [
    {
      "url": "http://backend1",
      "weight": 3,
      "healthCheck": {
        "type": "http",
        "path": "/health",
        "intervalSeconds": 10
      }
    },
    {
      "url": "http://backend2",
      "weight": 1,
      "healthCheck": {
        "type": "tcp",
        "intervalSeconds": 10
      }
    }
  ]
}
```

---

## 🧩 Fields Explained

---

### `pathRegex`  
- **Type:** `string`  
- **Required:** ✅  
- **Description:** A regular expression that matches the request path.  
- **Purpose:** Determines if this route should handle the incoming request.

```json
"pathRegex": "^/admin"
```
> Matches all paths starting with `/admin`.

---

### `loadBalancing`  
- **Type:** `"RoundRobin"` | `"WeightedRoundRobin"`  
- **Required:** ❌  
- **Default:** `"RoundRobin"`  
- **Description:** Controls how traffic is distributed between targets.

---

### `stickySession`

| Field        | Type    | Default    | Description                                               |
|--------------|---------|------------|-----------------------------------------------------------|
| `enabled`    | bool    | `false`    | Whether to enable sticky session routing.                 |
| `strategy`   | string  | `"Cookie"` | `"Cookie"` or `"IpHash"`                                  |
| `cookieName` | string  | `"STICKY"` | Name of the cookie used for identifying clients           |

> Sticky sessions ensure that repeated requests from the same client go to the same backend server.

---

### `retryPolicy`

| Field           | Type   | Default | Description                                    |
|-----------------|--------|---------|------------------------------------------------|
| `maxRetries`    | int    | `0`     | Number of retry attempts if a request fails.   |
| `retryDelayMs`  | int    | `0`     | Delay (ms) between retries.                    |

> Used to gracefully retry transient failures (e.g., dropped connections).

---

### `circuitBreaker`

| Field               | Type   | Default | Description                                                          |
|---------------------|--------|---------|----------------------------------------------------------------------|
| `failureThreshold`  | int    | `5`     | Number of failures before the circuit opens.                         |
| `openPeriodSeconds` | int    | `30`    | Time to wait before resetting the circuit after failure.             |

> Prevents repeated requests from hammering a downed backend.

---

### `clientCertificate`

| Field         | Type   | Description                               |
|---------------|--------|-------------------------------------------|
| `certPath`    | string | Path to a `.pfx` client certificate file   |
| `certPassword`| string | Password for the client certificate        |

> Used for upstream mutual TLS (mTLS) — adds a client cert to backend requests.

---

### `targets` (Array of backend servers)

Each `target` represents a backend server the proxy can forward to.

| Field           | Type       | Required | Description                                                  |
|-----------------|------------|----------|--------------------------------------------------------------|
| `url`           | string     | ✅       | Full URL to the backend (http or https)                      |
| `weight`        | int        | ❌       | Used for `WeightedRoundRobin`. Default = 1                   |
| `healthCheck`   | object     | ❌       | Optional health check definition                             |

---

### `targets[].healthCheck`

| Field            | Type   | Default  | Description                                           |
|------------------|--------|----------|-------------------------------------------------------|
| `type`           | string | `"http"` | `"http"` or `"tcp"`                                   |
| `path`           | string | `"/health"` | Only used for HTTP checks                            |
| `intervalSeconds`| int    | `10`     | How often to check the target's health (in seconds)   |

> If a target fails its health check, it will be temporarily excluded from routing.

---

### ✅ Minimal Working Example

```json
{
  "routes": [
    {
      "pathRegex": "^/",
      "targets": [
        { "url": "http://localhost:5001" },
        { "url": "http://localhost:5002" }
      ]
    }
  ]
}
```


## 🧠 Redis Keys & Format

Used for request tracking and blacklist behavior.

| Redis Key Format               | Purpose                                   | TTL        |
|-------------------------------|-------------------------------------------|------------|
| `req:total:{ip}`              | Total requests from an IP                 | 1 hour     |
| `req:blocked:{ip}`            | Count of requests that matched blacklist  | 1 hour     |
| `req:allow:{ip}`              | IP is now trusted — skip blacklist        | 1 hour     |
| `ratelimit:{route}:{ip}`      | Rate limit data (if enabled)              | 60 seconds |

> ⚠️ All keys are prefixed with `REDIS_RATELIMITPREFIX` (default: `ratelimit:`).

---

## 🧪 IP Blocking Logic

- First 10 requests from a new IP are always allowed (learning mode)
- After that:
  - If the % of blocked requests is **≤ `BLOCK_THRESHOLD`**, the IP continues to be filtered
  - If the % of clean requests is **> `BLOCK_THRESHOLD`**, the IP is allowed permanently

---

## 🚀 Quick Start

```bash
dotnet restore
dotnet build
dotnet run
```

Make sure you have:

- ✅ A valid `.env`
- ✅ A `config.json` with route definitions
- ✅ Redis running locally (or remotely)
- ✅ Certificates in `./certs` if using HTTPS/mTLS

---

## 📁 Folder Structure

```
FrontHouseClient/
├── Program.cs
├── Startup.cs
├── ProxyMiddleware.cs
├── ProxyConfig.cs
├── Services/
│   └── BlacklistService.cs
├── Models/
│   └── [Route/Redis/Session/Target Configs]
├── config.json
├── .env
└── certs/
    ├── proxy.pfx
    └── client.pfx
```

---

## 🧰 Dependencies

- [DotNetEnv](https://www.nuget.org/packages/DotNetEnv/)
- [StackExchange.Redis](https://www.nuget.org/packages/StackExchange.Redis/)
- [Newtonsoft.Json](https://www.nuget.org/packages/Newtonsoft.Json/)


