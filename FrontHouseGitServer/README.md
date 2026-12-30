# FrontHouseGitServer

> Component reference for a .NET 8 service. Use isolated resources and keep credentials out of Git. The [loopback demo](../README.md#reproduce-a-failure-on-loopback) does not require this service.

FrontHouseGitServer is a .NET 8.0 web application designed to interact with AWS S3 services. It utilizes the AWS SDK for S3 and DotNetEnv for environment variable management.

## Prerequisites

- .NET 8.0 SDK
- AWS account with S3 access

## Setup

1. Clone the repository to your local machine.
2. Navigate to the project directory.
3. Restore the required packages using the following command:
   ```bash
   dotnet restore
   ```
4. Build the project:
   ```bash
   dotnet build
   ```

## Configuration

The application requires certain environment variables to be set. You can use a `.env` file to manage these settings. Below is an example of the required `.env` file:

```plaintext
GIT_AWS_ACCESS_KEY_ID=your_access_key_id
GIT_AWS_SECRET_ACCESS_KEY=your_secret_access_key
GIT_AWS_REGION=your_region
GIT_MAIN_BUCKET_NAME=S3 bucket
```

- `GIT_AWS_ACCESS_KEY_ID`: Your AWS access key ID.
- `GIT_AWS_SECRET_ACCESS_KEY`: Your AWS secret access key.
- `GIT_AWS_REGION`: The AWS region where your S3 bucket is located.
- `GIT_MAIN_BUCKET_NAME`: The name of your main S3 bucket.

## Tenant access

Keep this prototype on a private test network with TLS and an access-controlled ingress. For an existing tenant, supply its token through the `X-Access-Token` request header. Older examples put tokens in the URL. The server now rejects that form. Keep credentials out of shell history, saved remotes, traces and build logs.

First-push enrolment is disabled by default. Only enable `GIT_ALLOW_ENROLMENT=true` in an isolated, administrator-controlled setup. Any client that can reach that setup can create a new tenant. Turn the setting off after provisioning. The administrator retrieves the generated token from the protected `<tenant>/token.txt` object in S3 and delivers it through a separate secure channel. Restrict read access to that object.

## Running the Application

To run the application, use the following command:

```bash
dotnet run
```

## Dependencies

- [AWSSDK.S3](https://www.nuget.org/packages/AWSSDK.S3/): AWS SDK for .NET to interact with S3.
- [DotNetEnv](https://www.nuget.org/packages/DotNetEnv/): A simple .NET library to load environment variables from a `.env` file.

## Contributing

Contributions are welcome! Please fork the repository and submit a pull request.

## License

First-party FrontHouse code by Rob Linton is available under the [MIT licence](../LICENSE).
