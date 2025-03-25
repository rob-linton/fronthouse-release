using Newtonsoft.Json;

public static class BlacklistService
{
	private static readonly HttpClient _httpClient = new();
	private static readonly HashSet<string> _blacklist = new(StringComparer.OrdinalIgnoreCase);
	private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(60);
	private static string _key;
	private static string _token;
	private static double _blockThreshold = 0.5;

	public static async Task InitAsync()
	{
		_key = EnvHelper.Require("KEY");
		_token = EnvHelper.Require("TOKEN");
		_blockThreshold = EnvHelper.GetDouble("BLOCK_THRESHOLD", 0.5);


		await RefreshAsync();
		StartAutoRefresh();
	}


	private static void StartAutoRefresh()
	{
		Task.Run(async () =>
		{
			while (true)
			{
				try
				{
					await RefreshAsync();
				}
				catch (Exception ex)
				{
					Console.WriteLine($"[Blacklist] Refresh failed: {ex.Message}");
				}

				await Task.Delay(RefreshInterval);
			}
		});
	}

	private static async Task RefreshAsync()
	{
#if DEBUG
		var request = new HttpRequestMessage(HttpMethod.Get, "https://localhost:54353/lookup/urls");
#else

		var request = new HttpRequestMessage(HttpMethod.Get, "https://fronthouse.au/api/lookup/urls");
#endif
		//request.Headers.Add("Authorization", $"Bearer {_token}");
		request.Headers.Add("X-API-Key", _key);
		request.Headers.Add("X-API-Token", _token);

		var response = await _httpClient.SendAsync(request);
		response.EnsureSuccessStatusCode();

		var json = await response.Content.ReadAsStringAsync();
		var urls = JsonConvert.DeserializeObject<List<string>>(json);

		lock (_blacklist)
		{
			_blacklist.Clear();
			foreach (var url in urls)
			{
				_blacklist.Add(url.Trim());
			}
		}

		Console.WriteLine($"[Blacklist] Loaded {_blacklist.Count} URLs at {DateTime.Now}");
	}

	public static async Task<bool> ShouldBlockAsync(string ip, string path)
	{
		var redis = ProxyConfig.RedisConnection.GetDatabase();
		string totalKey = $"req:total:{ip}";
		string blockedKey = $"req:blocked:{ip}";
		string allowAllKey = $"req:allow:{ip}";

		// Always allow first 10
		var total = await redis.StringIncrementAsync(totalKey);
		if (total == 1)
		{
			await redis.KeyExpireAsync(totalKey, TimeSpan.FromHours(1));
			await redis.KeyExpireAsync(blockedKey, TimeSpan.FromHours(1));
		}

		var wouldBlock = _blacklist.Contains(path);
		if (wouldBlock)
			await redis.StringIncrementAsync(blockedKey);

		if (total <= 10)
			return false;

		if (await redis.KeyExistsAsync(allowAllKey))
			return false;

		var blocked = (long)(await redis.StringGetAsync(blockedKey));
		var ratio = 1.0 - (double)blocked / total;
		if (ratio >= _blockThreshold)
		{
			await redis.StringSetAsync(allowAllKey, "1", TimeSpan.FromHours(1));
			Console.WriteLine($"[Blacklist] Disabling blocking for {ip} (good ratio: {ratio:P0})");
			return false;
		}

		return wouldBlock;
	}
}
