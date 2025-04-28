# --------- BUILD STAGE ---------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /app

# Install required native toolchain for AOT
RUN apt-get update && \
    apt-get install -y clang zlib1g-dev libkrb5-dev && \
    rm -rf /var/lib/apt/lists/*

COPY FrontHouseLetsEncrypt ./FrontHouseLetsEncrypt 
COPY FrontHouse.Common ./FrontHouse.Common

RUN cd FrontHouseLetsEncrypt; dotnet publish FrontHouseLetsEncrypt.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o /app/out

# --------- RUNTIME STAGE ---------
FROM ubuntu:22.04 AS runtime
WORKDIR /app

# Install SSL dependencies for HTTPS
RUN apt-get update && \
    apt-get install -y ca-certificates libssl3 && \
    rm -rf /var/lib/apt/lists/*

# Copy AOT build output
COPY --from=build /app/out/ ./
COPY FrontHouseLetsEncrypt/certs/proxy.pfx ./certs/proxy.pfx

# Remove debug symbol file
RUN rm -f FrontHouseLetsEncrypt.dbg

# Set executable permissions
RUN chmod +x FrontHouseLetsEncrypt

# Expose HTTP and HTTPS ports
EXPOSE 80 443

# Set environment variable to listen on both HTTP and HTTPS
ENV ASPNETCORE_URLS=http://0.0.0.0:80;https://0.0.0.0:443

ENTRYPOINT ["./FrontHouseLetsEncrypt"]
#ENTRYPOINT ["bash"]