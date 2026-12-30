# Redis API Auth App

> Component reference for a .NET 8 service. Use isolated resources and keep credentials out of Git. The [loopback demo](../README.md#reproduce-a-failure-on-loopback) does not require this service.

A secure and minimal REST API built with .NET 8 and Redis, designed to handle lookup queries and API token management with the following features:

- API token and key authentication
- Token expiration and admin token management
- Per-IP and per-token rate limiting
- Redis-backed data persistence
- Request logging

---

## 🚀 Features

### Authentication
- Each request must provide:
  - `X-API-Token`: the token name
  - `X-API-Key`: the token's secret key
- Token/key pairs are validated against a Redis hash (`apiTokens`)

### Admin Management
- Admins can:
  - List all API tokens
  - Add new tokens (with optional expiry)
  - Delete existing tokens
- Secured via `X-Admin-Token` header
- Admin token must match the `ADMIN_TOKEN` environment variable

### Rate Limiting
- IP rate limit: 100 requests/minute
- Token rate limit: 60 requests/minute

### Token Expiration
- Tokens can have expiration timestamps stored in the Redis hash `tokenExpirations`
- Expired tokens are denied access automatically

### Logging
- Every successful request is logged into the Redis list `requestLogs`
- Only the most recent 1000 logs are retained

### Redis Persistence
- Uses Redis sets and hashes:
  - `apiTokens`: Hash of token → key
  - `tokenExpirations`: Hash of token → expiration date (ISO 8601)
  - `lookupUrls`: Set of URLs
  - `lookupIps`: Set of IPs
  - `requestLogs`: List of request metadata

---

## 🔧 Configuration

Environment variables (in `.env` file):

```env
REDIS_CONNECTION=localhost:6379
ADMIN_TOKEN=replace-with-a-local-value
```

---

## 📦 API Endpoints

### Lookup
| Endpoint            | Description            | Method |
|---------------------|------------------------|--------|
| `/lookup`           | List all `lookupUrls`  | GET    |
| `/lookup/urls`      | Alias for `/lookup`    | GET    |
| `/lookup/ips`       | List all `lookupIps`   | GET    |

### Admin Token Management
| Endpoint           | Description                        | Method |
|--------------------|------------------------------------|--------|
| `/admin/tokens`    | List all tokens                    | GET    |
| `/admin/tokens`    | Add a new token                    | POST   |
| `/admin/tokens`    | Delete a token                     | DELETE |

#### Example POST Payload:
```json
{
  "token": "exampleToken",
  "key": "secretKey",
  "expires": "2025-12-31T23:59:59Z" // optional
}
```

#### Example DELETE Payload:
```json
{
  "token": "exampleToken"
}
```

---

## 🧪 Running Locally

### Prerequisites
- .NET 8 SDK
- Redis Server

### Install Dependencies
```bash
dotnet restore
```

### Start Redis (if not running)
```bash
redis-server
```

### Run the App
```bash
dotnet run
```

---

## 📘 Notes
- Make sure your Redis instance is running and accessible.
- This API assumes tokens are inserted manually or via the admin interface.
- For production, restrict the admin endpoint via additional security layers.

---

## 🛡️ Security Tips
- Rotate tokens regularly
- Use HTTPS in production
- Monitor usage patterns from `requestLogs`

---

## 📄 License
First-party FrontHouse code by Rob Linton is available under the [MIT licence](../LICENSE).

## Environment Variables

The following environment variables are required:

- `REDIS_CONNECTION`: Redis connection string (default: localhost:6379)
- `ADMIN_TOKEN`: Admin token for protected endpoints
- `ASPNETCORE_URLS`: URL to listen on (default in production: http://0.0.0.0:5000)
