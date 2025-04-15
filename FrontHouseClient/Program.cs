using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using DotNetEnv;
using Newtonsoft.Json;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Grpc.HealthCheck;
using Grpc.Core;
using FrontHouseClient.Services;
using FrontHouseClient.Models.Config;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography.X509Certificates;

var loggerFactory = LoggerFactory.Create(builder =>
{
	builder
		.SetMinimumLevel(LogLevel.Information)
		.AddConsole();
});

var logger = loggerFactory.CreateLogger<Program>();

try
{
	// Load environment variables from .env file
	Env.Load();

	// Load and validate configuration
	var config = await ConfigLoader.LoadConfigAsync("config.json", logger);

	// Pretty print the route configuration
	Console.WriteLine("Route Configuration:");
	Console.WriteLine(JsonConvert.SerializeObject(config.Routes, Formatting.Indented));


	// Initialize services with validated configuration
	await BlacklistService.InitAsync();
	
	ProxyConfig.WatchConfig();
	ProxyConfig.StartHealthChecks();

	var builder = WebApplication.CreateBuilder(args);

	// Add gRPC configuration
	builder.Services.AddGrpc(options =>
	{
		options.MaxReceiveMessageSize = null; // No limit
		options.MaxSendMessageSize = null;    // No limit
		options.EnableDetailedErrors = true;
	});

	// Add gRPC Health Checks
	builder.Services.AddGrpcHealthChecks();

	// Configure Kestrel
	builder.WebHost.ConfigureKestrel(options =>
	{
		// Configure HTTP endpoint
		options.ListenAnyIP(80, listenOptions =>
		{
			listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
		});

		// Configure HTTPS endpoint
		if (config.Tls != null && !string.IsNullOrEmpty(config.Tls.CertificateBase64))
		{
			options.ListenAnyIP(443, listenOptions =>
			{
				listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
				
				// Use the new TLS configuration if available
				var certBytes = Convert.FromBase64String(config.Tls.CertificateBase64);
				var cert = new X509Certificate2(certBytes, config.Tls.CertificatePassword);
				listenOptions.UseHttps(cert);
			});
		}
		// Fallback to legacy SSL configuration
		else if (!string.IsNullOrEmpty(config.SslCertPath))
		{
			options.ListenAnyIP(443, listenOptions =>
			{
				listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
				listenOptions.UseHttps(config.SslCertPath, config.SslCertPassword);
			});
		}
	});

	builder.Services.AddControllers();

	// Log version information
	Console.WriteLine($"FrontHouse Client v{VersionInfo.Version}");
	Console.WriteLine($"Build Date (AEST): {VersionInfo.BuildDate}");

	var app = builder.Build();

	// Configure middleware
	app.UseRouting();
	app.UseWebSockets();
	app.UseMiddleware<ProxyMiddleware>();

	// Map controllers and health check endpoint
	app.MapControllers();
	app.MapGrpcHealthChecksService();

	// Run the application
	await app.RunAsync();
}
catch (ConfigurationException ex)
{
	logger.LogError(ex, "Configuration error");
	foreach (var error in ex.Errors)
	{
		logger.LogError("  {Property}: {Error}", error.PropertyName, error.ErrorMessage);
	}
	Environment.Exit(1);
}
catch (Exception ex)
{
	logger.LogError(ex, "Application startup failed");
	Environment.Exit(1);
}
