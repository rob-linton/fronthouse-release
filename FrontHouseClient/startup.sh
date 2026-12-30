#!/bin/bash
set -eu

# Certificates come from a runtime volume. The shared rules and audit directories
# need matching group ownership for the proxy and ModSecurity containers.
umask 027
mkdir -p ./certs ./redis ./owasp ./logs

# Start Redis
redis-server /etc/redis/redis.conf &

# Start FrontHouseLetsEncrypt
if [[ "${ENABLE_ACME:-false}" == "true" ]]; then
    : "${DOMAIN:?Set DOMAIN for ACME}" "${EMAIL:?Set EMAIL for ACME}" "${SSL_CERT_PASSWORD:?Set SSL_CERT_PASSWORD for ACME}"
    ./FrontHouseLetsEncrypt &
fi

# Start FrontHouseTestApi
./FrontHouseTestApi &

# Start FrontHouseClient
exec ./FrontHouseClient
