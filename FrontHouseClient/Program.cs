using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using DotNetEnv;
using Newtonsoft.Json;
using Grpc.HealthCheck;
using Grpc.Core;
using FrontHouseClient.Services;
using FrontHouseClient.Models.Config;
using FrontHouseClient.Middleware;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using FluentValidation.Results;
using System.IO;
using FrontHouseClient;

// Create logger early
var loggerFactory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Information).AddConsole());
var logger = loggerFactory.CreateLogger<Program>();

try
{
	Env.Load();

	Console.WriteLine("--------------------------------------------------------------------------------");
	Console.WriteLine($"FrontHouse Client v{VersionInfo.Version}");
	Console.WriteLine($"Build Date (AEST): {VersionInfo.BuildDate}");
	Console.WriteLine("--------------------------------------------------------------------------------");

	var key = EnvHelper.Require("KEY");
	var proxyConfig = await ProxyConfig.LoadFromApi(key);

	//Console.WriteLine("Configuration:");
	//Console.WriteLine(JsonConvert.SerializeObject(proxyConfig, Formatting.Indented));

	// Move BlacklistService init after app build
	ProxyConfig.WatchConfigFromApi(key);
	ProxyConfig.StartHealthChecks();
	Helpers.CertLoader.LoadCertificate(proxyConfig);

	var builder = WebApplication.CreateBuilder(args);

	// Add HttpClient for ConnectionDataReporterService and BlacklistService
	builder.Services.AddHttpClient();
	builder.Services.AddHttpClient("blacklist", client =>
	{
		client.Timeout = TimeSpan.FromSeconds(10);
	});
	
	// Add Connection Tracking services
	builder.Services.AddSingleton<ConnectionTracker>();
	builder.Services.AddHostedService<ConnectionDataReporterService>();

	builder.Services.AddGrpc(options =>
	{
		options.MaxReceiveMessageSize = null;
		options.MaxSendMessageSize = null;
		options.EnableDetailedErrors = true;
	});
	builder.Services.AddGrpcHealthChecks();
	builder.Services.AddControllers();

	builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
	builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);
	builder.Logging.AddFilter("Microsoft.Kestrel", LogLevel.Warning);
	builder.Logging.AddFilter("Grpc", LogLevel.Warning);
	builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
	builder.Logging.AddFilter("System.Net.Http.Http2", LogLevel.Warning);

	builder.WebHost.ConfigureKestrel(options =>
	{
#if DEBUG
		// Configure HTTP endpoint
		options.ListenAnyIP(80, listenOptions =>
		{
			listenOptions.Protocols = HttpProtocols.Http1;
		});
#endif
		options.AddServerHeader = false;

		options.ListenAnyIP(443, listenOptions =>
		{
			listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
			listenOptions.UseHttps(httpsOptions =>
			{
				httpsOptions.ServerCertificateSelector = (_, _) => Helpers.CertLoader.GetCurrentCertificate();
			});
		});
		options.Limits.MaxRequestBodySize = null; // No limit
		options.Limits.MaxRequestLineSize = 8192; // 8 KB
		options.Limits.MaxRequestBufferSize = 1048576; // 1 MB
		options.Limits.MaxResponseBufferSize = 1048576; // 1 MB
	});

	// Register the log file watcher service
	builder.Services.AddHostedService<FrontHouseClient.Services.LogFileWatcherService>();

	var app = builder.Build();
	
	// Initialize BlacklistService with IServiceProvider
	await BlacklistService.InitAsync(app.Services);
	
	app.Use(async (context, next) =>
	{
		context.Response.OnStarting(() =>
		{
			if (!string.IsNullOrEmpty(proxyConfig.ServerHeader))
			{
				context.Response.Headers["Server"] = proxyConfig.ServerHeader;
			}
			return Task.CompletedTask;
		});

		await next();
	});

	app.UseRouting();
	app.UseWebSockets();
	
	// Add connection tracking middleware BEFORE ProxyMiddleware
	app.UseMiddleware<ConnectionTrackingMiddleware>();
	app.UseMiddleware<ProxyMiddleware>();

	app.MapControllers();
	app.MapGrpcHealthChecksService();

	Helpers.StartPeriodicConfigCheck(logger);

	await app.RunAsync();
}
catch (ConfigurationException ex)
{
	logger.LogError(ex, "Configuration error");
	foreach (var error in ex.Errors)
		logger.LogError("  {Property}: {Error}", error.PropertyName, error.ErrorMessage);
	Environment.Exit(1);
}
catch (Exception ex)
{
	logger.LogError(ex, "Application startup failed");
	Environment.Exit(1);
}



