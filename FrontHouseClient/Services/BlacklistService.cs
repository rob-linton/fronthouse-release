using Newtonsoft.Json;
using StackExchange.Redis;

namespace FrontHouseClient.Services;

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
	private static string ClientPrefix => $"{_key}:";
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
		var consecutiveFailures = 0;
		Task.Run(async () =>
		{
			while (true)
			{
				try 
				{ 
					await RefreshRemoteBlacklistAsync();
					consecutiveFailures = 0; // Reset on success
				}
				catch (Exception ex)
				{
					consecutiveFailures++;
					var backoffSeconds = Math.Min(Math.Pow(2, consecutiveFailures), 300); // Max 5 minutes
					Console.WriteLine($"⚠️ [Remote Blacklist] Refresh attempt {consecutiveFailures} failed:");
					Console.WriteLine($"  - Error: {ex.Message}");
					Console.WriteLine($"  - Next retry in {backoffSeconds} seconds");
					Console.WriteLine($"  - Using cached data ({_remoteBlacklist.Count} URLs)");
				}

				await Task.Delay(TimeSpan.FromSeconds(600));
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
		try
		{
//#if DEBUG
			//var apiUrl = "https://localhost:54353/lookup/urls";
//#else
			var apiUrl = "https://api.example.invalid/lookup/urls";
//#endif
			Console.WriteLine($"🔄 Attempting to refresh blacklist from {apiUrl}");

			var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
			request.Headers.Add("X-API-Key", _key);
			request.Headers.Add("X-API-Token", _token);

			using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)); // 10 second timeout
			try
			{
				var response = await _httpClient.SendAsync(request, cts.Token);
				
				if (!response.IsSuccessStatusCode)
				{
					var errorContent = await response.Content.ReadAsStringAsync();
					throw new HttpRequestException(
						$"API returned {(int)response.StatusCode} {response.StatusCode}\n" +
						$"Response: {errorContent}\n" +
						$"Headers: {string.Join(", ", response.Headers.Select(h => $"{h.Key}={string.Join(",", h.Value)}"))}");
				}

				var json = await response.Content.ReadAsStringAsync();
				var urls = JsonConvert.DeserializeObject<List<string>>(json);

				if (urls == null)
				{
					throw new JsonException("Failed to deserialize URL list - received null");
				}

				lock (_remoteBlacklist)
				{
					_remoteBlacklist.Clear();
					foreach (var url in urls)
					{
						_remoteBlacklist.Add(url.Trim());
					}
				}

				Console.WriteLine($"✅ [Remote Blacklist] Successfully loaded {_remoteBlacklist.Count} URLs at {DateTime.Now}");
			}
			catch (OperationCanceledException)
			{
				Console.WriteLine($"❌ [Remote Blacklist] Request timed out after 10 seconds");
				Console.WriteLine($"🔍 Debug Info:");
				Console.WriteLine($"  - API URL: {apiUrl}");
				Console.WriteLine($"  - Current blacklist size: {_remoteBlacklist.Count} URLs");
				Console.WriteLine($"  - Headers: X-API-Key={(_key?.Length > 0 ? "present" : "missing")}, X-API-Token={(_token?.Length > 0 ? "present" : "missing")}");
				throw;
			}
			catch (HttpRequestException ex)
			{
				Console.WriteLine($"❌ [Remote Blacklist] HTTP request failed: {ex.Message}");
				Console.WriteLine($"🔍 Debug Info:");
				Console.WriteLine($"  - API URL: {apiUrl}");
				Console.WriteLine($"  - Inner Exception: {ex.InnerException?.Message}");
				Console.WriteLine($"  - Current blacklist size: {_remoteBlacklist.Count} URLs");
				Console.WriteLine($"  - Headers: X-API-Key={(_key?.Length > 0 ? "present" : "missing")}, X-API-Token={(_token?.Length > 0 ? "present" : "missing")}");
				
				if (ex.InnerException is System.Net.Sockets.SocketException sockEx)
				{
					Console.WriteLine($"  - Socket Error Code: {sockEx.SocketErrorCode}");
					Console.WriteLine($"  - Network Connection Status: {(System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable() ? "Available" : "Not Available")}");
				}
				throw;
			}
		}
		catch (Exception ex)
		{
			Console.WriteLine($"❌ [Remote Blacklist] Unexpected error: {ex.GetType().Name} - {ex.Message}");
			Console.WriteLine($"Stack Trace:");
			Console.WriteLine(ex.StackTrace);
			throw;
		}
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

		// First check if credibility is good (>= 50%)
		if (credibility >= _blockThreshold)  // _blockThreshold is 0.5 (50%)
		{
			Console.WriteLine($"*** => [Decision] {ip} has good credibility ({credibility:P0}) — allowing regardless of blacklists.");
			return BlockDecision.Allow;
		}

		// Hard block threshold check for very low credibility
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

		// For connections with moderate credibility (between hard block and good), check whitelists/blacklists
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
