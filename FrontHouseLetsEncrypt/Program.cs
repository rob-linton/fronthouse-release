using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using System.Security.Cryptography.X509Certificates;
using System;

var builder = WebApplication.CreateBuilder(args);

//var certPath = Environment.GetEnvironmentVariable("SSL_CERT_PATH") ?? "./certs/proxy.pfx";
//var certPassword = Environment.GetEnvironmentVariable("SSL_CERT_PASSWORD") ?? throw new InvalidOperationException("Set SSL_CERT_PASSWORD before issuing certificates.");

// Load the certificate from the .pfx file
//var certificate = new X509Certificate2(certPath, certPassword);

// Configure Kestrel to use the certificate
builder.WebHost.ConfigureKestrel(options =>
{
	options.ListenAnyIP(80);
	//options.ConfigureHttpsDefaults(httpsOptions =>
    // {
    //     httpsOptions.ServerCertificate = certificate;
    //});
});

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
