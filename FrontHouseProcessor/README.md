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
  "Timestamp": "2025-03-24T14:01:12Z",
  "Method": "GET",
  "Url": "http://trap.example.invalid/admin?user=1",
  "SourceIp": "198.51.100.3",
  "UserAgent": "sqlmap/1.5.2",
  "Headers": {
    "Host": "trap.example.invalid",
    "User-Agent": "sqlmap/1.5.2"
  },
  "QueryParams": {
    "User": "1"
  },
  "Cookies": {
    "auth_token": "abc123"
  },
  "Referrer": "",
  "Protocol": "HTTP/1.1"
}
```

---

## ⚙️ Environment Configuration

All configuration is handled via a `.env` file. Below is a complete example with explanations:

```env
# Redis server connection string (hostname:port)
REDIS_CONNECTION=localhost:6379

# Name of your AWS Kinesis stream
KINESIS_STREAM=your-stream-name

# AWS region where the stream is hosted (e.g., us-east-1, eu-west-1)
AWS_REGION=us-east-1

# AWS credentials (should be securely injected in production)
AWS_ACCESS_KEY_ID=your-access-key-id
AWS_SECRET_ACCESS_KEY=your-secret-access-key

# JSON key to Redis set mapping
# Format: jsonKey1:redisKey1,jsonKey2:redisKey2,...
LOOKUP_TABLES=url:lookupUrls,source_ip:lookupIps

# Max number of Kinesis shards this instance should process (optional)
MAX_SHARDS=2

# Number of seconds a shard is considered active in Redis
SHARD_TIMEOUT_SECONDS=60

# How often (in seconds) to check for and reclaim abandoned shards
REDISTRIBUTION_INTERVAL_SECONDS=30

# How often (in seconds) to log shard health and status info
STATUS_LOG_INTERVAL_SECONDS=60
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

