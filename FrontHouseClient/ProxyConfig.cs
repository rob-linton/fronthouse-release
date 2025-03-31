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

	public static ProxyConfig Current { get; private set; }
	public List<ProxyRoute> Routes { get; set; }
	public string SslCertPath { get; set; }
	public string SslCertPassword { get; set; }

	public static ConnectionMultiplexer RedisConnection { get; private set; }
	public RedisConfig Redis { get; set; }

	public static ProxyConfig Load(string path = "config.json")
	{
		var json = File.ReadAllText(path);
		var doc = JsonConvert.DeserializeObject<ProxyConfig>(json);

		// ⬇️ Create config and populate non-route fields from .env
		var config = new ProxyConfig
		{
			Routes = doc.Routes ?? new List<ProxyRoute>(),
			SslCertPath = EnvHelper.Require("SSL_CERT_PATH"),
			SslCertPassword = EnvHelper.Require("SSL_CERT_PASSWORD"),

			Redis = new RedisConfig
			{
				ConnectionString = EnvHelper.Require("REDIS_CONNECTIONSTRING"),
				RateLimitPrefix = EnvHelper.Get("REDIS_RATELIMITPREFIX", "ratelimit:")
			}
		};

		var options = new ConfigurationOptions
		{
			EndPoints = { config.Redis.ConnectionString }
#if DEBUG
			// No SSL in debug
#else
            ,Ssl = true
#endif
		};

		// ⬇️ Connect Redis once
		RedisConnection = ConnectionMultiplexer.Connect(options);
		

		// ⬇️ Watch client certs for mTLS targets
		foreach (var route in config.Routes)
		{
			route.ClientCertificate?.StartWatcher();
		}

		Current = config;
		return config;
	}



	public static void WatchConfig(string path = "config.json")
	{
		var watcher = new FileSystemWatcher(Path.GetDirectoryName(Path.GetFullPath(path)))
		{
			Filter = Path.GetFileName(path),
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
