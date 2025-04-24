
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using System.Security.Cryptography.X509Certificates;

var builder = WebApplication.CreateBuilder(args);

// Add ACME services
builder.Services.AddSingleton<AcmeCertManager>();
builder.Services.AddHostedService<AcmeRenewalService>();

// HTTP challenge middleware
builder.Services.AddSingleton<ChallengeStore>();

var app = builder.Build();

// Serve ACME challenges
app.UseMiddleware<AcmeHttpChallengeMiddleware>();

// Test route
app.MapGet("/", () => "Hello via HTTPS with Let's Encrypt!");

await app.RunAsync();
