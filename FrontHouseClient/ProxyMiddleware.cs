using System.Net;
using StackExchange.Redis;

public class ProxyMiddleware
{
	private readonly RequestDelegate _next;
	private static readonly string ClientPrefix = EnvHelper.Get("REDIS_CLIENT_PREFIX", "CLIENT:");

	public ProxyMiddleware(RequestDelegate next)
	{
		_next = next;
	}

	public async Task Invoke(HttpContext context)
	{
		var route = ProxyConfig.Current?.Routes.FirstOrDefault(r => r.CompiledRegex.IsMatch(context.Request.Path));
		if (route == null)
		{
			context.Response.StatusCode = 502;
			await context.Response.WriteAsync("No matching route");
			return;
		}

		var ip = context.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "unknown";
		var path = context.Request.Path.ToString();

		// 🔒 Rate limiting check
		if (await RateLimiter.IsLimitedAsync(ip, path))
		{
			context.Response.StatusCode = 429;
			await context.Response.WriteAsync("Rate limit exceeded");
			return;
		}


		var decision = await BlacklistService.ShouldBlockAsync(ip, path);
		if (decision != BlockDecision.Allow)
		{
			bool penalize = decision == BlockDecision.BlockDueToBlacklist;
			await TrackIpAsync(ip, blocked: penalize);
			context.Response.StatusCode = 403;
			await context.Response.WriteAsync("Blocked by proxy");
			return;
		}

		if (route.CircuitBreaker != null && route.CircuitOpenedAt.HasValue)
		{
			var secondsOpen = (DateTime.UtcNow - route.CircuitOpenedAt.Value).TotalSeconds;
			if (secondsOpen < route.CircuitBreaker.OpenPeriodSeconds)
			{
				context.Response.StatusCode = 503;
				await context.Response.WriteAsync("Service unavailable (circuit open)");
				return;
			}
			else
			{
				route.FailureCount = 0;
				route.CircuitOpenedAt = null;
			}
		}

		var targetUrl = route.SelectTarget(context);
		var targetUri = new Uri($"{targetUrl}{context.Request.Path}{context.Request.QueryString}");

		if (route.StickySession?.Enabled == true &&
			route.StickySession.Strategy == "Cookie" &&
			!context.Request.Cookies.ContainsKey(route.StickySession.CookieName))
		{
			var stickyVal = Guid.NewGuid().ToString("N");
			context.Response.Cookies.Append(route.StickySession.CookieName, stickyVal);
		}

		var handler = new HttpClientHandler
		{
			AllowAutoRedirect = false,
			ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
		};

		if (route.ClientCertificate?.CachedCert != null)
		{
			handler.ClientCertificates.Add(route.ClientCertificate.CachedCert);
		}

		using var httpClient = new HttpClient(handler);
		var requestMessage = new HttpRequestMessage
		{
			Method = new HttpMethod(context.Request.Method),
			RequestUri = targetUri,
			Content = new StreamContent(context.Request.Body)
		};

		// Get the client's IP address
		var clientIp = context.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "unknown";

		// Copy existing headers first
		foreach (var header in context.Request.Headers)
		{
			requestMessage.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
		}

		// Append X-Real-IP header
		if (requestMessage.Headers.Contains("X-Real-IP"))
		{
			var existingValues = requestMessage.Headers.GetValues("X-Real-IP").ToList();
			existingValues.Add(clientIp);
			requestMessage.Headers.Remove("X-Real-IP");
			requestMessage.Headers.TryAddWithoutValidation("X-Real-IP", existingValues);
		}
		else
		{
			requestMessage.Headers.TryAddWithoutValidation("X-Real-IP", clientIp);
		}

		HttpResponseMessage? responseMessage = null;
		Exception? lastEx = null;

		for (int attempt = 0; attempt <= (route.RetryPolicy?.MaxRetries ?? 0); attempt++)
		{
			try
			{
				responseMessage = await httpClient.SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead);
				route.FailureCount = 0;
				break;
			}
			catch (Exception ex)
			{
				lastEx = ex;
				route.FailureCount++;
				if (route.FailureCount >= (route.CircuitBreaker?.FailureThreshold ?? int.MaxValue))
				{
					route.CircuitOpenedAt = DateTime.UtcNow;
				}

				if (attempt < (route.RetryPolicy?.MaxRetries ?? 0))
					await Task.Delay(route.RetryPolicy?.RetryDelayMs ?? 0);
			}
		}

		if (responseMessage == null)
		{
			context.Response.StatusCode = 502;
			await context.Response.WriteAsync($"Upstream error: {lastEx?.Message}");
			await BlacklistService.UpdateLocalListsAsync(path, isSuccess: false);
			await TrackIpAsync(ip, blocked: true);
			return;
		}

		context.Response.StatusCode = (int)responseMessage.StatusCode;
		foreach (var header in responseMessage.Headers)
		{
			context.Response.Headers[header.Key] = header.Value.ToArray();
		}

		foreach (var header in responseMessage.Content.Headers)
		{
			context.Response.Headers[header.Key] = header.Value.ToArray();
		}
		context.Response.Headers.Remove("transfer-encoding");

		await responseMessage.Content.CopyToAsync(context.Response.Body);

		bool responseSuccess = responseMessage.IsSuccessStatusCode;
		await BlacklistService.UpdateLocalListsAsync(path, responseSuccess);
		await TrackIpAsync(ip, blocked: !responseSuccess);
	}

	private static async Task TrackIpAsync(string ip, bool blocked)
	{
		var redis = ProxyConfig.RedisConnection?.GetDatabase()
			?? throw new InvalidOperationException("Redis is not initialized.");

		string totalKey = $"{ClientPrefix}req:total:{ip}";
		string blockedKey = $"{ClientPrefix}req:blocked:{ip}";
		string allowAllKey = $"{ClientPrefix}req:allow:{ip}";
		TimeSpan ttl = TimeSpan.FromHours(24);

		var total = await redis.StringIncrementAsync(totalKey);
		await redis.KeyExpireAsync(totalKey, ttl);

		if (blocked)
		{
			await redis.StringIncrementAsync(blockedKey);
			await redis.KeyExpireAsync(blockedKey, ttl);
		}

		var blockedCount = (long)(await redis.StringGetAsync(blockedKey));
		var goodRatio = 1.0 - (double)blockedCount / total;
		double blockThreshold = EnvHelper.GetDouble("BLOCK_THRESHOLD", 0.5);

		if (goodRatio >= blockThreshold)
		{
			await redis.StringSetAsync(allowAllKey, "1", ttl);
			Console.WriteLine($"*** => [IP Credibility] {ip} is whitelisted (good ratio: {goodRatio:P0})");
		}
		else
		{
			await redis.KeyDeleteAsync(allowAllKey);
			Console.WriteLine($"*** => [IP Credibility] {ip} is NOT trusted (good ratio: {goodRatio:P0})");
		}
	}
}
