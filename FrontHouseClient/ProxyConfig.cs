using Newtonsoft.Json;
using StackExchange.Redis;
using System.Net.Sockets;
using FrontHouse.Common;
using System.Security.Cryptography.X509Certificates;
using FrontHouseClient.Models.Config;
using System.ComponentModel;
using System.Text.Json;

public class ProxyConfig : INotifyPropertyChanged
{
	public event PropertyChangedEventHandler? PropertyChanged;

	protected void OnPropertyChanged(string propertyName)
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
	}

	private List<ProxyRoute> _routes = null!;
	private TlsConfig _tls = null!;
	private ApiConfig _api = null!;
	private RedisConfig _redis = null!;
	private SlackConfig? _slack;

	public ProxyConfig()
	{
		Routes = new List<ProxyRoute>();
		Redis = new RedisConfig();
		Tls = new TlsConfig();
		Api = new ApiConfig();
	}

	public static ProxyConfig? Current { get; private set; }
	public List<ProxyRoute> Routes
	{
		get => _routes;
		set
		{
			if (_routes != value)
			{
				_routes = value;
				OnPropertyChanged(nameof(Routes));
			}
		}
	}
	public TlsConfig Tls
	{
		get => _tls;
		set
		{
			if (_tls != value)
			{
				_tls = value;
				OnPropertyChanged(nameof(Tls));
			}
		}
	}
	public ApiConfig Api
	{
		get => _api;
		set
		{
			if (_api != value)
			{
				_api = value;
				OnPropertyChanged(nameof(Api));
			}
		}
	}
	public static IConnectionMultiplexer? RedisConnection { get; private set; }
	public RedisConfig Redis
	{
		get => _redis;
		set
		{
			if (_redis != value)
			{
				_redis = value;
				OnPropertyChanged(nameof(Redis));
			}
		}
	}

	// For backward compatibility with .env file configuration
	[JsonIgnore]
	public string SslCertPath { get; set; } = string.Empty;

	[JsonIgnore]
	public string SslCertPassword { get; set; } = string.Empty;

	public string Mode { get; set; } = "training";

	//public AppConfig AppConfig { get; set; } = new AppConfig();

	public string? ServerHeader { get; set; }

	public string? Comment { get; set; }

	public SlackConfig? Slack
	{
		get => _slack;
		set
		{
			if (_slack != value)
			{
				_slack = value;
				OnPropertyChanged(nameof(Slack));
			}
		}
	}

	public static async Task<ProxyConfig> LoadAsync(string key, ILogger? logger = null)
	{
		try
		{
			var config = await ConfigLoader.LoadConfigAsync(key, logger);
			Current = config;
			
			// If no base64 certificate in config, try environment variables
			if (string.IsNullOrEmpty(config.Tls.CertificateBase64))
			{
				config.SslCertPath = EnvHelper.Get("SSL_CERT_PATH", string.Empty);
				config.SslCertPassword = EnvHelper.Get("SSL_CERT_PASSWORD", string.Empty);
			}

			// If no API credentials in config, try environment variables
			if (string.IsNullOrEmpty(config.Api.Key))
			{
				config.Api.Key = EnvHelper.Get("KEY", string.Empty);
			}
			if (string.IsNullOrEmpty(config.Api.Token))
			{
				config.Api.Token = EnvHelper.Get("TOKEN", string.Empty);
			}

			if (string.IsNullOrEmpty(config.Redis.ConnectionString))
			{
				config.Redis.ConnectionString = EnvHelper.Get("REDIS_CONNECTION", string.Empty);
			}

			if (string.IsNullOrEmpty(config.ServerHeader))
			{
				config.ServerHeader = EnvHelper.Get("SERVER_HEADER", string.Empty);
			}

			RedisConnection = RedisConnectionFactory.GetConnection(config.Redis.ConnectionString);

			foreach (var route in config.Routes)
			{
				route.ClientCertificate?.StartWatcher();
			}

			return config;
		}
		catch (Exception ex)
		{
			Console.WriteLine($"❌ [ProxyConfig] Failed to load config: {ex.Message}");
			// Fail open: return a minimal config
			var fallback = new ProxyConfig();
			Current = fallback;
			return fallback;
		}
	}
	// initial load entry point
	public static async Task<ProxyConfig> LoadFromApi(string key, ILogger? logger = null)
	{
		// load configuration from an API
		logger?.LogInformation($"Loading configuration from API: {key}");
		var config = await LoadAsync(key, logger);
		Current = config;
		return config;
	}

	public static void WatchConfig(ILogger? logger = null)
	{
		if (Current == null)
			throw new InvalidOperationException("ProxyConfig.Current is not loaded.");

		Current.PropertyChanged += (sender, args) =>
		{
			logger?.LogInformation($"[CONFIG] Property {args.PropertyName} changed at {DateTime.Now}");
		};
	}

	public static void WatchConfigFromApi(string key, ILogger? logger = null)
	{
		logger?.LogInformation($"Watching configuration changes from API: {key}");

		var cancellationTokenSource = new CancellationTokenSource();
		var token = cancellationTokenSource.Token;

		Task.Run(async () =>
		{
			string? previousConfigJson = null;

			while (!token.IsCancellationRequested)
			{
				try
				{
				var newConfig = await ConfigLoader.LoadConfigAsync(key, logger);

					// Explicitly use System.Text.Json.JsonSerializer
					var newConfigJson = System.Text.Json.JsonSerializer.Serialize(newConfig, ConfigLoader.JsonOptions);

					if (previousConfigJson != newConfigJson)
					{
						Current = newConfig;
						previousConfigJson = newConfigJson;

						logger?.LogInformation("Configuration updated from API.");
						Console.WriteLine("Configuration updated from API.");

						// Download OWASP CRS files when config.json changes
						await ConfigLoader.DownloadOwaspCrsFilesAsync(key, "/app/owasp", logger);
					}
					else
					{
						logger?.LogInformation("Configuration unchanged, skipping OWASP CRS download.");
					}
				}
				catch (Exception ex)
				{
					logger?.LogError(ex, "Error updating configuration from API.");
				}

				await Task.Delay(TimeSpan.FromMinutes(2), token);
			}
		}, token);
	}

	public static void StartHealthChecks()
	{
		if (Current == null)
			throw new InvalidOperationException("ProxyConfig.Current is not loaded.");

		foreach (var route in Current.Routes)
		{
			foreach (var target in route.Targets)
			{
				if (target.HealthCheck == null) continue;

				var check = target.HealthCheck;
				var uri = new Uri(target.Url);

				Task.Run(async () =>
				{
					while (true)
					{
						try
						{
							bool healthy = check.Type switch
							{
								"http" => await CheckHttp(uri, check.Path),
								"tcp" => await CheckTcp(uri.Host, uri.Port),
								_ => true
							};

							target.IsHealthy = healthy;
						}
						catch
						{
							target.IsHealthy = false;
						}

						await Task.Delay(TimeSpan.FromSeconds(check.IntervalSeconds));
					}
				});
			}
		}
	}

	private static async Task<bool> CheckHttp(Uri baseUri, string path)
	{
		var client = new HttpClient();
		var response = await client.GetAsync(new Uri(baseUri, path));
		return response.IsSuccessStatusCode;
	}

	private static async Task<bool> CheckTcp(string host, int port)
	{
		try
		{
			using var client = new TcpClient();
			var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
			await client.ConnectAsync(host, port, cts.Token);
			return true;
		}
		catch
		{
			return false;
		}
	}

	// Helper method to get the Redis prefix
	public string GetRedisPrefix()
	{
		return (Api.Key ?? EnvHelper.Get("KEY", string.Empty)) + ":";
	}

	public X509Certificate2? GetServerCertificate()
	{
		// First try base64 certificate from config.json
		if (!string.IsNullOrEmpty(Tls.CertificateBase64))
		{
			try
			{
				var certBytes = Convert.FromBase64String(Tls.CertificateBase64);
				return new X509Certificate2(certBytes, Tls.CertificatePassword);
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Failed to load base64 certificate: {ex.Message}");
			}
		}
		
		// Fall back to file-based certificate from environment variables
		if (!string.IsNullOrEmpty(SslCertPath))
		{
			try
			{
				return new X509Certificate2(SslCertPath, SslCertPassword);
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Failed to load certificate file: {ex.Message}");
			}
		}

		return null;
	}
}
