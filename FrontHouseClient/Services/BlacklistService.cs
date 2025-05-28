using Newtonsoft.Json;
using StackExchange.Redis;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http;

namespace FrontHouseClient.Services;

public static class BlacklistService
{
	private static IHttpClientFactory? _httpClientFactory;
	private static readonly HashSet<string> _remoteBlacklist = new(StringComparer.OrdinalIgnoreCase);
	private static readonly HashSet<string> _blockedIps = new(StringComparer.OrdinalIgnoreCase);
	private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(60);

	private static string _key = string.Empty;
	private static string _token = string.Empty;
	private static double _blockThreshold = 0.5;
	private static double _hardBlockThreshold = 0.2;
	
	private static string ClientPrefix => $"{_key}";
	private static IConnectionMultiplexer _redis => ProxyConfig.RedisConnection!;

	public static async Task InitAsync(IServiceProvider? serviceProvider = null)
	{
		_key = EnvHelper.Require("KEY");
		_token = EnvHelper.Require("TOKEN");
		_blockThreshold = EnvHelper.GetDouble("BLOCK_THRESHOLD", 0.5);
		_hardBlockThreshold = EnvHelper.GetDouble("BLOCK_HARD_THRESHOLD", 0.2);

		// Try to get IHttpClientFactory from service provider
		if (serviceProvider != null)
		{
			_httpClientFactory = serviceProvider.GetService<IHttpClientFactory>();
		}

		try
		{
			await RefreshRemoteBlacklistAsync();
			await RefreshBlockedIpsAsync();
		}
		catch { }

		StartAutoRefresh();
		
	}

	private static HttpClient GetHttpClient()
	{
		if (_httpClientFactory != null)
		{
			return _httpClientFactory.CreateClient("blacklist");
		}
		
		// Fallback to a single static instance if factory not available
		// This is not ideal but maintains backward compatibility
		return HttpClientInstance.Client;
	}

	// Lazy initialization of static HttpClient as fallback
	private static class HttpClientInstance
	{
		private static readonly Lazy<HttpClient> _client = new Lazy<HttpClient>(() => new HttpClient());
		public static HttpClient Client => _client.Value;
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
					await RefreshBlockedIpsAsync();
					await MergeUserListsIntoRedisAsync();
					consecutiveFailures = 0; // Reset on success
				}
				catch (Exception ex)
				{
					consecutiveFailures++;
					var backoffSeconds = Math.Min(Math.Pow(2, consecutiveFailures), 300); // Max 5 minutes
					Console.WriteLine($"⚠️ [Remote Blacklist/User Lists] Refresh attempt {consecutiveFailures} failed:");
					Console.WriteLine($"  - Error: {ex.Message}");
					Console.WriteLine($"  - Next retry in {backoffSeconds} seconds");
				}

				await Task.Delay(TimeSpan.FromSeconds(600));
			}
		});
	}

	// New method to block an IP address
	public static async Task<bool> BlockIpAsync(string ip)
	{
		try
		{
			var apiUrl = EnvHelper.Get("API_BASE_URL", "https://api.example.invalid");
			apiUrl = $"{apiUrl}/block";

			var request = new HttpRequestMessage(HttpMethod.Post, apiUrl);
			request.Headers.Add("X-Key", _key);
			request.Headers.Add("Authorization", $"Bearer {_token}");

			var payload = new { ip = ip };
			request.Content = new StringContent(JsonConvert.SerializeObject(payload), System.Text.Encoding.UTF8, "application/json");

			using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
			var response = await GetHttpClient().SendAsync(request, cts.Token);

			if (response.IsSuccessStatusCode)
			{
				lock (_blockedIps)
				{
					_blockedIps.Add(ip);
				}
				Console.WriteLine($"✅ [BlockIP] Successfully blocked IP: {ip}");
				return true;
			}

			var errorContent = await response.Content.ReadAsStringAsync();
			Console.WriteLine($"❌ [BlockIP] Failed to block IP {ip}: {response.StatusCode} - {errorContent}");
			return false;
		}
		catch (Exception ex)
		{
			Console.WriteLine($"❌ [BlockIP] Error blocking IP {ip}: {ex.Message}");
			return false;
		}
	}

	// New method to unblock an IP address
	public static async Task<bool> UnblockIpAsync(string ip)
	{
		try
		{
			var apiUrl = EnvHelper.Get("API_BASE_URL", "https://api.example.invalid");
			apiUrl = $"{apiUrl}/block/{ip}";

			var request = new HttpRequestMessage(HttpMethod.Delete, apiUrl);
			request.Headers.Add("X-Key", _key);
			request.Headers.Add("Authorization", $"Bearer {_token}");

			using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
			var response = await GetHttpClient().SendAsync(request, cts.Token);

			if (response.IsSuccessStatusCode)
			{
				lock (_blockedIps)
				{
					_blockedIps.Remove(ip);
				}
				Console.WriteLine($"✅ [UnblockIP] Successfully unblocked IP: {ip}");
				return true;
			}

			var errorContent = await response.Content.ReadAsStringAsync();
			Console.WriteLine($"❌ [UnblockIP] Failed to unblock IP {ip}: {response.StatusCode} - {errorContent}");
			return false;
		}
		catch (Exception ex)
		{
			Console.WriteLine($"❌ [UnblockIP] Error unblocking IP {ip}: {ex.Message}");
			return false;
		}
	}

	// New method to refresh blocked IPs from the API
	private static async Task RefreshBlockedIpsAsync()
	{
		try
		{
			var apiUrl = EnvHelper.Get("API_BASE_URL", "https://api.example.invalid");
			apiUrl = $"{apiUrl}/status";

			var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
			request.Headers.Add("X-API-Key", _key);
			request.Headers.Add("X-API-Token", _token);

			using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
			var response = await GetHttpClient().SendAsync(request, cts.Token);

			if (response.IsSuccessStatusCode)
			{
				var json = await response.Content.ReadAsStringAsync();
				var status = JsonConvert.DeserializeObject<dynamic>(json);
				
				if (status?.blocked != null)
				{
					lock (_blockedIps)
					{
						_blockedIps.Clear();
						foreach (string ip in status.blocked)
						{
							_blockedIps.Add(ip);
						}
					}
					Console.WriteLine($"✔️ [Blocked IPs] Successfully loaded {_blockedIps.Count} blocked IPs");
				}
			}
		}
		catch (Exception ex)
		{
			Console.WriteLine($"⚠️ [Blocked IPs] Failed to refresh blocked IPs: {ex.Message}");
		}
	}

	// Check if an IP is blocked
	public static bool IsIpBlocked(string ip)
	{
		lock (_blockedIps)
		{
			return _blockedIps.Contains(ip);
		}
	}

	private static async Task RefreshRemoteBlacklistAsync()
	{
		try
		{
			var apiUrl = EnvHelper.Get("API_BASE_URL", "https://api.example.invalid");
			apiUrl = $"{apiUrl}/lookup/urls";

			Console.WriteLine($"🔄 Attempting to refresh blacklist from {apiUrl}");

			var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
			request.Headers.Add("X-API-Key", _key);
			request.Headers.Add("X-API-Token", _token);

			using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)); // 10 second timeout
			try
			{
				var response = await GetHttpClient().SendAsync(request, cts.Token);
				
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

				Console.WriteLine($"✔️ [Remote Blacklist] Successfully loaded {_remoteBlacklist.Count} URLs at {DateTime.Now}");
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

	private static async Task<List<string>> FetchUserGeneratedBlacklistAsync()
	{
		var apiUrl = EnvHelper.Get("API_BASE_URL", "https://api.example.invalid");
		apiUrl = $"{apiUrl}/blacklist/{_key}";

		var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
		request.Headers.Add("X-API-Key", _key);
		request.Headers.Add("X-API-Token", _token);

		using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		var response = await GetHttpClient().SendAsync(request, cts.Token);
		response.EnsureSuccessStatusCode();

		var text = await response.Content.ReadAsStringAsync();
		var urls = text
			.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
			.Select(line => line.Trim())
			.Where(line => !string.IsNullOrEmpty(line) && !line.StartsWith("#") && line.StartsWith("/"))
			.ToList();
		return urls;
	}

	private static async Task<List<string>> FetchUserGeneratedWhitelistAsync()
	{
		var apiUrl = EnvHelper.Get("API_BASE_URL", "https://api.example.invalid");
		apiUrl = $"{apiUrl}/whitelist/{_key}";

		var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
		request.Headers.Add("X-API-Key", _key);
		request.Headers.Add("X-API-Token", _token);

		using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		var response = await GetHttpClient().SendAsync(request, cts.Token);
		response.EnsureSuccessStatusCode();

		var text = await response.Content.ReadAsStringAsync();
		var urls = text
			.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
			.Select(line => line.Trim())
			.Where(line => !string.IsNullOrEmpty(line) && !line.StartsWith("#") && line.StartsWith("/"))
			.ToList();
		return urls;
	}

	private static async Task MergeUserListsIntoRedisAsync()
	{
		var db = _redis.GetDatabase();
		try
		{
			var userBlacklist = await FetchUserGeneratedBlacklistAsync();
			var userWhitelist = await FetchUserGeneratedWhitelistAsync();

			string blacklistKey = $"{ClientPrefix}:urls:blacklist";
			string whitelistKey = $"{ClientPrefix}:urls:whitelist";

			if (userBlacklist.Count > 0)
			{
				await db.SetAddAsync(blacklistKey, userBlacklist.Select(x => (RedisValue)x).ToArray());
			}
			if (userWhitelist.Count > 0)
			{
				await db.SetAddAsync(whitelistKey, userWhitelist.Select(x => (RedisValue)x).ToArray());
			}
			Console.WriteLine($"✔️ [User Lists] Merged {userBlacklist.Count} blacklist and {userWhitelist.Count} whitelist URLs into Redis.");
		}
		catch (Exception ex)
		{
			Console.WriteLine($"❌ [User Lists] Failed to merge user lists into Redis: {ex.Message}");
		}
	}

	public static bool IsTrainingMode() => ProxyConfig.Current!.Mode == "training";

	public static async Task UpdateLocalListsAsync(string path, bool isSuccess)
	{
		var db = _redis.GetDatabase();
		string listKey = isSuccess ? $"{ClientPrefix}:urls:whitelist" : $"{ClientPrefix}:urls:blacklist";
		await db.SetAddAsync(listKey, path);
	}

	public static async Task<BlockDecision> ShouldBlockAsync(string ip, string path)
	{
		Console.WriteLine($"*** => ℹ️ [Information] {path} from {ip}");

		// First check if IP is explicitly blocked
		if (IsIpBlocked(ip))
		{
			Console.WriteLine($"*** => ❌ [Decision] {ip} is in IP blacklist — blocking");
			return BlockDecision.BlockDueToBlacklist;
		}

		var db = _redis.GetDatabase();

		string totalKey = $"{ClientPrefix}:req:total:{ip}";
		string blockedKey = $"{ClientPrefix}:req:blocked:{ip}";

		var totalStr = await db.StringGetAsync(totalKey);
		var blockedStr = await db.StringGetAsync(blockedKey);

		var total = (long)totalStr;
		var blocked = (long)(blockedStr.HasValue ? blockedStr : 0);
		var credibility = 1.0 - (double)blocked / total;

		if (IsTrainingMode())
		{
			Console.WriteLine($"*** => ✅ [Decision] {ip} in training mode — allowing");
			return BlockDecision.Allow;
		}

		if (!totalStr.HasValue || (long)totalStr < 10)
		{
			Console.WriteLine($"*** => ✅ [Decision] {ip} has fewer than {totalStr}/10 requests — allowing.");
			return BlockDecision.Allow;
		}

		// First check if credibility is good (>= 50%)
		if (credibility >= _blockThreshold)  // _blockThreshold is 0.5 (50%)
		{
			Console.WriteLine($"*** => ✅ [Decision] {ip} has good credibility ({credibility:P0}) — allowing regardless of blacklists.");
			return BlockDecision.Allow;
		}

		// Hard block threshold check for very low credibility
		if (credibility < _hardBlockThreshold)
		{
			bool isBlacklisted = await db.SetContainsAsync($"{ClientPrefix}:urls:blacklist", path);
			if (!isBlacklisted)
			{
				lock (_remoteBlacklist)
				{
					isBlacklisted = _remoteBlacklist.Contains(path);
				}
			}

			if (isBlacklisted)
			{
				Console.WriteLine($"*** => ❌ [Decision] {ip} path in blacklisted URL — blocking, credibility ({credibility:P0})");
				await UpdateLocalListsAsync(path, false);
				
				// Automatically block this IP for future requests
				await BlockIpAsync(ip);
				
				return BlockDecision.BlockDueToBlacklist;
			}

			Console.WriteLine($"*** => ❌ [Decision] {ip} below hard threshold — clean URL — blocking (no penalty), credibility ({credibility:P0})");
			
			// Automatically block IPs with very low credibility
			await BlockIpAsync(ip);
			
			return BlockDecision.BlockDueToCredibility;
		}

		// For connections with moderate credibility (between hard block and good), check whitelists/blacklists
		if (await db.SetContainsAsync($"{ClientPrefix}:urls:whitelist", path))
		{
			Console.WriteLine($"*** => ✅ [Decision] {ip} credibility low, but URL whitelisted — allowing, credibility ({credibility:P0})");
			return BlockDecision.Allow;
		}

		if (await db.SetContainsAsync($"{ClientPrefix}:urls:blacklist", path))
		{
			Console.WriteLine($"*** => ❌ [Decision] {ip} URL found in local blacklist — blocking, credibility ({credibility:P0})");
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
			Console.WriteLine($"*** => ❌ [Decision] {ip} URL in remote blacklist — blocking, credibility ({credibility:P0})");
			await UpdateLocalListsAsync(path, false);
			return BlockDecision.BlockDueToBlacklist;
		}

		Console.WriteLine($"*** => ✅ [Decision] {ip} borderline credibility — allowing, credibility ({credibility:P0})");
		return BlockDecision.Allow;
	}
}
