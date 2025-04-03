# --------- BUILD STAGE ---------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY ["FrontHouseClient/FrontHouseClient.csproj", "FrontHouseClient/"]
COPY ["FrontHouse.Common/FrontHouse.Common.csproj", "FrontHouse.Common/"]
RUN dotnet restore "FrontHouseClient/FrontHouseClient.csproj"
COPY . .
WORKDIR "/src/FrontHouseClient"
RUN dotnet build "FrontHouseClient.csproj" -c Release -o /app/build
RUN dotnet publish "FrontHouseClient.csproj" -c Release -o /app/publish

# --------- RUNTIME STAGE ---------
FROM ubuntu:22.04 AS runtime
WORKDIR /app

# Install SSL dependencies for HTTPS
RUN apt-get update && \
    apt-get install -y ca-certificates libssl3 && \
    rm -rf /var/lib/apt/lists/*

# Copy AOT build output
COPY --from=build /app/publish .

# Remove debug symbol file
RUN rm -f FrontHouseClient.dbg

# Set executable permissions
RUN chmod +x FrontHouseClient

EXPOSE 5000

ENTRYPOINT ["./FrontHouseClient"]

