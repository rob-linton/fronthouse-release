# 🕵️ FrontHouseHoneyPot

**FrontHouseHoneyPot** is a high-interaction, deception-focused honeypot web server written in C# and compiled as a self-contained Native AOT Linux binary using .NET 8. It is designed to **mimic vulnerable web infrastructure**, collect intelligence on malicious traffic, and forward metadata to **AWS Kinesis** for further analysis.

---

## 🚀 Features

### 🎭 Adaptive Deception Engine
- Each source IP is assigned a **randomized personality**:
  - `Server` header (e.g., nginx, Apache, cloudflare)
  - `X-Powered-By` (e.g., PHP, ASP.NET, Node.js)
  - Cookie names (`auth_token`, `sessionid`, etc.)
  - HTML theme: `php`, `dashboard`, or `json-api`
- Personality **rotates every N minutes** to resist fingerprinting.

---

### 🎯 Realistic Web Simulation
- Responds to common web requests with believable behavior:
  - `/favicon.ico`, `/robots.txt`, `.env`, `/admin`, `/login`
- Fake vulnerabilities:
  - Exposed `.env` file
  - Deprecated PHP warnings
  - Simulated login forms
- Dynamic response headers (`Date`, `Set-Cookie`, etc.)
- Broken JS/CSS references to simulate real apps

---

### 🛡️ Anti-Fingerprinting
- Random artificial **latency (20–300ms)** per request
- Accurate `Date` headers
- Rejects suspicious User-Agents (`sqlmap`, `curl`, etc.) with 429
- Varying status codes (403, 404, 401) based on path
- Logs and rotates deception profiles per IP

---

### 📆 Native AOT + Minimal Docker Image
- Built as a **single native Linux binary** using .NET 8 Native AOT
- **No .NET runtime required**
- Clean runtime image (based on Ubuntu 22.04)
- Debug symbols removed (`.dbg` stripped)
- Fast startup and low memory footprint

---

### 📡 AWS Kinesis Integration
- Sends all request metadata to Kinesis in **structured JSON**:

```json
{
  "timestamp": "2025-03-24T14:01:12Z",
  "method": "GET",
  "url": "http://trap.example.invalid/admin?user=1",
  "sourceIp": "198.51.100.3",
  "userAgent": "sqlmap/1.5.2",
  "headers": {
    "Host": "trap.example.invalid",
    "User-Agent": "sqlmap/1.5.2"
  },
  "queryParams": {
    "user": "1"
  },
  "cookies": {
    "auth_token": "abc123"
  },
  "referrer": "",
  "protocol": "HTTP/1.1"
}
```

- Fields are non-null and safe for Native AOT serialization
- Can be consumed by:
  - AWS Lambda for alerting
  - S3 data lakes
  - Elasticsearch / OpenSearch for dashboards

---

### ⚙️ Configuration via `.env`
```env
PORT=5000
AWS_REGION=us-east-1
KINESIS_STREAM_NAME=fronthouse-honeypot-stream
AWS_ACCESS_KEY_ID=your-key
AWS_SECRET_ACCESS_KEY=your-secret
HEADER_ROTATION_MINUTES=10
```

---

## 🐳 Docker

### Build
```bash
docker build -t fronthouse-honeypot .
```

### Run (interactive, with .env)
```bash
docker run -it --rm -p 5000:5000 --env-file .env fronthouse-honeypot
```

### Dockerfile Highlights
- Native AOT publish: `dotnet publish -r linux-x64 -p:PublishAot=true`
- Uses `ubuntu:22.04` to match glibc 2.34+
- Removes `.dbg` files in runtime stage
- Installs only `ca-certificates` and `libssl3` for TLS

---

## 📊 Sample Use Cases
- Deploy in front of real apps or on unused subdomains
- Use Kinesis + Lambda to auto-block IPs
- Pipe Kinesis data to OpenSearch dashboards
- Track scanner behavior over time
- Build threat intelligence datasets from raw web traffic

---

## 🔒 Security Notes
- Never expose AWS keys publicly
- Use IAM roles in production (e.g., ECS, EC2 instance profiles)
- Monitor your honeypot endpoints for unexpected traffic spikes

---

## ✨ Roadmap Ideas
- Add GeoIP enrichment for each request
- Send real-time alerts via Slack or Discord
- Simulate fake file uploads or command execution
- Add metrics via Prometheus/StatsD

---

## 🪤 Trap Smart. Learn Fast.

**FrontHouseHoneyPot** is a lightweight, deploy-anywhere honeypot that lures malicious actors with believable deception while feeding real-time telemetry into your AWS infrastructure.
