# FrontHouse Git Server

This project implements a simple Git server using ASP.NET Core, integrated with AWS S3 for storage. It supports HTTP Basic Authentication with Personal Access Tokens.

## Server-Side Setup

### Prerequisites
- .NET 8.0 SDK
- AWS Account with S3 access
- AWS credentials configured in the `.env` file

### Configuration
1. **.env File**: Configure your AWS credentials and region in the `.env` file.
   ```plaintext
   AWS_ACCESS_KEY_ID=your_access_key_id
   AWS_SECRET_ACCESS_KEY=your_secret_access_key
   AWS_REGION=your_region
   ```

2. **Install Dependencies**: Ensure all necessary packages are installed.
   ```bash
   dotnet restore
   ```

3. **Run the Server**: Start the server using the .NET CLI.
   ```bash
   dotnet run
   ```

### Endpoints
- **POST /git-receive-pack**: Handles Git push requests, verifies tokens, and stores data in S3.

## Client-Side Usage

### Prerequisites
- Git installed on your local machine

### Steps
1. **Initialize a Git Repository**:
   ```bash
   git init
   ```

2. **Add Remote Repository**:
   ```bash
   git remote add origin https://git.example.invalid
   ```

3. **Push Changes with Authentication**:
   Use the tenant ID as the username and the token as the password.
   ```bash
   git push https://tenantId:your_token_here@git.example.invalid
   ```

### Notes
- Ensure your token is securely stored and not exposed in your code or logs.
- Replace `tenantId` and `your_token_here` with your actual tenant ID and token.

## Security
- Tokens are stored securely in AWS S3 and verified on each request.
- Ensure your `.env` file is not included in version control to protect your credentials.

## Troubleshooting
- **401 Unauthorized**: Check if your token is correct and included in the request.
- **500 Internal Server Error**: Verify your AWS credentials and S3 bucket permissions.

## License
This project is licensed under the MIT License. 