using Newtonsoft.Json;
using StackExchange.Redis;

public static class BlacklistService
{
	private static readonly HttpClient _httpClient = new();
	private static readonly HashSet<string> _remoteBlacklist = new(StringComparer.OrdinalIgnoreCase);
	private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(60);
	private static string? _key;
	private static string? _token;
	private static double _blockThreshold = 0.5;
	private static string _mode = "training"; // Default
	private static readonly string ClientPrefix = EnvHelper.Get("REDIS_CLIENT_PREFIX", "CLIENT:");
	private static ConnectionMultiplexer _redis => ProxyConfig.RedisConnection;

	public static async Task InitAsync()
	{
		_key = EnvHelper.Require("KEY");
		_token = EnvHelper.Require("TOKEN");
		_blockThreshold = EnvHelper.GetDouble("BLOCK_THRESHOLD", 0.5);

		await RefreshRemoteBlacklistAsync();
		await RefreshModeAsync();

		StartAutoRefresh();
		StartModeCheck();
	}

	private static void StartAutoRefresh()
	{
		Task.Run(async () =>
		{
			while (true)
			{
				try { await RefreshRemoteBlacklistAsync(); }
				catch (Exception ex) { Console.WriteLine($"[Remote Blacklist] Refresh failed: {ex.Message}"); }

				await Task.Delay(RefreshInterval);
			}
		});
	}

	private static void StartModeCheck()
	{
		Task.Run(async () =>
		{
			while (true)
			{
				try { await RefreshModeAsync(); }
				catch (Exception ex) { Console.WriteLine($"[Mode Check] Refresh failed: {ex.Message}"); }

				await Task.Delay(RefreshInterval);
			}
		});
	}

	private static async Task RefreshRemoteBlacklistAsync()
	{
#if DEBUG
		var request = new HttpRequestMessage(HttpMethod.Get, "https://localhost:54353/lookup/urls");
#else
		var request = new HttpRequestMessage(HttpMethod.Get, "https://fronthouse.example.invalid/api/lookup/urls");
#endif
		request.Headers.Add("X-API-Key", _key);
		request.Headers.Add("X-API-Token", _token);

		var response = await _httpClient.SendAsync(request);
		response.EnsureSuccessStatusCode();

		var json = await response.Content.ReadAsStringAsync();
		var urls = JsonConvert.DeserializeObject<List<string>>(json);

		lock (_remoteBlacklist)
		{
			_remoteBlacklist.Clear();
			if (urls != null)
			{
				foreach (var url in urls)
					_remoteBlacklist.Add(url.Trim());
			}
		}

		Console.WriteLine($"[Remote Blacklist] Loaded {_remoteBlacklist.Count} URLs at {DateTime.Now}");
	}

	private static async Task RefreshModeAsync()
	{
		var db = _redis.GetDatabase();
		var key = $"{ClientPrefix}config:mode";
		var modeVal = await db.StringGetAsync(key);

		if (string.IsNullOrWhiteSpace(modeVal))
		{
			_mode = "training";
			await db.StringSetAsync(key, _mode);
			Console.WriteLine($"[Config] Mode key not found. Defaulting to 'training' and setting in Redis.");
		}
		else
		{
			_mode = modeVal!;
			Console.WriteLine($"[Config] Mode loaded from Redis as '{_mode}' at {DateTime.Now}");
		}
	}

	public static bool IsTrainingMode() => _mode == "training";

	public static async Task UpdateLocalListsAsync(string path, bool isSuccess)
	{
		var db = _redis.GetDatabase();
		string listKey = isSuccess ? $"{ClientPrefix}urls:whitelist" : $"{ClientPrefix}urls:blacklist";
		await db.SetAddAsync(listKey, path);
	}

	public static async Task<bool> ShouldBlockAsync(string ip, string path)
	{
		var db = _redis.GetDatabase();

		if (IsTrainingMode())
		{
			Console.WriteLine($"*** => [Decision] {ip} in training mode — allowing.");
			return false;
		}

		double blockThreshold = EnvHelper.GetDouble("BLOCK_THRESHOLD", 0.5);
		double hardBlockThreshold = EnvHelper.GetDouble("BLOCK_HARD_THRESHOLD", 0.2);

		string totalKey = $"{ClientPrefix}req:total:{ip}";
		string blockedKey = $"{ClientPrefix}req:blocked:{ip}";

		var totalStr = await db.StringGetAsync(totalKey);
		var blockedStr = await db.StringGetAsync(blockedKey);

		if (!totalStr.HasValue || (long)totalStr < 10)
		{
			Console.WriteLine($"*** => [Decision] {ip} has fewer than 10 requests — allowing.");
			return false;
		}

		var total = (long)totalStr;
		var blocked = (long)(blockedStr.HasValue ? blockedStr : 0);
		var credibility = 1.0 - (double)blocked / total;

		if (credibility >= blockThreshold)
		{
			Console.WriteLine($"*** => [Decision] {ip} has good credibility ({credibility:P0}) — allowing.");
			return false;
		}

		if (await db.SetContainsAsync($"{ClientPrefix}urls:whitelist", path))
		{
			Console.WriteLine($"*** => [Decision] {ip} credibility too low, URL found in local whitelist — allowing.");
			return false;
		}

		if (await db.SetContainsAsync($"{ClientPrefix}urls:blacklist", path))
		{
			Console.WriteLine($"*** => [Decision] {ip} URL found in local blacklist — blocking.");
			return true;
		}

		lock (_remoteBlacklist)
		{
			if (_remoteBlacklist.Contains(path))
			{
				Console.WriteLine($"*** => [Decision] {ip} URL in remote blacklist — blocking.");
				return true;
			}
		}

		if (credibility < hardBlockThreshold)
		{
			Console.WriteLine($"*** => [Decision] {ip} credibility too low ({credibility:P0}), not in any list — blocking.");
			return true;
		}

		Console.WriteLine($"*** => [Decision] {ip} credibility borderline ({credibility:P0}) — allowing.");
		return false;
	}

	public static async Task<bool> IsLearningPaused()
	{
		var db = _redis.GetDatabase();
		return await db.KeyExistsAsync($"{ClientPrefix}learning:paused");
	}

	public static async Task<bool> ShouldRateLimitLearning(string ip, string path)
	{
		var db = _redis.GetDatabase();
		var key = $"{ClientPrefix}learning:lock:{ip}:{path}";
		int ttl = EnvHelper.GetInt("LEARNING_RATE_LIMIT_SECONDS", 30);
		bool canWrite = await db.StringSetAsync(key, "1", TimeSpan.FromSeconds(ttl), When.NotExists);
		return !canWrite;
	}

	public static async Task Track5xxAndMaybePause(int statusCode)
	{
		if (statusCode < 500 || statusCode >= 600)
			return;

		var db = _redis.GetDatabase();
		string key = $"{ClientPrefix}learning:global5xx";
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

		await db.ListLeftPushAsync(key, now);
		await db.ListTrimAsync(key, 0, 99);

		int window = EnvHelper.GetInt("LEARNING_GLOBAL_5XX_WINDOW_SECONDS", 60);
		int threshold = EnvHelper.GetInt("LEARNING_GLOBAL_5XX_THRESHOLD", 20);
		int pauseFor = EnvHelper.GetInt("LEARNING_PAUSE_DURATION_SECONDS", 300);

		var items = await db.ListRangeAsync(key);
		var recent = items.Select(x => (long)x).Count(ts => now - ts <= window);

		if (recent >= threshold)
		{
			Console.WriteLine($"*** => [Learning Paused] High 5xx rate ({recent} in {window}s) — pausing for {pauseFor}s.");
			await db.StringSetAsync($"{ClientPrefix}learning:paused", "1", TimeSpan.FromSeconds(pauseFor));
		}
	}
}
