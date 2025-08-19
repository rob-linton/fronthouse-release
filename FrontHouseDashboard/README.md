# 📊 FrontHouseDashboard

**FrontHouseDashboard** is a Windows Forms application providing real-time visualization of WAF metrics, connection credibility, and request patterns with interactive graphing capabilities.

---

## 📦 Summary

- 📈 Real-time connection visualization with auto-refresh
- 🎨 Color-coded credibility scoring
- 📍 Interactive hover tooltips with detailed metrics
- 🔄 10 updates per second for fluid monitoring
- 💾 Redis-backed data retrieval
- 🖥️ Fullscreen mode support

---

## 🚀 Full Feature List

### 📈 Real-time Connection Visualization
- Dynamic point-based visualization of connections
- Points sized based on total request volume
- Color-coded credibility status:
  - Green: Good connections (credibility > 80%)
  - Orange: Suspect connections (credibility 50-80%)
  - Red: Blocked connections (credibility < 50%)
- Smooth animations with 5-second fade-in for new points
- 10 updates per second for fluid real-time monitoring

### 📊 Connection Metrics
- X-axis: Connection last connect time (moving right to left)
- Y-axis: Connection credibility percentage
- Point size indicates total request volume
- Hover tooltips showing detailed connection information:
  - IP Address
  - Minutes since last connection
  - Credibility percentage
  - Total requests
  - Blocked requests

### 🎨 Visual Indicators
- Vertical credibility legend showing status zones:
  - Green zone: Good connections
  - Orange zone: Suspect connections
  - Red zone: Blocked connections
- Title bar displaying:
  - Current prefix
  - Active connection count
  - Last refresh time (24-hour format)
- Window controls:
  - Toggle fullscreen mode with top-right "[ ]" button

### 🔄 Auto-refresh and Data Management
- Automatic data refresh every 10 seconds
- Smooth transition of new data points
- Automatic cleanup of expired data points
- Connection tracking across refresh cycles

---

## 🔧 Configuration

The dashboard is configured through a `config.json` file:

```json
{
  "RedisConnection": "redis://localhost:6379",
  "Prefix": "CLIENT:"
}
```

### ⚙️ Configuration Options

- `RedisConnection`: Redis connection string where FrontHouse stores its data
  - Format: Standard Redis connection string
  - Default: "redis://localhost:6379"

- `Prefix`: Key prefix for Redis data
  - Used to separate different instances of FrontHouse
  - Default: "CLIENT:"

---

## 💾 Redis Data Structure

The dashboard reads the following Redis keys:

- `{prefix}req:total:{ip}`: Total requests for an IP
- `{prefix}req:blocked:{ip}`: Blocked requests for an IP
- `{prefix}config:mode`: Current operating mode

---

## 📋 System Requirements

- .NET 8.0 or later
- Windows Forms compatible operating system
- Redis server (as configured in config.json)

---

## 🔨 Building and Running

### Build Commands

**Build the project:**
```bash
dotnet build FrontHouseDashboard.csproj
```

**Run the application:**
```bash
dotnet run
```

**Create executable:**
```bash
dotnet publish FrontHouseDashboard.csproj -c Release -r win-x64 --self-contained
```

**Docker build (if supported):**
```bash
# Note: Windows Forms apps typically run on Windows hosts
docker build -f FrontHouseDashboard/Dockerfile -t registry.invalid/example/fronthouse-dashboard .
```

---

## 🚀 Usage

1. Configure your Redis connection in `config.json`
2. Launch the application
3. The dashboard will automatically connect and begin displaying data
4. Use the top-right button to toggle fullscreen mode
5. Hover over points to see detailed connection information

---

## 🛠️ Development

Built using:
- C# / .NET 8.0
- Windows Forms
- StackExchange.Redis for Redis connectivity
- Custom graphics rendering for real-time visualization

---

## 🔄 Integration Points

- **FrontHouseClient**: The reverse proxy that generates the data
- **FrontHouse.Common**: Shared Redis connectivity library
- **FrontHouseApi**: Management API for configuration
- **FrontHouseTui**: Terminal-based alternative dashboard

---

## 🎯 Performance Optimization

- Efficient Redis key scanning with pattern matching
- Minimal memory footprint with streaming data
- Hardware-accelerated graphics rendering
- Connection pooling via FrontHouse.Common
- Automatic cleanup of expired data points

---

## 📄 License

Part of the FrontHouse WAF system - Enterprise License