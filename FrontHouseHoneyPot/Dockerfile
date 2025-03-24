# --------- BUILD STAGE ---------
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /app

# Copy project files
COPY . ./

# Restore dependencies
RUN dotnet restore

# Publish as native AOT for Linux x64
RUN dotnet publish FrontHouseHoneyPot.csproj -c Release -r linux-x64 \
    -p:PublishAot=true --self-contained true -o /app/out

# --------- RUNTIME STAGE ---------
FROM debian:bullseye-slim AS runtime
WORKDIR /app

# Copy native AOT binary from build stage
COPY --from=build /app/out/ ./

# Ensure executable permissions
RUN chmod +x FrontHouseHoneyPot

# Expose the honeypot port
EXPOSE 5000

# (Optional) Use non-root user for runtime
# RUN adduser --disabled-password honeypotuser
# USER honeypotuser

# Entry point: native binary
ENTRYPOINT ["./FrontHouseHoneyPot"]
