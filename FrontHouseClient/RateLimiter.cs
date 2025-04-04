using StackExchange.Redis;

public static class RateLimiter
{
	private static readonly string RatelimitPrefix = EnvHelper.Get("REDIS_RATELIMIT_PREFIX", "ratelimit:");
	private static readonly string Prefix = EnvHelper.Get("REDIS_CLIENT_PREFIX", "CLIENT:");
	private static readonly bool IsEnabled = EnvHelper.Get("RATE_LIMIT_ENABLED", "true").ToLower() == "true";
	private static readonly int GlobalLimit = EnvHelper.GetInt("RATE_LIMIT_GLOBAL_PER_MINUTE", 100);
	private static readonly int PerIpLimit = EnvHelper.GetInt("RATE_LIMIT_PER_IP_PER_MINUTE", 200);

	public static async Task<bool> IsLimitedAsync(string ip, string path)
	{
		var db = ProxyConfig.RedisConnection!.GetDatabase();
		var now = DateTimeOffset.UtcNow;
		var minuteWindow = now.ToString("yyyyMMddHHmm");
		var isTrainingMode = BlacklistService.IsTrainingMode();

		// Track training mode violations in a separate set
		var trainingViolationsKey = $"{Prefix}training:ratelimit:violations";
		
		// 🌐 Global rate limit per IP
		var globalKey = $"{Prefix}{RatelimitPrefix}{ip}:{minuteWindow}";
		var globalCount = await db.StringIncrementAsync(globalKey);
		await db.KeyExpireAsync(globalKey, TimeSpan.FromMinutes(2));

		if (globalCount > GlobalLimit)
		{
			if (isTrainingMode)
			{
				var violation = $"{now:yyyy-MM-dd HH:mm}|global|{ip}|{globalCount}/{GlobalLimit}";
				await db.SetAddAsync(trainingViolationsKey, violation);
				Console.WriteLine($"🔍 [Training] {ip} would have exceeded global limit ({globalCount}/{GlobalLimit})");
			}
			else
			{
				Console.WriteLine($"*** => [RateLimit] {ip} exceeded global limit ({globalCount}/{GlobalLimit})");
				return true;
			}
		}

		// 👤 Per-IP independent limit
		var ipKey = $"{Prefix}{RatelimitPrefix}ip:{ip}:{minuteWindow}";
		var ipCount = await db.StringIncrementAsync(ipKey);
		await db.KeyExpireAsync(ipKey, TimeSpan.FromMinutes(2));

		if (ipCount > PerIpLimit)
		{
			if (isTrainingMode)
			{
				var violation = $"{now:yyyy-MM-dd HH:mm}|ip|{ip}|{ipCount}/{PerIpLimit}";
				await db.SetAddAsync(trainingViolationsKey, violation);
				Console.WriteLine($"🔍 [Training] {ip} would have exceeded per-IP limit ({ipCount}/{PerIpLimit})");
			}
			else
			{
				Console.WriteLine($"*** => [RateLimit] {ip} exceeded per-IP limit ({ipCount}/{PerIpLimit})");
				return true;
			}
		}

		// 🔁 Global per-route rate limiting (across all IPs)
		var routeLimit = ProxyConfig.Current?.Routes
			.FirstOrDefault(r => r.CompiledRegex.IsMatch(path))
			?.RateLimitPerMinute;

		string? routeKey = null;
		long routeCount = 0;

		if (routeLimit.HasValue)
		{
			routeKey = $"{Prefix}{RatelimitPrefix}route:{path}:{minuteWindow}";
			routeCount = await db.StringIncrementAsync(routeKey);
			await db.KeyExpireAsync(routeKey, TimeSpan.FromMinutes(2));

			if (routeCount > routeLimit.Value)
			{
				if (isTrainingMode)
				{
					var violation = $"{now:yyyy-MM-dd HH:mm}|route|{path}|{routeCount}/{routeLimit}";
					await db.SetAddAsync(trainingViolationsKey, violation);
					Console.WriteLine($"🔍 [Training] Route {path} would have exceeded limit ({routeCount}/{routeLimit})");
				}
				else
				{
					Console.WriteLine($"*** => [RateLimit] Global route limit exceeded for {path} ({routeCount}/{routeLimit})");
					return true;
				}
			}
		}

		// Track hourly statistics for analysis
		var hourWindow = now.ToString("yyyyMMddHH");
		var statsKey = $"{Prefix}training:ratelimit:stats:{hourWindow}";
		var stats = new Dictionary<string, string>
		{
			["ip"] = ip,
			["path"] = path,
			["global_count"] = globalCount.ToString(),
			["ip_count"] = ipCount.ToString(),
			["route_count"] = routeCount.ToString(),
			["timestamp"] = now.ToString("yyyy-MM-dd HH:mm:ss")
		};
		
		await db.HashSetAsync(statsKey, stats.Select(kvp => new HashEntry(kvp.Key, kvp.Value)).ToArray());
		await db.KeyExpireAsync(statsKey, TimeSpan.FromDays(7));  // Keep stats for 7 days

		return !isTrainingMode && IsEnabled;  // Block only if not in training mode and rate limiting is enabled
	}
}
