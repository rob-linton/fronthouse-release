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

## 🔨 Building and Running

### Build Commands

**Build the project:**
```bash
dotnet build FrontHouseProcessor.csproj
```

**Run locally:**
```bash
dotnet run
```

**Docker build:**
```bash
# From repository root
./build-fronthouse-processor.sh

# Or manually
docker build -f FrontHouseProcessor/Dockerfile -t registry.invalid/example/fronthouse-processor .
```

**Docker run:**
```bash
docker run \
  -e REDIS_CONNECTION=redis://redis:6379 \
  -e KINESIS_STREAM=your-stream \
  -e AWS_REGION=us-east-1 \
  -e AWS_ACCESS_KEY_ID=your-key \
  -e AWS_SECRET_ACCESS_KEY=your-secret \
  registry.invalid/example/fronthouse-processor
```

### Scaling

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



# Redis Data Model for FrontHouseProcessor

This document outlines the Redis key structure and value types used by the **FrontHouseProcessor** application.

---

## 🔐 Key: `processingShard:{shardId}`

**Type:** `string`

**Purpose:**

- Used to claim exclusive processing rights for a specific Kinesis shard.
- Value is the instance ID that currently owns the shard.
- TTL is set to 60 seconds and refreshed periodically as a heartbeat.

**Example:**

```text
processingShard:shardId-000000000002 = f13a45c3-... (TTL: 60s)
```

---

## 📊 Key: `activeShards`

**Type:** `sorted set`

**Purpose:**

- Tracks currently active shard claims across all instances.
- Each member is in the format `{instanceId}:{shardId}`.
- The score is a Unix timestamp of the last heartbeat.
- Entries older than a configured threshold (e.g., 60 seconds) are expired via cleanup logic.

**Example:**

```text
Member:  2f9b0ae2:shardId-000000000002
Score:   1711456789
```

---

## 🧠 Keys from `.env`-configured lookup tables

**Type:** `set`

**Purpose:**

- These sets store unique values extracted from Kinesis records.
- Each lookup key maps a JSON field to a Redis key.

**Examples:**

```env
LOOKUP_TABLES=url:lookupUrls,source_ip:lookupIps
```

```text
lookupUrls      => set of all unique URLs seen
lookupIps       => set of all unique IPs seen
```

---

## 📣 Pub/Sub Channel: `lookupUpdates`

**Type:** Redis pub/sub

**Purpose:**

- Used to notify all instances when a lookup table has been updated.
- Triggers in-memory cache reloads across running processors.

**Message Content:**
Arbitrary string (e.g., "update")

---

## ⏱ TTL Summary

| Key/Type                  | Expiration | Notes                                  |
| ------------------------- | ---------- | -------------------------------------- |
| `processingShard:{shard}` | 60 sec     | Renewed on each record pull            |
| `activeShards` entries    | Soft TTL   | Removed based on score age check       |
| Lookup sets               | Persistent | Never expire; hold deduplicated values |
| `lookupUpdates` (channel) | —          | Transient pub/sub broadcast            |

---

## 🗺 Diagram: Redis Key Relationships

```text
               +--------------------------+
               |   lookupUpdates (pubsub) |
               +--------------------------+
                          |
                          v
                 [All Processor Instances]
                          |
                          |
                          v
              +-------------------------------+
              |  processingShard:{shardId}    |
              |   - type: string              |
              |   - TTL: 60s                  |
              +-------------------------------+
                          |
                          |
                          v
              +-------------------------------+
              |      activeShards             |
              |   - type: sorted set          |
              |   - members: instance:shard   |
              |   - score: last heartbeat     |
              +-------------------------------+
                          |
                          v
        +---------------------+----------------------+
        |                     |                      |
+----------------+  +----------------+     +----------------+
|  lookupUrls    |  |  lookupIps     | ... |  lookupX       |
|  (Redis Set)   |  |  (Redis Set)   |     |  (Redis Set)   |
+----------------+  +----------------+     +----------------+
```

Let me know if you'd like this versioned with JSON schemas for external integrations.





