# FrontHouseTui

FrontHouseTui is a console-based application that provides a real-time overview of connection statistics using a text-based user interface. It connects to a Redis database to fetch and display data.

## Features
- Real-time connection statistics
- Toggle between table and line chart views
- Adjustable refresh rate
- Sort connections by total, blocked, or credibility

## Prerequisites
- .NET SDK
- Redis server

## Installation
1. Clone the repository:
   ```bash
   git clone <repository-url>
   ```
2. Navigate to the project directory:
   ```bash
   cd fronthouse/FrontHouseTui
   ```
3. Restore the dependencies:
   ```bash
   dotnet restore
   ```

## Usage
To run the application, use the following command:
```bash
FrontHouseTui <RedisConnectionString> <RedisPrefix>
```

### Parameters
- `<RedisConnectionString>`: The connection string for the Redis server.
- `<RedisPrefix>`: The prefix used for Redis keys.

### Controls
- **s**: Toggle sort order (Total, Blocked, Credibility)
- **1-9**: Set refresh delay in seconds
- **0**: Turn off auto-refresh
- **c**: Toggle between table and line chart views
- **q**: Quit the application

## License
This project is licensed under the MIT License. 