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
		var route = ProxyConfig.Current.Routes.FirstOrDefault(r => r.CompiledRegex.IsMatch(context.Request.Path));
		if (route == null)
		{
			context.Response.StatusCode = 502;
			await context.Response.WriteAsync("No matching route");
			return;
		}

		var ip = context.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "unknown";
		var path = context.Request.Path.ToString();

		if (await BlacklistService.ShouldBlockAsync(ip, path))
		{
			await TrackIpAsync(ip, blocked: true);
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

		foreach (var header in context.Request.Headers)
		{
			requestMessage.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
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
			return;
		}

		// Forward response status and headers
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

		// Forward response body
		await responseMessage.Content.CopyToAsync(context.Response.Body);

		// ⬇️ New: Safe learning logic
		var statusCode = (int)responseMessage.StatusCode;
		bool responseSuccess = statusCode >= 200 && statusCode < 400;
		bool clientFailure = statusCode >= 400 && statusCode < 500;

		await BlacklistService.Track5xxAndMaybePause(statusCode);

		if (await BlacklistService.IsLearningPaused())
		{
			Console.WriteLine($"*** => [Training] Skipped due to global pause (status {statusCode})");
		}
		else if (await BlacklistService.ShouldRateLimitLearning(ip, path))
		{
			Console.WriteLine($"*** => [Training] Rate-limited for {ip} on {path}");
		}
		else if (responseSuccess)
		{
			await BlacklistService.UpdateLocalListsAsync(path, true);
		}
		else if (clientFailure)
		{
			await BlacklistService.UpdateLocalListsAsync(path, false);
		}
		else
		{
			Console.WriteLine($"*** => [Training] Skipped {path} — status {statusCode} not suitable for learning.");
		}

		// ⬇️ Update IP credibility
		await TrackIpAsync(ip, blocked: !responseSuccess);
	}

	private static async Task TrackIpAsync(string ip, bool blocked)
	{
		var redis = ProxyConfig.RedisConnection.GetDatabase();
		string totalKey = $"{ClientPrefix}req:total:{ip}";
		string blockedKey = $"{ClientPrefix}req:blocked:{ip}";
		string allowAllKey = $"{ClientPrefix}req:allow:{ip}";
		TimeSpan ttl = TimeSpan.FromHours(1);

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
