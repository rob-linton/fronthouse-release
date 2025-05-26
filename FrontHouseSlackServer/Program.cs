using Amazon.S3;
using Amazon.Extensions.NETCore.Setup;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddHttpClient();
builder.Services.AddAWSService<IAmazonS3>();

var app = builder.Build();
app.UseMiddleware<SlackSignatureVerifierMiddleware>();
app.MapControllers();
app.Run();
