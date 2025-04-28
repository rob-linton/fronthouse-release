using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using DotNetEnv;
using Newtonsoft.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Grpc.HealthCheck;
using Grpc.Core;
using FrontHouseClient.Services;
using FrontHouseClient.Models.Config;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using FluentValidation.Results;
using System.IO;

var loggerFactory = LoggerFactory.Create(builder =>
{
	builder
		.SetMinimumLevel(LogLevel.Information)
		.AddConsole();
});

var logger = loggerFactory.CreateLogger<Program>();

try
{
	// Load environment variables
	Env.Load();

	// Load configuration from API
	string key = EnvHelper.Require("KEY");
	if (string.IsNullOrEmpty(key))
	{
		throw new ConfigurationException("API key is required", new List<ValidationFailure>());
	}
	var proxyConfig = await ProxyConfig.LoadFromApi(key);

	// Pretty print the configuration
	Console.WriteLine("Configuration:");
	Console.WriteLine(JsonConvert.SerializeObject(proxyConfig, Formatting.Indented));

	// Initialize services
	await BlacklistService.InitAsync();
	ProxyConfig.WatchConfigFromApi(key);
	ProxyConfig.StartHealthChecks();

	var builder = WebApplication.CreateBuilder(args);

	// Add gRPC
	builder.Services.AddGrpc(options =>
	{
		options.MaxReceiveMessageSize = null;
		options.MaxSendMessageSize = null;
		options.EnableDetailedErrors = true;
	});

	builder.Services.AddGrpcHealthChecks();
	builder.Services.AddControllers();

	// Load certificate initially
	CertLoader.LoadCertificate(proxyConfig);

	// Configure Kestrel with dynamic certificate selector
	builder.WebHost.ConfigureKestrel(options =>
	{
		options.ListenAnyIP(443, listenOptions =>
		{
			listenOptions.Protocols = HttpProtocols.Http1AndHttp2;
			listenOptions.UseHttps(httpsOptions =>
			{
				httpsOptions.ServerCertificateSelector = (context, hostname) =>
				{
					return CertLoader.GetCurrentCertificate();
				};
			});
		});
	});

	// Log version info
	Console.WriteLine($"FrontHouse Client v{VersionInfo.Version}");
	Console.WriteLine($"Build Date (AEST): {VersionInfo.BuildDate}");

	var app = builder.Build();

	app.UseRouting();
	app.UseWebSockets();
	app.UseMiddleware<ProxyMiddleware>();

	app.MapControllers();
	app.MapGrpcHealthChecksService();

	StartPeriodicConfigCheck(logger);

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

// ========== Helpers ==========

static void StartPeriodicConfigCheck(ILogger logger)
{
	Task.Run(async () =>
	{
		while (true)
		{
			try
			{
				if (ProxyConfig.Current != null)
				{
					logger.LogInformation("Checking for changes in ProxyConfig...");

					var latestConfig = await ProxyConfig.LoadFromApi(EnvHelper.Require("KEY"));

					if (CertLoader.UsingBase64Certificate() && CertLoader.NeedsReload(latestConfig))
					{
						logger.LogInformation("TLS certificate has changed (API delivered). Reloading...");
						CertLoader.LoadCertificate(latestConfig);
					}
				}
			}
			catch (Exception ex)
			{
				logger.LogError(ex, "Error during periodic config check");
			}

			await Task.Delay(TimeSpan.FromMinutes(5));
		}
	});
}

static class CertLoader
{
	private static X509Certificate2? _currentCertificate;
	private static string? _currentThumbprint;
	private static string? _watchedFilePath;
	private static FileSystemWatcher? _watcher;

	public static void LoadCertificate(ProxyConfig proxyConfig)
	{
		if (proxyConfig.Tls != null && !string.IsNullOrEmpty(proxyConfig.Tls.CertificateBase64))
		{
			var certBytes = Convert.FromBase64String(proxyConfig.Tls.CertificateBase64);
			_currentCertificate = new X509Certificate2(certBytes, proxyConfig.Tls.CertificatePassword);
			StopWatchingFile();
		}
		else if (!string.IsNullOrEmpty(proxyConfig.SslCertPath))
		{
			_currentCertificate = new X509Certificate2(proxyConfig.SslCertPath, proxyConfig.SslCertPassword);
			WatchFile(proxyConfig.SslCertPath);
		}
		else
		{
			throw new InvalidOperationException("No TLS or SSL certificate configuration provided.");
		}

		_currentThumbprint = _currentCertificate.Thumbprint;
	}

	public static X509Certificate2? GetCurrentCertificate()
	{
		return _currentCertificate;
	}

	public static bool NeedsReload(ProxyConfig latestConfig)
	{
		if (latestConfig.Tls != null && !string.IsNullOrEmpty(latestConfig.Tls.CertificateBase64))
		{
			var certBytes = Convert.FromBase64String(latestConfig.Tls.CertificateBase64);
			var tempCert = new X509Certificate2(certBytes, latestConfig.Tls.CertificatePassword);
			return tempCert.Thumbprint != _currentThumbprint;
		}
		else if (!string.IsNullOrEmpty(latestConfig.SslCertPath))
		{
			var tempCert = new X509Certificate2(latestConfig.SslCertPath, latestConfig.SslCertPassword);
			return tempCert.Thumbprint != _currentThumbprint;
		}

		return false;
	}

	public static bool UsingBase64Certificate()
	{
		return _watchedFilePath == null;
	}

	private static void WatchFile(string path)
	{
		StopWatchingFile();

		var fileInfo = new FileInfo(path);
		if (!fileInfo.Exists)
			throw new FileNotFoundException("Certificate file not found", path);

		_watchedFilePath = path;

		_watcher = new FileSystemWatcher(fileInfo.DirectoryName!, fileInfo.Name)
		{
			NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size
		};

		_watcher.Changed += (s, e) => OnCertificateFileChanged();
		_watcher.Created += (s, e) => OnCertificateFileChanged();
		_watcher.Renamed += (s, e) => OnCertificateFileChanged();
		_watcher.EnableRaisingEvents = true;
	}

	private static void StopWatchingFile()
	{
		_watcher?.Dispose();
		_watcher = null;
		_watchedFilePath = null;
	}

	private static void OnCertificateFileChanged()
	{
		try
		{
			if (_watchedFilePath == null)
				return;

			Console.WriteLine($"[CertLoader] Detected certificate file change. Reloading: {_watchedFilePath}");

			var tempCert = new X509Certificate2(_watchedFilePath);
			_currentCertificate = tempCert;
			_currentThumbprint = tempCert.Thumbprint;
		}
		catch (Exception ex)
		{
			Console.WriteLine($"[CertLoader] Failed to reload certificate: {ex}");
		}
	}
}
