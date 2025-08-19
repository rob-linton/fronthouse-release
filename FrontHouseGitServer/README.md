# 🔐 FrontHouseGitServer

**FrontHouseGitServer** is a Git protocol implementation providing centralized configuration management with S3 backend storage, token-based authentication, and multi-tenant support for the FrontHouse WAF ecosystem.

---

## 📦 Summary

- 🌐 Full Git protocol support (push/pull/clone)
- ☁️ AWS S3 backend for configuration storage
- 🔑 Token-based tenant authentication
- ✅ Configuration validation with FluentValidation
- 🏫 Multi-tenant isolation
- 🔄 Automatic configuration deployment

---

## 🚀 Full Feature List

### 🌐 Git Protocol Support

- ✅ **Standard Git operations**: clone, push, pull, fetch
- ✅ **HTTP(S) transport** with Git Smart HTTP protocol
- ✅ **Reference management** for branches and tags
- ✅ **Pack file handling** for efficient transfers
- ✅ **Shallow cloning** support
- ✅ **Progress reporting** during operations

### 🔐 Security & Authentication

- ✅ **Token-based authentication** per tenant
- ✅ **Tenant isolation** with separate repositories
- ✅ **Access token generation** with expiration
- ✅ **HTTPS enforcement** for secure transport
- ✅ **Rate limiting** per tenant
- ✅ **Audit logging** of all operations

### ☁️ S3 Configuration Storage

- ✅ **Automatic S3 upload** on git push
- ✅ **Configuration versioning** via Git commits
- ✅ **Bucket-per-tenant** organization
- ✅ **Configuration validation** before storage
- ✅ **Rollback support** through Git history
- ✅ **Metadata tagging** for tracking

### ✅ Configuration Validation

- ✅ **JSON schema validation** for config.json
- ✅ **FluentValidation rules** for business logic
- ✅ **Pre-push hooks** for validation
- ✅ **Error reporting** with detailed messages
- ✅ **Custom validation rules** per tenant

---

## 📋 Prerequisites

- .NET 8.0 SDK
- AWS account with S3 access
- Git CLI tools installed

---

## 🔨 Building and Running

### Build Commands

**Build the project:**
```bash
dotnet build FrontHouseGitServer.csproj
```

**Run locally:**
```bash
dotnet run
```

**Docker build:**
```bash
# From repository root
./build-fronthouse-git.sh

# Or manually
docker build -f FrontHouseGitServer/Dockerfile -t registry.invalid/example/fronthouse-git-server .
```

**Docker run:**
```bash
docker run -p 5050:5050 \
  -e GIT_AWS_ACCESS_KEY_ID=your-key \
  -e GIT_AWS_SECRET_ACCESS_KEY=your-secret \
  -e GIT_AWS_REGION=us-east-1 \
  -e GIT_MAIN_BUCKET_NAME=fronthouse-configs \
  registry.invalid/example/fronthouse-git-server
```

---

## 🔧 Configuration

### Environment Variables

Create a `.env` file in the project directory:

```env
# AWS S3 Configuration
GIT_AWS_ACCESS_KEY_ID=your_access_key_id
GIT_AWS_SECRET_ACCESS_KEY=your_secret_access_key
GIT_AWS_REGION=us-east-1
GIT_MAIN_BUCKET_NAME=fronthouse-configs

# Server Configuration
GIT_SERVER_PORT=5050
GIT_REPO_BASE_PATH=/var/git/repos

# Authentication
GIT_ADMIN_TOKEN=secure-admin-token
GIT_TOKEN_EXPIRY_DAYS=30
```

| Variable | Description | Default |
|----------|-------------|---------|  
| `GIT_AWS_ACCESS_KEY_ID` | AWS access key ID | *(required)* |
| `GIT_AWS_SECRET_ACCESS_KEY` | AWS secret access key | *(required)* |
| `GIT_AWS_REGION` | AWS region for S3 | us-east-1 |
| `GIT_MAIN_BUCKET_NAME` | Main S3 bucket name | *(required)* |
| `GIT_SERVER_PORT` | Server listening port | 5050 |
| `GIT_REPO_BASE_PATH` | Base path for Git repos | /var/git/repos |
| `GIT_ADMIN_TOKEN` | Admin authentication token | *(required)* |
| `GIT_TOKEN_EXPIRY_DAYS` | Token expiration period | 30 |

---

## 🚀 Usage

### Client Setup

**1. Generate access token:**
```bash
curl -X POST https://git.fronthouse.com/api/tokens \
  -H "X-Admin-Token: admin-token" \
  -d '{"tenant": "tenant-123", "expires": "2025-12-31"}'
```

**2. Clone repository:**
```bash
git clone https://tenant-123:token@git.fronthouse.com/tenant-123.git
cd tenant-123
```

**3. Push configuration:**
```bash
# Add your config.json
cp /path/to/config.json .
git add config.json
git commit -m "Update WAF configuration"
git push origin main
```

**4. Configuration is automatically:**
- Validated against schema
- Uploaded to S3 bucket
- Deployed to WAF instances

### API Endpoints

| Endpoint | Method | Description |
|----------|--------|-------------|  
| `/api/tokens` | POST | Generate tenant access token |
| `/api/tokens/{tenant}` | GET | Get token information |
| `/api/tokens/{tenant}` | DELETE | Revoke access token |
| `/api/validate` | POST | Validate configuration |
| `/{tenant}.git/*` | Git | Git protocol operations |

---

## 📦 Dependencies

- **AWSSDK.S3** (v4.0.0.7) - AWS SDK for S3 operations
- **DotNetEnv** (v3.1.1) - Environment variable management
- **FluentValidation** (v11.10.0) - Configuration validation
- **LibGit2Sharp** (v0.30.0) - Git protocol implementation
- **ASP.NET Core** (v8.0) - Web framework

---

## 🔄 Integration Points

### With FrontHouseClient
- Pulls configuration from S3 on startup
- Hot-reloads when new configs are pushed
- Validates against same schema

### With FrontHouseApi  
- Manages tenant tokens via API
- Triggers configuration deployments
- Validates configurations before storage

### With CI/CD Pipeline
- Git push triggers validation
- Automated deployment to production
- Rollback via Git revert

---

## 🔐 Security Best Practices

1. **Use IAM roles** instead of access keys in production
2. **Enable S3 versioning** for configuration history
3. **Implement bucket policies** for access control
4. **Use HTTPS only** for Git operations
5. **Rotate tokens regularly** (30-day default)
6. **Enable CloudTrail** for audit logging
7. **Encrypt S3 buckets** with KMS keys

---

## 🛠️ Troubleshooting

### Common Issues

**Authentication failures:**
- Verify token is not expired
- Check tenant ID matches token
- Ensure admin token is correct

**S3 upload errors:**
- Verify AWS credentials are valid
- Check S3 bucket exists and is accessible
- Ensure proper IAM permissions

**Validation failures:**
- Review config.json against schema
- Check for required fields
- Validate JSON syntax

---

## 📄 License

Part of the FrontHouse WAF system - Enterprise License 