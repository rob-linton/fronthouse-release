using Newtonsoft.Json;
using StackExchange.Redis;

public static class BlacklistService
{
	private static readonly HttpClient _httpClient = new();
	private static readonly HashSet<string> _remoteBlacklist = new(StringComparer.OrdinalIgnoreCase);
	private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(60);

	private static string _key = string.Empty;
	private static string _token = string.Empty;
	private static double _blockThreshold = 0.5;
	private static double _hardBlockThreshold = 0.2;
	private static string _mode = "training";
	private static readonly string ClientPrefix = EnvHelper.Get("REDIS_CLIENT_PREFIX", "CLIENT:");
	private static IConnectionMultiplexer _redis => ProxyConfig.RedisConnection!;

	public static async Task InitAsync()
	{
		_key = EnvHelper.Require("KEY");
		_token = EnvHelper.Require("TOKEN");
		_blockThreshold = EnvHelper.GetDouble("BLOCK_THRESHOLD", 0.5);
		_hardBlockThreshold = EnvHelper.GetDouble("BLOCK_HARD_THRESHOLD", 0.2);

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
			await db.StringSetAsync(key, _mode); // never expires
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

	public static async Task<BlockDecision> ShouldBlockAsync(string ip, string path)
	{
		var db = _redis.GetDatabase();

		if (IsTrainingMode())
		{
			Console.WriteLine($"*** => [Decision] {ip} in training mode — allowing.");
			return BlockDecision.Allow;
		}

		string totalKey = $"{ClientPrefix}req:total:{ip}";
		string blockedKey = $"{ClientPrefix}req:blocked:{ip}";

		var totalStr = await db.StringGetAsync(totalKey);
		var blockedStr = await db.StringGetAsync(blockedKey);

		if (!totalStr.HasValue || (long)totalStr < 10)
		{
			Console.WriteLine($"*** => [Decision] {ip} has fewer than 10 requests — allowing.");
			return BlockDecision.Allow;
		}

		var total = (long)totalStr;
		var blocked = (long)(blockedStr.HasValue ? blockedStr : 0);
		var credibility = 1.0 - (double)blocked / total;

		// Hard block threshold: allow only if URL was clean
		if (credibility < _hardBlockThreshold)
		{
			bool isBlacklisted = await db.SetContainsAsync($"{ClientPrefix}urls:blacklist", path);

			if (!isBlacklisted)
			{
				lock (_remoteBlacklist)
				{
					isBlacklisted = _remoteBlacklist.Contains(path);
				}
			}

			if (isBlacklisted)
			{
				Console.WriteLine($"*** => [Decision] {ip} below hard threshold — blacklisted URL — blocking.");
				await UpdateLocalListsAsync(path, false);
				return BlockDecision.BlockDueToBlacklist;
			}

			Console.WriteLine($"*** => [Decision] {ip} below hard threshold — clean URL — blocking (no penalty).");
			return BlockDecision.BlockDueToCredibility;
		}

		if (credibility >= _blockThreshold)
		{
			Console.WriteLine($"*** => [Decision] {ip} has good credibility ({credibility:P0}) — allowing.");
			return BlockDecision.Allow;
		}

		if (await db.SetContainsAsync($"{ClientPrefix}urls:whitelist", path))
		{
			Console.WriteLine($"*** => [Decision] {ip} credibility low, but URL whitelisted — allowing.");
			return BlockDecision.Allow;
		}

		if (await db.SetContainsAsync($"{ClientPrefix}urls:blacklist", path))
		{
			Console.WriteLine($"*** => [Decision] {ip} URL found in local blacklist — blocking.");
			await UpdateLocalListsAsync(path, false);
			return BlockDecision.BlockDueToBlacklist;
		}

		bool inRemoteBlacklist;
		lock (_remoteBlacklist)
		{
			inRemoteBlacklist = _remoteBlacklist.Contains(path);
		}

		if (inRemoteBlacklist)
		{
			Console.WriteLine($"*** => [Decision] {ip} URL in remote blacklist — blocking.");
			await UpdateLocalListsAsync(path, false);
			return BlockDecision.BlockDueToBlacklist;
		}

		Console.WriteLine($"*** => [Decision] {ip} borderline credibility — allowing.");
		return BlockDecision.Allow;
	}
}
