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

var config = ProxyConfig.Load();
ProxyConfig.WatchConfig();
ProxyConfig.StartHealthChecks();
BlacklistService.InitAsync().Wait();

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

// Configure Kestrel for HTTP/2
builder.WebHost.ConfigureKestrel(options =>
{
	options.ListenAnyIP(80, listenOptions =>
	{
		listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
	});

	if (!string.IsNullOrEmpty(config.SslCertPath))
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

Host.CreateDefaultBuilder(args)
	.ConfigureWebHostDefaults(webBuilder =>
	{
		webBuilder.ConfigureKestrel(serverOptions =>
		{
			serverOptions.ListenAnyIP(80);
			if (!string.IsNullOrEmpty(config.SslCertPath))
			{
				serverOptions.ListenAnyIP(443, listenOptions =>
				{
					listenOptions.UseHttps(config.SslCertPath, config.SslCertPassword);
				});
			}
		})
		.UseStartup<Startup>();
	})
	.Build()
	.Run();
