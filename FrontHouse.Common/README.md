# 🏗️ FrontHouse.Common

**FrontHouse.Common** is the shared library that provides core functionality across all FrontHouse services, including Redis connectivity, Slack integration, and common utilities.

---

## 📦 Summary

- 🔗 Centralized Redis connection management
- 💬 Slack webhook integration for notifications
- ☁️ AWS S3 integration for configuration storage
- 🔄 Singleton pattern for connection pooling
- 🔐 SSL/TLS support for Redis connections
- 🧩 Shared across all FrontHouse microservices

---

## 🚀 Full Feature List

### 🔗 Redis Connection Management

- ✅ **Singleton connection factory** for efficient connection pooling
- ✅ **URI parsing support** for Redis connection strings
- ✅ **SSL/TLS encryption** with certificate validation options
- ✅ **Credential handling** for authenticated Redis instances
- ✅ **Automatic reconnection** on connection failures
- ✅ **Connection multiplexing** for high-performance operations

### 💬 Slack Integration

- ✅ **Webhook-based messaging** for real-time notifications
- ✅ **Multi-channel support** with separate logs and messages channels
- ✅ **S3-backed configuration** for tenant-specific channel mappings
- ✅ **Rich message formatting** with Slack Block Kit support
- ✅ **Error resilience** with graceful failure handling

### ☁️ AWS S3 Support

- ✅ **Tenant configuration storage** in S3 buckets
- ✅ **Slack channel mapping** retrieval from S3
- ✅ **Secure credential management** for AWS services
- ✅ **Async operations** for non-blocking I/O

---

## 🔧 Configuration

### Environment Variables

| Variable | Description | Default |
|----------|-------------|---------|
| `REDIS_CONNECTION` | Redis connection string | localhost:6379 |
| `AWS_ACCESS_KEY_ID` | AWS access key for S3 | *(optional)* |
| `AWS_SECRET_ACCESS_KEY` | AWS secret key for S3 | *(optional)* |
| `AWS_REGION` | AWS region for S3 | us-east-1 |

### Redis Connection String Format

```
# Basic connection
redis://localhost:6379

# With authentication
redis://username:password@hostname:6379

# With SSL/TLS
rediss://hostname:6380

# With database selection
redis://hostname:6379/0
```

---

## 🔨 Building and Running

### Build Commands

**Build the library:**
```bash
dotnet build FrontHouse.Common.csproj
```

**Pack as NuGet package:**
```bash
dotnet pack FrontHouse.Common.csproj -c Release
```

**Add as project reference:**
```xml
<ProjectReference Include="../FrontHouse.Common/FrontHouse.Common.csproj" />
```

**Run tests (if available):**
```bash
dotnet test
```

---

## 📚 Usage Examples

### Redis Connection

```csharp
using FrontHouse.Common;

// Get singleton Redis connection
var redis = RedisConnectionFactory.GetConnection();

// Access Redis database
var db = redis.GetDatabase();

// Perform Redis operations
await db.StringSetAsync("key", "value");
var value = await db.StringGetAsync("key");
```

### Slack Notifications

```csharp
using FrontHouse.Common;

// Send message to Slack channel
await SlackChannelHelper.SendMessageAsync(
    webhookUrl: "https://hooks.slack.com/...",
    message: "Security alert: Suspicious activity detected",
    channel: "#security-alerts"
);

// Get tenant-specific Slack channels from S3
var channels = await SlackChannelHelper.GetTenantChannelsAsync(
    tenantId: "tenant-123",
    s3Client: amazonS3Client
);
```

---

## 🏗️ Architecture

### Class Structure

```
FrontHouse.Common/
├── RedisConnectionFactory.cs    # Singleton Redis connection manager
├── SlackChannelHelper.cs        # Slack webhook integration
├── Models/                       # Shared data models
└── Utils/                        # Common utilities
```

### Dependencies

- **StackExchange.Redis** (v2.8.31) - High-performance Redis client
- **AWSSDK.S3** (v4.0.0.7) - AWS S3 integration
- **Newtonsoft.Json** - JSON serialization
- **.NET 8.0** - Target framework

---

## 🔄 Integration Points

This library is used by:

- **FrontHouseClient** - For Redis-backed state management
- **FrontHouseApi** - For Redis data persistence
- **FrontHouseProcessor** - For distributed processing coordination
- **FrontHouseDashboard** - For metrics visualization
- **FrontHouseTui** - For terminal-based monitoring
- **FrontHouseSlackServer** - For Slack integration
- **All other services** - For common functionality

---

## 🛡️ Security Considerations

- Redis passwords are handled securely through connection strings
- SSL/TLS encryption is supported for Redis connections
- AWS credentials should be injected via environment variables
- Slack webhook URLs should be kept confidential
- Connection strings should not be logged or exposed

---

## 📋 Best Practices

1. **Always use the singleton** `RedisConnectionFactory.GetConnection()` instead of creating new connections
2. **Handle Redis exceptions** gracefully with retry logic
3. **Use async methods** for all Redis and Slack operations
4. **Validate webhook URLs** before sending Slack messages
5. **Monitor connection health** and implement circuit breakers if needed

---

## 📄 License

Part of the FrontHouse WAF system - Enterprise License