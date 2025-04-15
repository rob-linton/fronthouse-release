using Newtonsoft.Json;
using StackExchange.Redis;
using System.Net.Sockets;
using FrontHouse.Common;
using System.Security.Cryptography.X509Certificates;

public class ProxyConfig
{
	public ProxyConfig()
	{
		Routes = new List<ProxyRoute>();
		Redis = new RedisConfig();
		Tls = new TlsConfig();
		Api = new ApiConfig();
	}

	public static ProxyConfig? Current { get; private set; }
	public List<ProxyRoute> Routes { get; set; }
	public TlsConfig Tls { get; set; }
	public ApiConfig Api { get; set; }
	public static IConnectionMultiplexer? RedisConnection { get; private set; }
	public RedisConfig Redis { get; set; }

	// For backward compatibility with .env file configuration
	[JsonIgnore]
	public string SslCertPath { get; set; } = string.Empty;

	[JsonIgnore]
	public string SslCertPassword { get; set; } = string.Empty;

	public static ProxyConfig Load(string path = "config.json")
	{
		var json = File.ReadAllText(path);
		var doc = JsonConvert.DeserializeObject<ProxyConfig>(json);

		var config = new ProxyConfig
		{
			Routes = doc?.Routes ?? new List<ProxyRoute>(),
			Tls = doc?.Tls ?? new TlsConfig(),
			Api = doc?.Api ?? new ApiConfig(),
			Redis = new RedisConfig
			{
				ConnectionString = EnvHelper.Require("REDIS_CONNECTION"),
				RateLimitPrefix = (doc?.Api?.Key ?? EnvHelper.Get("KEY", string.Empty)) + ":ratelimit:"
			}
		};

		// If no base64 certificate in config.json, try environment variables
		if (string.IsNullOrEmpty(config.Tls.CertificateBase64))
		{
			config.SslCertPath = EnvHelper.Get("SSL_CERT_PATH", string.Empty);
			config.SslCertPassword = EnvHelper.Get("SSL_CERT_PASSWORD", string.Empty);
		}

		// If no API credentials in config.json, try environment variables
		if (string.IsNullOrEmpty(config.Api.Key))
		{
			config.Api.Key = EnvHelper.Get("KEY", string.Empty);
		}
		if (string.IsNullOrEmpty(config.Api.Token))
		{
			config.Api.Token = EnvHelper.Get("TOKEN", string.Empty);
		}

		RedisConnection = RedisConnectionFactory.GetConnection(config.Redis.ConnectionString);

		foreach (var route in config.Routes)
		{
			route.ClientCertificate?.StartWatcher();
		}

		Current = config;
		return config;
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

	public static void WatchConfig(string path = "config.json")
	{
		var configPath = Path.GetFullPath(path);
		var dir = Path.GetDirectoryName(configPath);
		var file = Path.GetFileName(configPath);

		if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(file))
			throw new InvalidOperationException("Invalid config.json path for watcher.");

		var watcher = new FileSystemWatcher(dir, file)
		{
			Filter = file,
			NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime
		};

		watcher.Changed += (s, e) =>
		{
			try
			{
				Load(path);
				Console.WriteLine($"[CONFIG] Reloaded at {DateTime.Now}");
			}
			catch (Exception ex)
			{
				Console.WriteLine($"[CONFIG] Reload failed: {ex.Message}");
			}
		};

		watcher.EnableRaisingEvents = true;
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
}
