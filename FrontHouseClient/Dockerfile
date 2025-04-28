# --------- BUILD STAGE ---------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /app

RUN apt-get update && \
    apt-get install -y clang zlib1g-dev libkrb5-dev && \
    rm -rf /var/lib/apt/lists/*

COPY FrontHouseClient ./FrontHouseClient 
COPY FrontHouse.Common ./FrontHouse.Common
COPY FrontHouseLetsEncrypt ./FrontHouseLetsEncrypt 

RUN cd FrontHouseClient && \
    dotnet restore && \
    dotnet publish FrontHouseClient.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o /app/out

RUN cd FrontHouseLetsEncrypt && \
    dotnet restore && \
    dotnet publish FrontHouseLetsEncrypt.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o /app/out

# --------- RUNTIME STAGE ---------
FROM ubuntu:22.04 AS runtime
WORKDIR /app

RUN apt-get update && \
    apt-get install -y ca-certificates libssl3 redis-server && \
    rm -rf /var/lib/apt/lists/*

COPY --from=build /app/out/ ./
COPY FrontHouseClient/redis.conf /etc/redis/redis.conf
COPY FrontHouseClient/certs ./certs
COPY FrontHouseClient/env-production .env

RUN rm -f *.dbg
RUN chmod +x FrontHouseClient FrontHouseLetsEncrypt

# Startup script
COPY FrontHouseClient/startup.sh ./startup.sh
RUN chmod +x ./startup.sh

# Expose ports (optional)
# ENV ASPNETCORE_URLS=http://0.0.0.0:5000
# EXPOSE 5000

ENTRYPOINT ["./startup.sh"]
#ENTRYPOINT ["/bin/bash"]
