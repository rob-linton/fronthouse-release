using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using DotNetEnv;
using Newtonsoft.Json;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Builder;

var config = ProxyConfig.Load();
ProxyConfig.WatchConfig();
ProxyConfig.StartHealthChecks();
BlacklistService.InitAsync().Wait();

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();

// Log version information
Console.WriteLine($"FrontHouse Client v{VersionInfo.Version}");
Console.WriteLine($"Build Date (AEST): {VersionInfo.BuildDate}");

var app = builder.Build();
builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.None);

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
