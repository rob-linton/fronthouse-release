# FrontHouseSlackServer

> Component reference for a .NET 8 service. Use isolated resources and keep credentials out of Git. The [loopback demo](../README.md#reproduce-a-failure-on-loopback) does not require this service.

## Overview

**FrontHouseSlackServer** is an ASP.NET Core Web API that integrates Slack with the FrontHouse Web Application Firewall (WAF) management system. It enables users to manage WAF tenants and perform security operations directly from Slack using slash commands. The backend uses AWS S3 for lightweight state and configuration storage, making it suitable for serverless or containerized deployments.

---

## Features

- **Slack Slash Command Integration**: Manage WAF tenants, block/unblock IPs, check status, and more from Slack.
- **User-Tenant Linking**: Securely link/unlink Slack users to WAF tenants using tokens.
- **Channel Linking**: Designate Slack channels for WAF messages and logs.
- **AWS S3 Storage**: Store tokens, user-tenant links, and channel mappings in S3.
- **Request Verification**: All Slack requests are verified for authenticity using Slack's signing secret.
- **Role-based Authorization**: Only linked users with valid tokens can perform sensitive operations.

---

## Architecture

- **ASP.NET Core Web API** (C#, .NET 8)
- **SlackCommandRouter**: Main controller for handling Slack commands.
- **SlackSignatureVerifierMiddleware**: Middleware for verifying Slack request signatures.
- **AWS S3**: Used for storing tokens, user links, and channel mappings.

---

## Setup Instructions

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download)
- AWS account with S3 access
- Slack App with slash commands and a bot token

### 1. Clone the Repository
```sh

   git clone https://github.com/rob-linton/fronthouse.git
cd fronthouse/FrontHouseSlackServer
```

### 2. Configure Environment Variables

You can configure environment variables directly in your system, or by creating a `.env` file in the `FrontHouseSlackServer` directory. The application will read these settings at startup.

**Required environment variables:**

- `GIT_AWS_ACCESS_KEY_ID` — Your AWS access key ID
- `GIT_AWS_SECRET_ACCESS_KEY` — Your AWS secret access key
- `GIT_AWS_REGION` — AWS region (e.g., `us-east-1`)
- `GIT_MAIN_BUCKET_NAME` — Name of the S3 bucket to use for storing tokens, user links, and channel mappings
- `SLACK_SIGNING_SECRET` — Slack app signing secret for verifying incoming requests
- `SLACK_BOT_TOKEN` — Slack bot token for posting messages to channels


### 3. Build and Run
```sh
dotnet build
# For development
dotnet run
```

The server will listen for HTTP POST requests from Slack at `/slack/command`.

---

## Configuration

- **AWS S3**: Used for storing linkage and configuration data. The bucket must be created in advance.
- **Slack App**: Configure your Slack app to send slash commands to your server's `/slack/command` endpoint.

---

## Usage: Supported Slack Commands

| Command | Description |
|---------|-------------|
| `/fh-link <key> <token>` | Link your Slack user to a WAF tenant |
| `/fh-unlink <key>` | Unlink your Slack user from a tenant |
| `/fh-mytenants` | List tenants you are linked to |
| `/fh-ping [key]` | Ping the WAF API for a tenant |
| `/fh-block [key] <ip>` | Block an IP address for a tenant |
| `/fh-unblock [key] <ip>` | Unblock an IP address for a tenant |
| `/fh-status [key]` | Show status for a tenant |
| `/fh-setchannel <key> messages|logs` | Link the current channel for messages/logs |
| `/fh-showchannels <key>` | Show linked channels for a tenant |
| `/fh-tenantusers <key>` | List Slack users linked to a tenant |
| `/fh-help` | Show help and usage info |

- `[key]` is optional if you are linked to only one tenant.
- All commands require you to be linked to the tenant (except `/fh-link`).

---

## AWS S3 Usage

- **Tokens**: `<key>/token.txt` — Stores the access token for a tenant.
- **User Links**: `<key>/slack/<userId>` — Empty file indicating a Slack user is linked to a tenant.
- **Channel Links**: `<key>/channel-messages.txt`, `<key>/channel-logs.txt` — Store Slack channel IDs for messages/logs.

---

## Security

- **Slack Request Verification**: All incoming requests are verified using the Slack signing secret.
- **Authorization**: Only users linked to a tenant (with a valid token) can perform sensitive operations.
- **No tokens or secrets are ever sent to Slack or users.**

---

## Contribution & Support

- **Issues and PRs are welcome!**
- For questions or support, please open an issue or contact the project maintainer.

---

## License

First-party FrontHouse code by Rob Linton is available under the [MIT licence](../LICENSE).
