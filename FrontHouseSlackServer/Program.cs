using Amazon.S3;
using Amazon.Extensions.NETCore.Setup;
using DotNetEnv;

Env.Load();

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://0.0.0.0:5000");
builder.Services.AddControllers();
builder.Services.AddHttpClient();

// Explicitly configure AWSOptions using GIT_ environment variables
var awsAccessKeyId = Environment.GetEnvironmentVariable("GIT_AWS_ACCESS_KEY_ID");
var awsSecretAccessKey = Environment.GetEnvironmentVariable("GIT_AWS_SECRET_ACCESS_KEY");
var awsRegion = Environment.GetEnvironmentVariable("GIT_AWS_REGION");

if (string.IsNullOrEmpty(awsAccessKeyId) || string.IsNullOrEmpty(awsSecretAccessKey) || string.IsNullOrEmpty(awsRegion))
{
    throw new InvalidOperationException("GIT_AWS_ACCESS_KEY_ID, GIT_AWS_SECRET_ACCESS_KEY, and GIT_AWS_REGION must be set in the environment.");
}

var awsOptions = new AWSOptions
{
    Credentials = new Amazon.Runtime.BasicAWSCredentials(awsAccessKeyId, awsSecretAccessKey),
    Region = Amazon.RegionEndpoint.GetBySystemName(awsRegion)
};

builder.Services.AddDefaultAWSOptions(awsOptions);
builder.Services.AddAWSService<IAmazonS3>();

var app = builder.Build();
app.UseMiddleware<SlackSignatureVerifierMiddleware>();
app.MapControllers();
app.Run();
