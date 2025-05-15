using StackExchange.Redis;
using FrontHouseClient.Services;

public class RateLimitExceededInfo
{
	public string Type { get; set; } = "";
	public string Limit { get; set; } = "";
	public string Current { get; set; } = "";
	public string ResetAt { get; set; } = "";
	public string Message { get; set; } = "";
}

public static class RateLimiter
{
	private static readonly string RatelimitPrefix = EnvHelper.Get("REDIS_RATELIMIT_PREFIX", "ratelimit:");
	private static readonly string Prefix = EnvHelper.Get("REDIS_CLIENT_PREFIX", "CLIENT:");
	private static readonly bool IsEnabled = EnvHelper.Get("RATE_LIMIT_ENABLED", "true").ToLower() == "true";
	private static readonly int GlobalLimit = EnvHelper.GetInt("RATE_LIMIT_GLOBAL_PER_MINUTE", 100);
	private static readonly int PerIpLimit = EnvHelper.GetInt("RATE_LIMIT_PER_IP_PER_MINUTE", 200);

	private static string GetKeyPrefix()
	{
		return ProxyConfig.Current?.GetRedisPrefix() ?? string.Empty;
	}

	public static async Task<(bool isLimited, RateLimitExceededInfo? info)> IsLimitedAsync(string ip, string path)
	{
		if (!IsEnabled) return (false, null);
		var isTrainingMode = BlacklistService.IsTrainingMode();

		try
		{
			var db = ProxyConfig.RedisConnection?.GetDatabase();
			if (db == null)
				throw new Exception("Redis is not initialized.");

			var now = DateTimeOffset.UtcNow;
			var minuteWindow = now.ToString("yyyyMMddHHmm");
			var nextMinute = now.AddMinutes(1).ToString("HH:mm:ss");

			// Track training mode violations in a separate set
			var trainingViolationsKey = $"{Prefix}training:ratelimit:violations";
			
			// 🌐 Global rate limit per IP
			var globalKey = $"{GetKeyPrefix()}ratelimit:{ip}:{minuteWindow}";
			var globalCount = await db.StringIncrementAsync(globalKey);
			await db.KeyExpireAsync(globalKey, TimeSpan.FromMinutes(2));

			if (globalCount > GlobalLimit)
			{
				var info = new RateLimitExceededInfo
				{
					Type = "Global IP",
					Limit = GlobalLimit.ToString(),
					Current = globalCount.ToString(),
					ResetAt = nextMinute,
					Message = $"Global rate limit exceeded: {globalCount}/{GlobalLimit} requests. Resets at {nextMinute}"
				};

				if (isTrainingMode)
				{
					var violation = $"{now:yyyy-MM-dd HH:mm}|global|{ip}|{globalCount}/{GlobalLimit}";
					await db.SetAddAsync(trainingViolationsKey, violation);
					Console.WriteLine($"🔍 [Training] {ip} would have exceeded global limit ({globalCount}/{GlobalLimit})");
					return (false, info);
				}

				Console.WriteLine($"*** => [RateLimit] {ip} exceeded global limit ({globalCount}/{GlobalLimit})");
				return (true, info);
			}

			//  Per-IP independent limit
			var ipKey = $"{GetKeyPrefix()}ratelimit:ip:{ip}:{minuteWindow}";
			var ipCount = await db.StringIncrementAsync(ipKey);
			await db.KeyExpireAsync(ipKey, TimeSpan.FromMinutes(2));

			if (ipCount > PerIpLimit)
			{
				var info = new RateLimitExceededInfo
				{
					Type = "IP Specific",
					Limit = PerIpLimit.ToString(),
					Current = ipCount.ToString(),
					ResetAt = nextMinute,
					Message = $"IP-specific rate limit exceeded: {ipCount}/{PerIpLimit} requests. Resets at {nextMinute}"
				};

				if (isTrainingMode)
				{
					var violation = $"{now:yyyy-MM-dd HH:mm}|ip|{ip}|{ipCount}/{PerIpLimit}";
					await db.SetAddAsync(trainingViolationsKey, violation);
					Console.WriteLine($"🔍 [Training] {ip} would have exceeded per-IP limit ({ipCount}/{PerIpLimit})");
					return (false, info);
				}

				Console.WriteLine($"*** => [RateLimit] {ip} exceeded per-IP limit ({ipCount}/{PerIpLimit})");
				return (true, info);
			}

			// 🔁 Global per-route rate limiting (across all IPs)
			var routeLimit = ProxyConfig.Current?.Routes
				.FirstOrDefault(r => r.CompiledRegex.IsMatch(path))
				?.RateLimitPerMinute;

			if (routeLimit.HasValue)
			{
				var routeKey = $"{GetKeyPrefix()}ratelimit:{path}:{minuteWindow}";
				var routeCount = await db.StringIncrementAsync(routeKey);
				await db.KeyExpireAsync(routeKey, TimeSpan.FromMinutes(2));

				if (routeCount > routeLimit.Value)
				{
					var info = new RateLimitExceededInfo
					{
						Type = "Route Specific",
						Limit = routeLimit.Value.ToString(),
						Current = routeCount.ToString(),
						ResetAt = nextMinute,
						Message = $"Route-specific rate limit exceeded: {routeCount}/{routeLimit} requests for path '{path}'. Resets at {nextMinute}"
					};

					if (isTrainingMode)
					{
						var violation = $"{now:yyyy-MM-dd HH:mm}|route|{path}|{routeCount}/{routeLimit}";
						await db.SetAddAsync(trainingViolationsKey, violation);
						Console.WriteLine($"🔍 [Training] Route {path} would have exceeded limit ({routeCount}/{routeLimit})");
						return (false, info);
					}

					Console.WriteLine($"*** => [RateLimit] Global route limit exceeded for {path} ({routeCount}/{routeLimit})");
					return (true, info);
				}
			}

			return (false, null);
		}
		catch (Exception ex)
		{
			Console.WriteLine($"❌ [RateLimiter] Redis error: {ex.Message}");
			// Fail open: allow all
			return (false, null);
		}
	}
}
