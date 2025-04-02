using Newtonsoft.Json;
using StackExchange.Redis;
using System.Net.Sockets;

public class ProxyConfig
{
	public ProxyConfig()
	{
		Routes = new List<ProxyRoute>();
		Redis = new RedisConfig();
		SslCertPath = string.Empty;
		SslCertPassword = string.Empty;
	}

	public static ProxyConfig? Current { get; private set; }
	public List<ProxyRoute> Routes { get; set; }
	public string SslCertPath { get; set; }
	public string SslCertPassword { get; set; }

	public static ConnectionMultiplexer? RedisConnection { get; private set; }
	public RedisConfig Redis { get; set; }

	public static ProxyConfig Load(string path = "config.json")
	{
		var json = File.ReadAllText(path);
		var doc = JsonConvert.DeserializeObject<ProxyConfig>(json);

		var config = new ProxyConfig
		{
			Routes = doc?.Routes ?? new List<ProxyRoute>(),
			SslCertPath = EnvHelper.Require("SSL_CERT_PATH"),
			SslCertPassword = EnvHelper.Require("SSL_CERT_PASSWORD"),
			Redis = new RedisConfig
			{
				ConnectionString = EnvHelper.Require("REDIS_CONNECTIONSTRING"),
				RateLimitPrefix = EnvHelper.Get("REDIS_CLIENT_PREFIX", "CLIENT:") + EnvHelper.Get("REDIS_RATELIMITPREFIX", "ratelimit:")
			}
		};

		var options = ParseConnectionString(config.Redis.ConnectionString);
		RedisConnection = ConnectionMultiplexer.Connect(options);

		foreach (var route in config.Routes)
		{
			route.ClientCertificate?.StartWatcher();
		}

		Current = config;
		return config;
	}

	private static ConfigurationOptions ParseConnectionString(string connectionString)
	{
		var options = new ConfigurationOptions();

		try
		{
			if (connectionString.StartsWith("redis://") || connectionString.StartsWith("rediss://"))
			{
				var uri = new Uri(connectionString);
				
				// Set SSL based on scheme
				options.Ssl = uri.Scheme == "rediss";

				// Parse host and port
				options.EndPoints.Add(uri.Host, uri.Port > 0 ? uri.Port : 6379);

				// Parse username and password from UserInfo
				if (!string.IsNullOrEmpty(uri.UserInfo))
				{
					var credentials = uri.UserInfo.Split(':');
					if (credentials.Length == 2)
					{
						// If we have both username and password
						if (!string.IsNullOrEmpty(credentials[0]))
						{
							options.User = Uri.UnescapeDataString(credentials[0]);
						}
						options.Password = Uri.UnescapeDataString(credentials[1]);
					}
					else if (credentials.Length == 1)
					{
						// If we only have password (format redis://:<password>@host)
						options.Password = Uri.UnescapeDataString(credentials[0]);
					}
				}
			}
			else
			{
				// Handle legacy format (direct endpoint)
				options.EndPoints.Add(connectionString);
				options.Ssl = false;
			}

			return options;
		}
		catch (Exception ex)
		{
			throw new ArgumentException($"Invalid Redis connection string format: {ex.Message}", nameof(connectionString));
		}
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
}
