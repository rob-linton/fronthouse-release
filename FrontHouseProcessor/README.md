# FrontHouseProcessor

**FrontHouseProcessor** is a distributed, horizontally-scalable Kinesis stream processor written in C#. It is designed to identify and track new values from Kinesis JSON records based on configurable keys (such as `url`, `source_ip`, etc.), store them in Redis, and notify all other processor instances to update their in-memory lookup tables.

---

## ✨ Features

- ⚡ **Real-time JSON event processing** from AWS Kinesis
- 🧠 **Configurable lookup keys** via `.env` (e.g. `url`, `source_ip`, etc.)
- ❋ **Deduplication of known values** using Redis-based lookup tables
- ⟳ **Automatic dynamic shard redistribution** across multiple instances
- 🧹 **Distributed shard locking** using Redis key expiration
- 📂 **Tracking of active shard ownership** across all running instances
- 📢 **Pub/Sub propagation** to synchronize in-memory caches
- 📊 **Periodic health/status logging** showing claimed and total shards

---

## 📦 Example JSON Record Format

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

---

## ⚙️ Environment Configuration

All configuration is handled via a `.env` file. Example:

```env
# Redis configuration
REDIS_CONNECTION=localhost:6379

# AWS Kinesis configuration
KINESIS_STREAM=my-stream
AWS_REGION=us-east-1

# AWS credentials
AWS_ACCESS_KEY_ID=your-access-key-id
AWS_SECRET_ACCESS_KEY=your-secret-access-key

# Lookup keys to monitor and store
LOOKUP_TABLES=url:lookupUrls,source_ip:lookupIps

# Optional: limit number of shards processed per instance
MAX_SHARDS=2
```

---

## 🚀 Running the Processor

Make sure your `.env` file is in the project root. Then build and run the app:

```bash
dotnet build
dotnet run
```

Run multiple instances (e.g. on different machines or containers) to scale out horizontally. Shard load balancing and deduplication are handled automatically.

---

## 🛡️ Resilience

- If a shard processor fails, its Redis lock will expire in 60 seconds.
- Other running instances will detect unclaimed shards and take over processing.
- Lookup values are stored in Redis sets and synchronized using pub/sub notifications.

---

## 📋 Logs You Can Expect

```text
Instance f13a-45c3 processing shard shardId-000000000001
[url] New value: http://server/admin
[source_ip] New value: 203.0.113.10
[Dynamic] Claimed shard shardId-000000000002

------ INSTANCE STATUS ------
This instance: 2 shard(s)
 - f13a-45c3:shardId-000000000001
 - f13a-45c3:shardId-000000000002
Total active shards: 4
------------------------------
```

---

## 🧪 To Do / Future Features

-

---

## 🧠 Why "FrontHouse"?

The name "FrontHouse" suggests it's the first line of observation—ideal for capturing incoming threat or anomaly signals in front-facing infrastructure.

---

## 📄 License

MIT License – Free to use, share, and contribute!

