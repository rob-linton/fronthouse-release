# 📊 FrontHouseAgent

**FrontHouseAgent** is a high-performance log monitoring service that streams file changes to AWS Kinesis in real-time, enabling centralized log processing and analysis for the FrontHouse WAF ecosystem.

---

## 📦 Summary

- 📁 Real-time file system monitoring with FileSystemWatcher
- 🌊 AWS Kinesis Data Streams integration
- 📈 Incremental log reading with position tracking
- 🔒 Single instance enforcement via system mutex
- ⚡ Low-latency streaming with minimal resource usage
- 🔄 Automatic retry and error recovery

---

## 🚀 Full Feature List

### 📁 File System Monitoring

- ✅ **Real-time change detection** using FileSystemWatcher
- ✅ **Multiple file pattern support** (e.g., *.log, *.txt)
- ✅ **Configurable watch directory** via environment variables
- ✅ **File position tracking** to avoid duplicate reads
- ✅ **New file discovery** with automatic monitoring
- ✅ **Efficient incremental reading** of large log files

### 🌊 AWS Kinesis Integration

- ✅ **Stream new log lines** to Kinesis Data Streams
- ✅ **Automatic retry logic** for failed transmissions
- ✅ **Batch processing** for improved throughput
- ✅ **Partition key support** for distributed processing
- ✅ **Error handling** with exponential backoff
- ✅ **Connection pooling** for optimal performance

### 🔒 Process Management

- ✅ **Single instance enforcement** using system-wide mutex
- ✅ **Graceful shutdown** handling
- ✅ **Resource cleanup** on exit
- ✅ **Memory-efficient** streaming without loading entire files
- ✅ **Position persistence** to resume after restarts

---

## 🔧 Configuration

### Environment Variables

Create a `.env` file in the project directory:

```env
# Directory to monitor for log files
LOG_DIRECTORY=/var/log/fronthouse

# File patterns to watch (comma-separated)
FILE_PATTERNS=*.log,*.txt

# AWS Kinesis configuration
KINESIS_STREAM=fronthouse-logs
AWS_REGION=us-east-1
AWS_ACCESS_KEY_ID=your-access-key
AWS_SECRET_ACCESS_KEY=your-secret-key

# Optional: Custom partition key
KINESIS_PARTITION_KEY=fronthouse-agent-01
```

| Variable | Description | Default |
|----------|-------------|---------|
| `LOG_DIRECTORY` | Directory to monitor | /var/log |
| `FILE_PATTERNS` | File patterns to watch | *.log |
| `KINESIS_STREAM` | Kinesis stream name | *(required)* |
| `AWS_REGION` | AWS region | us-east-1 |
| `AWS_ACCESS_KEY_ID` | AWS access key | *(required)* |
| `AWS_SECRET_ACCESS_KEY` | AWS secret key | *(required)* |
| `KINESIS_PARTITION_KEY` | Partition key for Kinesis | hostname |

---

## 🔨 Building and Running

### Build Commands

**Build the project:**
```bash
dotnet build FrontHouseAgent/FrontHouseAgent.csproj
```

**Run locally:**
```bash
cd FrontHouseAgent/FrontHouseAgent
dotnet run
```

**Build solution:**
```bash
dotnet build FrontHouseAgent/FrontHouse.sln
```

**Docker build:**
```bash
# Create Dockerfile if needed
docker build -f FrontHouseAgent/Dockerfile -t registry.invalid/example/fronthouse-agent .
```

**Create deployment package:**
```bash
dotnet publish FrontHouseAgent/FrontHouseAgent.csproj -c Release -o ./publish
```

### Running as a Service

**Linux (systemd):**
```bash
# Create service file
sudo nano /etc/systemd/system/fronthouse-agent.service

# Add service configuration
[Unit]
Description=FrontHouse Log Agent
After=network.target

[Service]
Type=simple
User=fronthouse
WorkingDirectory=/opt/fronthouse-agent
ExecStart=/usr/bin/dotnet /opt/fronthouse-agent/FrontHouseAgent.dll
Restart=always
RestartSec=10

[Install]
WantedBy=multi-user.target

# Enable and start service
sudo systemctl enable fronthouse-agent
sudo systemctl start fronthouse-agent
```

**Windows Service:**
```powershell
# Install as Windows Service
sc create FrontHouseAgent binPath= "C:\FrontHouse\FrontHouseAgent.exe"
sc start FrontHouseAgent
```

---

## 📋 Log Format

The agent streams each log line as a JSON record to Kinesis:

```json
{
  "timestamp": "2025-01-19T10:30:45Z",
  "filename": "/var/log/fronthouse/access.log",
  "line": "192.168.1.100 - - [19/Jan/2025:10:30:45 +0000] \"GET /api/users HTTP/1.1\" 200 1234",
  "hostname": "fronthouse-node-01",
  "agent_version": "1.0.0"
}
```

---

## 🛡️ Security Considerations

- **AWS credentials** should be injected via IAM roles in production
- **File permissions** must allow read access to monitored directories
- **Mutex name** prevents multiple instances from processing same files
- **Sensitive data** in logs should be masked before streaming
- **Network security** uses TLS for Kinesis connections

---

## 📊 Monitoring

### Health Checks

The agent logs its status to the console:

```
[INFO] FrontHouseAgent started
[INFO] Monitoring directory: /var/log/fronthouse
[INFO] Watching patterns: *.log, *.txt
[INFO] Connected to Kinesis stream: fronthouse-logs
[INFO] Processing file: access.log
[INFO] Streamed 150 lines to Kinesis
```

### Metrics to Monitor

- Number of files being watched
- Lines streamed per minute
- Kinesis API errors
- File read errors
- Memory usage
- CPU utilization

---

## 🔄 Integration

### With FrontHouseProcessor

The agent streams logs to Kinesis, where FrontHouseProcessor:
1. Reads the stream with multiple shards
2. Extracts URLs and IPs from log lines
3. Updates Redis blacklists/whitelists
4. Triggers WAF rule updates

### With Other Services

- **FrontHouseClient**: Generates logs that agent monitors
- **FrontHouseApi**: Processes analyzed log data
- **FrontHouseHoneyPot**: Produces attack logs for streaming

---

## 🚨 Troubleshooting

### Common Issues

**Agent not starting:**
- Check if another instance is running
- Verify AWS credentials are valid
- Ensure log directory exists and is readable

**No data in Kinesis:**
- Verify file patterns match actual files
- Check Kinesis stream exists in correct region
- Review agent logs for errors

**High memory usage:**
- Reduce batch size for Kinesis
- Implement log rotation for large files
- Check for memory leaks in file handles

---

## 📄 License

Part of the FrontHouse WAF system - Enterprise License