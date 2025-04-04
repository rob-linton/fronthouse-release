# FrontHouse Dashboard

A real-time visualization dashboard for monitoring connection credibility and request patterns in the FrontHouse reverse proxy system.

## Features

### Real-time Connection Visualization
- Dynamic point-based visualization of connections
- Points sized based on total request volume
- Color-coded credibility status:
  - Green: Good connections (credibility > 80%)
  - Orange: Suspect connections (credibility 50-80%)
  - Red: Blocked connections (credibility < 50%)
- Smooth animations with 5-second fade-in for new points
- 10 updates per second for fluid real-time monitoring

### Connection Metrics
- X-axis: Connection last connect time (moving right to left)
- Y-axis: Connection credibility percentage
- Point size indicates total request volume
- Hover tooltips showing detailed connection information:
  - IP Address
  - Minutes since last connection
  - Credibility percentage
  - Total requests
  - Blocked requests

### Visual Indicators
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

### Auto-refresh and Data Management
- Automatic data refresh every 10 seconds
- Smooth transition of new data points
- Automatic cleanup of expired data points
- Connection tracking across refresh cycles

## Configuration

The dashboard is configured through a `config.json` file:

```json
{
  "RedisConnection": "redis://localhost:6379",
  "Prefix": "CLIENT:"
}
```

### Configuration Options

- `RedisConnection`: Redis connection string where FrontHouse stores its data
  - Format: Standard Redis connection string
  - Default: "redis://localhost:6379"

- `Prefix`: Key prefix for Redis data
  - Used to separate different instances of FrontHouse
  - Default: "CLIENT:"

## Data Structure

The dashboard reads the following Redis keys:

- `{prefix}req:total:{ip}`: Total requests for an IP
- `{prefix}req:blocked:{ip}`: Blocked requests for an IP
- `{prefix}config:mode`: Current operating mode

## System Requirements

- .NET 8.0 or later
- Windows Forms compatible operating system
- Redis server (as configured in config.json)

## Usage

1. Configure your Redis connection in `config.json`
2. Launch the application
3. The dashboard will automatically connect and begin displaying data
4. Use the top-right button to toggle fullscreen mode
5. Hover over points to see detailed connection information

## Development

Built using:
- C# / .NET 8.0
- Windows Forms
- StackExchange.Redis for Redis connectivity
- Custom graphics rendering for real-time visualization

## Related Projects

- FrontHouse Client: The reverse proxy that generates the data
- FrontHouse Common: Shared libraries between projects 