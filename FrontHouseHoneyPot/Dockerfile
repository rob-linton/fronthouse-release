# --------- BUILD STAGE ---------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /app

# Install required native toolchain for AOT
RUN apt-get update && \
    apt-get install -y clang zlib1g-dev libkrb5-dev && \
    rm -rf /var/lib/apt/lists/*

COPY . ./

RUN dotnet restore

RUN dotnet publish FrontHouseHoneyPot.csproj -c Release -r linux-x64 \
    -p:PublishAot=true --self-contained true -o /app/out

# --------- RUNTIME STAGE ---------
FROM ubuntu:22.04 AS runtime
WORKDIR /app

# Install SSL dependencies (? critical for HTTPS to AWS)
RUN apt-get update && \
    apt-get install -y ca-certificates libssl3 && \
    rm -rf /var/lib/apt/lists/*

# Copy native binary
COPY --from=build /app/out/ ./

# Ensure binary is executable
RUN chmod +x FrontHouseHoneyPot

EXPOSE 5000

ENTRYPOINT ["./FrontHouseHoneyPot"]
