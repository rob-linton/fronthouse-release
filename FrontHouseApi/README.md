# 🔐 FrontHouseApi

**FrontHouseApi** is a secure and minimal REST API built with .NET 8 and Redis, designed to handle WAF blacklist/whitelist management, API token administration, and threat intelligence with AWS Bedrock integration.

---

## 📦 Summary

- 🔑 API token and key authentication
- ⏰ Token expiration and admin token management  
- 🚦 Per-IP and per-token rate limiting
- 💾 Redis-backed data persistence
- 📊 Request logging and analytics
- 🧠 AWS Bedrock AI threat analysis
- 📝 OWASP log processing
- 💬 Slack notifications for security events

---

## 🚀 Full Feature List

### 🔐 Authentication & Security
- Each request must provide:
  - `X-API-Token`: the token name
  - `X-API-Key`: the token's secret key
- Token/key pairs are validated against a Redis hash (`apiTokens`)

### 👤 Admin Management
- Admins can:
  - List all API tokens
  - Add new tokens (with optional expiry)
  - Delete existing tokens
- Secured via `X-Admin-Token` header
- Admin token must match the `ADMIN_TOKEN` environment variable

### 🚦 Rate Limiting
- IP rate limit: 100 requests/minute
- Token rate limit: 60 requests/minute

### ⏰ Token Expiration
- Tokens can have expiration timestamps stored in the Redis hash `tokenExpirations`
- Expired tokens are denied access automatically

### 📊 Logging & Analytics
- Every successful request is logged into the Redis list `requestLogs`
- Only the most recent 1000 logs are retained

### 💾 Redis Persistence
- Uses Redis sets and hashes:
  - `apiTokens`: Hash of token → key
  - `tokenExpirations`: Hash of token → expiration date (ISO 8601)
  - `lookupUrls`: Set of blacklisted URLs
  - `lookupIps`: Set of blacklisted IPs
  - `requestLogs`: List of request metadata
  - `{api-key}:urls:whitelist`: Whitelisted URLs per API key
  - `{api-key}:urls:blacklist`: Blacklisted URLs per API key

### 🧠 AI-Powered Threat Analysis
- **AWS Bedrock Integration**: Uses Claude for intelligent threat analysis
- **OWASP Log Analysis**: Processes ModSecurity logs to identify attack patterns
- **Automated Blacklisting**: AI suggests URLs and IPs to block based on patterns
- **Attack Classification**: Identifies SQL injection, XSS, path traversal, etc.

### 💬 Slack Integration
- **Security Alerts**: Real-time notifications for detected threats
- **AI Insights**: Sends AI-generated threat summaries to Slack
- **Configurable Channels**: Separate channels for logs and AI messages

---

## 🔧 Configuration

Environment variables (in `.env` file):

```env
REDIS_CONNECTION=localhost:6379
ADMIN_TOKEN=supersecret
```

---

## 📦 API Endpoints

### Blacklist/Whitelist Management
| Endpoint                     | Description                        | Method |
|------------------------------|------------------------------------|---------|
| `/blacklist/{apiKey}`        | Get blacklisted URLs for API key  | GET    |
| `/blacklist/{apiKey}`        | Add URL to blacklist              | POST   |
| `/blacklist/{apiKey}`        | Remove URL from blacklist         | DELETE |
| `/whitelist/{apiKey}`        | Get whitelisted URLs for API key  | GET    |
| `/whitelist/{apiKey}`        | Add URL to whitelist              | POST   |
| `/whitelist/{apiKey}`        | Remove URL from whitelist         | DELETE |
| `/analyze-logs/{apiKey}`     | AI analysis of OWASP logs         | POST   |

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

## 🔨 Building and Running

### Build Commands

**Build the project:**
```bash
dotnet build FrontHouseApi.csproj
```

**Run locally:**
```bash
dotnet run
```

**Docker build:**
```bash
# From repository root
./build-fronthouse-api.sh

# Or manually
docker build -f FrontHouseApi/Dockerfile -t registry.invalid/example/fronthouse-api .
```

**Docker run:**
```bash
docker run -p 5000:5000 \
  -e REDIS_CONNECTION=redis://redis:6379 \
  -e ADMIN_TOKEN=your-admin-token \
  registry.invalid/example/fronthouse-api
```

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
MIT License

## ⚙️ Environment Variables

The following environment variables are required:

| Variable | Description | Default |
|----------|-------------|---------|  
| `REDIS_CONNECTION` | Redis connection string | localhost:6379 |
| `ADMIN_TOKEN` | Admin token for protected endpoints | *(required)* |
| `ASPNETCORE_URLS` | URL to listen on | http://0.0.0.0:5000 |
| `AWS_ACCESS_KEY_ID` | AWS access key for Bedrock | *(optional)* |
| `AWS_SECRET_ACCESS_KEY` | AWS secret key for Bedrock | *(optional)* |
| `AWS_REGION` | AWS region for Bedrock | us-east-1 |
| `SLACK_LOGS_WEBHOOK` | Slack webhook for logs | *(optional)* |
| `SLACK_MESSAGES_WEBHOOK` | Slack webhook for AI messages | *(optional)* |
