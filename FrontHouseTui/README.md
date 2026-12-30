# FrontHouseTui

> Component reference for a .NET 8 service. Use isolated resources and keep credentials out of Git. The [loopback demo](../README.md#reproduce-a-failure-on-loopback) does not require this service.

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

   git clone https://github.com/rob-linton/fronthouse.git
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

[Program.cs](Program.cs) reads `REDIS_CONNECTION` and `KEY` from the environment. Supply the connection string and matching Redis key prefix for a disposable instance, then use `dotnet run` in this directory.

### Controls
- **s**: Toggle sort order (Total, Blocked, Credibility)
- **1-9**: Set refresh delay in seconds
- **0**: Turn off auto-refresh
- **c**: Toggle between table and line chart views
- **q**: Quit the application

## License
First-party FrontHouse code by Rob Linton is available under the [MIT licence](../LICENSE).
