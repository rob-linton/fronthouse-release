#!/bin/bash

# Ensure certs folder exists
mkdir -p ./certs
mkdir -p ./redis
mkdir -p ./owasp
mkdir -p ./logs

# Copy existing certs if volume is empty
if [ -z "$(ls -A ./certs)" ]; then
    echo "Certs volume empty. Populating initial certs..."
    cp -r ./certs-initial/* ./certs/
else
    echo "Certs volume already populated."
fi

# === Start periodic permission fix ===
(
  while true; do
    chmod -R 777 ./owasp
    sleep 30
  done
) &

# === Start periodic permission fix ===
(
  while true; do
    chmod -R 777 ./logs
    sleep 30
  done
) &

# Start Redis
redis-server /etc/redis/redis.conf &

# Start FrontHouseLetsEncrypt
./FrontHouseLetsEncrypt &

# Start FrontHouseTestApi
./FrontHouseTestApi &

# Start FrontHouseClient
./FrontHouseClient
