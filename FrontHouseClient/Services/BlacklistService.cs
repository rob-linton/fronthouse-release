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
	private static string _mode = "training"; // Default mode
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
		var response = await _httpClient.GetAsync("https://fronthouse.example.invalid/api/config");
		response.EnsureSuccessStatusCode();

		var json = await response.Content.ReadAsStringAsync();
		var config = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);

		_mode = config!.GetValueOrDefault("mode", "training");

		var db = _redis.GetDatabase();
		await db.StringSetAsync($"{ClientPrefix}config:mode", _mode, RefreshInterval);

		Console.WriteLine($"[Config] Mode updated to '{_mode}' at {DateTime.Now}");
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
			return false;

		if (await db.SetContainsAsync($"{ClientPrefix}urls:whitelist", path))
			return false;

		if (await db.SetContainsAsync($"{ClientPrefix}urls:blacklist", path))
			return true;

		lock (_remoteBlacklist)
		{
			if (_remoteBlacklist.Contains(path))
				return true;
		}

		return false;
	}
}
