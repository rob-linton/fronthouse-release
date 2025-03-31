using StackExchange.Redis;

public static class RateLimiter
{
	private static readonly string Prefix = EnvHelper.Get("REDIS_RATELIMIT_PREFIX", "ratelimit:");
	private static readonly bool IsEnabled = EnvHelper.Get("RATE_LIMIT_ENABLED", "true").ToLower() == "true";
	private static readonly int GlobalLimit = EnvHelper.GetInt("RATE_LIMIT_GLOBAL_PER_MINUTE", 100);

	public static async Task<bool> IsLimitedAsync(string ip, string path)
	{
		if (!IsEnabled) return false;

		var db = ProxyConfig.RedisConnection!.GetDatabase();
		var now = DateTimeOffset.UtcNow;
		var minuteWindow = now.ToString("yyyyMMddHHmm");

		// Global rate limit per IP
		var bucketKey = $"{Prefix}{ip}:{minuteWindow}";
		var count = await db.StringIncrementAsync(bucketKey);
		await db.KeyExpireAsync(bucketKey, TimeSpan.FromMinutes(2));

		if (count > GlobalLimit)
		{
			Console.WriteLine($"*** => [RateLimit] {ip} exceeded global limit ({count}/{GlobalLimit})");
			return true;
		}

		// Per-route rate limiting
		var routeLimit = ProxyConfig.Current?.Routes
			.FirstOrDefault(r => r.CompiledRegex.IsMatch(path))
			?.RateLimitPerMinute;

		if (routeLimit.HasValue)
		{
			var routeKey = $"{Prefix}{ip}:{path}:{minuteWindow}";
			var routeCount = await db.StringIncrementAsync(routeKey);
			await db.KeyExpireAsync(routeKey, TimeSpan.FromMinutes(2));

			if (routeCount > routeLimit.Value)
			{
				Console.WriteLine($"*** => [RateLimit] {ip} exceeded route limit {path} ({routeCount}/{routeLimit})");
				return true;
			}
		}

		return false;
	}
}
