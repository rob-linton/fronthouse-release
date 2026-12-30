#!/bin/bash

# FrontHouse Admin Dashboard Startup Script
# Starts the Dart backend server and Flutter web app

set -e

cd "$(dirname "$0")"

# Colors for output
RED='\033[0;31m'
GREEN='\033[0;32m'
YELLOW='\033[1;33m'
NC='\033[0m' # No Color

# Default values
SUPER_PASSWORD="${SUPER_PASSWORD:-}"
REDIS_URL="${REDIS_URL:-redis://127.0.0.1:6379}"
PORT="${PORT:-8888}"
DEV_MODE="${DEV_MODE:-false}"

# Parse arguments
while [[ $# -gt 0 ]]; do
  case $1 in
    --super-password=*)
      echo "Set SUPER_PASSWORD in your environment instead of passing it on the command line." >&2
      exit 1
      ;;

    --redis=*)
      REDIS_URL="${1#*=}"
      shift
      ;;
    --port=*)
      PORT="${1#*=}"
      shift
      ;;
    --dev)
      DEV_MODE="true"
      shift
      ;;
    --help|-h)
      echo "Usage: ./start.sh [options]"
      echo ""
      echo "Options:"
      echo "  --super-password=PWD  Use the SUPER_PASSWORD environment variable instead."
      echo "  --redis=URL           Redis connection string (default: redis://127.0.0.1:6379)"
      echo "  --port=PORT           Server port (default: 8888)"
      echo "  --dev                 Development mode (hot reload Flutter, separate backend)"
      echo "  -h, --help            Show this help"
      echo ""
      echo "Environment variables:"
      echo "  SUPER_PASSWORD        Super-admin password"
      echo "  REDIS_URL             Redis connection string"
      echo "  PORT                  Server port"
      echo "  DEV_MODE              Set to 'true' for development mode"
      exit 0
      ;;
    *)
      echo -e "${RED}Unknown option${NC}"
      exit 1
      ;;
  esac
done

echo -e "${GREEN}FrontHouse Admin Dashboard${NC}"
echo "================================"

# Check dependencies
echo -e "${YELLOW}Checking dependencies...${NC}"

if ! command -v flutter &> /dev/null; then
    echo -e "${RED}Flutter is not installed. Please install Flutter first.${NC}"
    exit 1
fi

if ! command -v dart &> /dev/null; then
    echo -e "${RED}Dart is not installed. Please install Dart first.${NC}"
    exit 1
fi

# The Dart launcher also validates these settings before connecting.
: "${SUPER_PASSWORD:?Set SUPER_PASSWORD for an isolated local test instance}"
if ! [[ "$REDIS_URL" =~ ^redis://127\.0\.0\.1:[0-9]{1,5}$ ]]; then
    echo "Use a local redis://127.0.0.1:PORT URL." >&2
    exit 1
fi
export SUPER_PASSWORD REDIS_URL PORT DEV_MODE

# Get dependencies if needed
if [ ! -d ".dart_tool" ]; then
    echo -e "${YELLOW}Installing dependencies...${NC}"
    flutter pub get
fi

if [ "$DEV_MODE" = "true" ]; then
    # Development mode: run Flutter with hot reload and backend separately
    echo -e "${YELLOW}Starting in DEVELOPMENT mode...${NC}"
    echo ""
    echo -e "Starting backend server on port $PORT..."
    echo -e "Starting Flutter dev server on port 3000..."
    echo ""
    echo -e "${GREEN}Access the app at: http://localhost:3000${NC}"
    echo -e "${YELLOW}Press Ctrl+C to stop both servers${NC}"
    echo ""

    # Start backend in background
    dart run bin/server.dart &

    BACKEND_PID=$!

    # Cleanup on exit
    trap "kill $BACKEND_PID 2>/dev/null; exit" INT TERM

    # Start Flutter dev server
    flutter run -d chrome --web-port=3000

    # If Flutter exits, kill backend
    kill $BACKEND_PID 2>/dev/null
else
    # Production mode: build Flutter and serve from backend
    echo -e "${YELLOW}Building Flutter web app...${NC}"
    flutter build web --release

    echo ""
    echo -e "${GREEN}Starting server...${NC}"
    echo -e "  Redis: $REDIS_URL"
    echo -e "  Port:  $PORT"
    echo ""
    echo -e "${GREEN}Access the app at: http://localhost:$PORT${NC}"
    echo -e "${YELLOW}Press Ctrl+C to stop${NC}"
    echo ""

    dart run bin/server.dart
fi
