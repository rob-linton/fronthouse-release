# --------- BUILD STAGE ---------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /app

# Install required native toolchain for AOT
RUN apt-get update && \
    apt-get install -y clang zlib1g-dev libkrb5-dev && \
    rm -rf /var/lib/apt/lists/*

# Copy source code
COPY FrontHouseClient ./FrontHouseClient 
COPY FrontHouse.Common ./FrontHouse.Common
COPY FrontHouseLetsEncrypt ./FrontHouseLetsEncrypt 


# Build and publish FrontHouseClient
RUN cd FrontHouseClient && \
    dotnet restore && \
    dotnet publish FrontHouseClient.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o /app/out

RUN cd FrontHouseLetsEncrypt && \
dotnet restore && \
dotnet publish FrontHouseLetsEncrypt.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o /app/out

# --------- RUNTIME STAGE ---------
FROM ubuntu:22.04 AS runtime
WORKDIR /app

# Install Redis and SSL dependencies
RUN apt-get update && \
    apt-get install -y ca-certificates libssl3 redis-server && \
    rm -rf /var/lib/apt/lists/*

# Copy AOT build output
COPY --from=build /app/out/ ./

# Copy custom Redis configuration
COPY FrontHouseClient/redis.conf /etc/redis/redis.conf
COPY FrontHouseClient/certs/proxy.pfx ./certs/proxy.pfx

# Copy env-production to .env
COPY FrontHouseClient/env-production .env

# Clean up debug symbols
RUN rm -f FrontHouseClient.dbg

# Ensure the binary is executable
RUN chmod +x FrontHouseClient

# Expose app
#ENV ASPNETCORE_URLS=http://0.0.0.0:5000
#EXPOSE 5000

# Run both Redis (with config) and FrontHouseClient
ENTRYPOINT ["/bin/bash", "-c", "redis-server /etc/redis/redis.conf & ./FrontHouseClient & ./FrontHouseLetsEncrypt"]
