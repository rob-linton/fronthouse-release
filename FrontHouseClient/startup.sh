#!/bin/bash

# Ensure certs folder exists
mkdir -p ./certs
mkdir -p ./redis
mkdir -p ./owasp

# Disable Transparent Huge Pages (THP)
echo madvise > /sys/kernel/mm/transparent_hugepage/enabled

# Copy existing certs if volume is empty
if [ -z "$(ls -A ./certs)" ]; then
    echo "Certs volume empty. Populating initial certs..."
    cp -r ./certs-initial/* ./certs/
else
    echo "Certs volume already populated."
fi

# Start Redis
redis-server /etc/redis/redis.conf &

# Start FrontHouseLetsEncrypt
./FrontHouseLetsEncrypt &

# Start FrontHouseClient
./FrontHouseClient
