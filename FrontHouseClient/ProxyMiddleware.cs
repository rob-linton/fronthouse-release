using System.Net;
using StackExchange.Redis;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text.Json;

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

		// Check if this is a WebSocket request
		if (context.WebSockets.IsWebSocketRequest)
		{
			await HandleWebSocketRequest(context, route);
			return;
		}

		var ip = context.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "unknown";
		var path = context.Request.Path.ToString();

		// 🔒 Rate limiting check
		var (isLimited, limitInfo) = await RateLimiter.IsLimitedAsync(ip, path);
		if (isLimited)
		{
			context.Response.StatusCode = 429;
			context.Response.Headers.Add("X-RateLimit-Type", limitInfo!.Type);
			context.Response.Headers.Add("X-RateLimit-Limit", limitInfo.Limit);
			context.Response.Headers.Add("X-RateLimit-Current", limitInfo.Current);
			context.Response.Headers.Add("X-RateLimit-Reset", limitInfo.ResetAt);
			
			var response = new
			{
				error = "Rate limit exceeded",
				details = limitInfo.Message,
				type = limitInfo.Type,
				limit = limitInfo.Limit,
				current = limitInfo.Current,
				resetAt = limitInfo.ResetAt
			};

			context.Response.ContentType = "application/json";
			await context.Response.WriteAsync(JsonSerializer.Serialize(response));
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

		// Circuit breaker check
		if (route.CircuitBreaker != null && route.CircuitOpenedAt.HasValue)
		{
			var secondsOpen = (DateTime.UtcNow - route.CircuitOpenedAt.Value).TotalSeconds;
			if (secondsOpen < route.CircuitBreaker.OpenPeriodSeconds)
			{
				if (BlacklistService.IsTrainingMode())
				{
					// Track circuit breaker triggers in training mode
					var db = ProxyConfig.RedisConnection!.GetDatabase();
					var now = DateTime.UtcNow;
					var trainingKey = $"{ClientPrefix}training:circuit:violations";
					var violation = $"{now:yyyy-MM-dd HH:mm}|{context.Request.Path}|{route.CircuitBreaker.OpenPeriodSeconds}s";
					await db.SetAddAsync(trainingKey, violation);
					Console.WriteLine($"🔍 [Training] Circuit breaker would have blocked request to {context.Request.Path}");
				}
				else
				{
					context.Response.StatusCode = 503;
					await context.Response.WriteAsync("Service unavailable (circuit open)");
					return;
				}
			}
			else
			{
				route.FailureCount = 0;
				route.CircuitOpenedAt = null;
			}
		}

		var targetUrl = route.SelectTarget(context);
		var targetUri = new Uri(targetUrl);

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
		
		// Read the body stream into a memory stream so we can reuse it
		var bodyStream = new MemoryStream();
		if (context.Request.Body != null)
		{
			await context.Request.Body.CopyToAsync(bodyStream);
			bodyStream.Position = 0;  // Reset position for reading
		}

		var requestMessage = new HttpRequestMessage
		{
			Method = new HttpMethod(context.Request.Method),
			RequestUri = targetUri,
			Content = new StreamContent(bodyStream)
		};

		// Copy content-type and other content headers
		if (context.Request.ContentType != null)
		{
			requestMessage.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(context.Request.ContentType);
		}

		// Copy content length if present
		if (context.Request.ContentLength.HasValue)
		{
			requestMessage.Content.Headers.ContentLength = context.Request.ContentLength.Value;
		}

		// Copy other content headers
		foreach (var header in context.Request.Headers)
		{
			if (header.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) &&
				header.Key != "Content-Length" &&  // We handled this above
				header.Key != "Content-Type")      // We handled this above
			{
				requestMessage.Content.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
			}
			else
			{
				requestMessage.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
			}
		}

		// Get the client's IP address
		var clientIp = context.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "unknown";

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
				
				// Record success and reset failure tracking
				route.RecordSuccess();
				break;
			}
			catch (Exception ex)
			{
				lastEx = ex;
				route.RecordFailure();  // Use new failure tracking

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

		// If the response was successful, record it as a success
		if (responseMessage.IsSuccessStatusCode)
		{
			route.RecordSuccess();
		}
		else if (responseMessage.StatusCode >= HttpStatusCode.InternalServerError)
		{
			// Record failure for 5xx errors
			route.RecordFailure();
		}
		// Don't count 4xx errors as circuit breaker failures since they're client errors

		context.Response.StatusCode = (int)responseMessage.StatusCode;
		foreach (var header in responseMessage.Headers)
		{
			if (!IsRestrictedHeader(header.Key))
			{
				context.Response.Headers[header.Key] = header.Value.ToArray();
			}
		}

		foreach (var header in responseMessage.Content.Headers)
		{
			if (!IsRestrictedHeader(header.Key))
			{
				context.Response.Headers[header.Key] = header.Value.ToArray();
			}
		}

		// Remove problematic headers
		context.Response.Headers.Remove("transfer-encoding");
		context.Response.Headers.Remove("connection");
		context.Response.Headers.Remove("keep-alive");
		context.Response.Headers.Remove("upgrade");
		context.Response.Headers.Remove("proxy-connection");

		await responseMessage.Content.CopyToAsync(context.Response.Body);

		// Only blacklist 4xx responses, whitelist 2xx and 3xx, ignore 5xx
		var statusCode = (int)responseMessage.StatusCode;
		if (statusCode < 500)  // Only process 2xx, 3xx, and 4xx
		{
			bool responseSuccess = statusCode < 400;  // 2xx and 3xx are success
			await BlacklistService.UpdateLocalListsAsync(path, responseSuccess);
			await TrackIpAsync(ip, blocked: !responseSuccess);
		}
	}

	private bool IsRestrictedHeader(string headerName)
	{
		return headerName.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
			   headerName.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
			   headerName.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase) ||
			   headerName.Equals("Upgrade", StringComparison.OrdinalIgnoreCase) ||
			   headerName.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase);
	}

	private async Task HandleWebSocketRequest(HttpContext context, ProxyRoute route)
	{
		var targetUrl = route.SelectTarget(context);
		if (targetUrl.StartsWith("http://"))
			targetUrl = targetUrl.Replace("http://", "ws://");
		else if (targetUrl.StartsWith("https://"))
			targetUrl = targetUrl.Replace("https://", "wss://");

		Console.WriteLine($"🔌 WebSocket connection request:");
		Console.WriteLine($"  From: {context.Request.Path}{context.Request.QueryString}");
		Console.WriteLine($"  To: {targetUrl}");
		Console.WriteLine($"  PreserveRequestPath: {route.PreserveRequestPath}");
		Console.WriteLine($"  PreserveQueryString: {route.PreserveQueryString}");

		// Log headers for debugging
		foreach (var header in context.Request.Headers)
		{
			Console.WriteLine($"    {header.Key}: {header.Value}");
		}

		var clientWebSocket = new ClientWebSocket();
		
		// Copy headers that are safe to forward
		foreach (var header in context.Request.Headers)
		{
			try
			{
				if (!header.Key.StartsWith("Sec-WebSocket") && 
					header.Key != "Connection" &&              
					header.Key != "Upgrade" &&                
					header.Key != "Host")                     
				{
					Console.WriteLine($"  ✓ Set header: {header.Key}");
					clientWebSocket.Options.SetRequestHeader(header.Key, header.Value);
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine($"  ⚠️ Could not set header {header.Key}: {ex.Message}");
			}
		}

		// Add forwarding headers
		clientWebSocket.Options.SetRequestHeader("X-Forwarded-For", context.Connection.RemoteIpAddress?.ToString());
		clientWebSocket.Options.SetRequestHeader("X-Forwarded-Proto", context.Request.Scheme);
		clientWebSocket.Options.SetRequestHeader("X-Real-IP", context.Connection.RemoteIpAddress?.ToString());

		// Configure WebSocket options
		clientWebSocket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
		
		// Configure TLS
		ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls13;
		ServicePointManager.ServerCertificateValidationCallback = (sender, certificate, chain, errors) => true;

		try
		{
			Console.WriteLine($"🤝 Attempting WebSocket connection to {targetUrl}...");
			Console.WriteLine($"  Using TLS 1.2/1.3 with custom certificate validation");
			
			using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
			await clientWebSocket.ConnectAsync(new Uri(targetUrl), cts.Token);

			Console.WriteLine($"✅ WebSocket connection established");

			var serverWebSocket = await context.WebSockets.AcceptWebSocketAsync(
				clientWebSocket.SubProtocol
			);

			await Task.WhenAll(
				PumpWebSocket(clientWebSocket, serverWebSocket, context.RequestAborted),
				PumpWebSocket(serverWebSocket, clientWebSocket, context.RequestAborted)
			);
		}
		catch (Exception ex)
		{
			Console.WriteLine($"❌ Failed to connect to upstream WebSocket: {ex.Message}");
			Console.WriteLine($"Stack trace: {ex.StackTrace}");
			
			if (ex.InnerException != null)
			{
				Console.WriteLine($"Inner exception: {ex.InnerException.Message}");
				Console.WriteLine($"Inner stack trace: {ex.InnerException.StackTrace}");

				if (ex.InnerException.InnerException != null)
				{
					Console.WriteLine($"Inner inner exception: {ex.InnerException.InnerException.Message}");
					Console.WriteLine($"Inner inner stack trace: {ex.InnerException.InnerException.StackTrace}");
				}
			}

			try
			{
				if (context.WebSockets.IsWebSocketRequest)
				{
					var serverWebSocket = await context.WebSockets.AcceptWebSocketAsync();
					await serverWebSocket.CloseAsync(
						WebSocketCloseStatus.InternalServerError,
						$"Failed to connect to upstream: {ex.Message}",
						CancellationToken.None
					);
				}
				else
				{
					context.Response.StatusCode = 502;
					await context.Response.WriteAsync($"WebSocket connection failed: {ex.Message}");
				}
			}
			catch
			{
				// If we can't send a response, there's not much we can do
			}
		}
	}

	private async Task PumpWebSocket(WebSocket source, WebSocket destination, CancellationToken cancellationToken)
	{
		var buffer = new byte[16 * 1024];
		try
		{
			while (true)
			{
				WebSocketReceiveResult result;
				try
				{
					result = await source.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
				}
				catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely)
				{
					await CloseWebSocketAsync(destination, WebSocketCloseStatus.EndpointUnavailable, "Remote endpoint closed connection");
					return;
				}

				if (result.MessageType == WebSocketMessageType.Close)
				{
					await CloseWebSocketAsync(destination, result.CloseStatus ?? WebSocketCloseStatus.NormalClosure, result.CloseStatusDescription ?? "Connection closed");
					return;
				}

				await destination.SendAsync(new ArraySegment<byte>(buffer, 0, result.Count), result.MessageType, result.EndOfMessage, cancellationToken);
			}
		}
		catch (Exception ex)
		{
			Console.WriteLine($"❌ WebSocket Error: {ex.Message}");
			Console.WriteLine($"Stack trace: {ex.StackTrace}");
			try
			{
				await CloseWebSocketAsync(source, WebSocketCloseStatus.InternalServerError, "Internal error occurred");
				await CloseWebSocketAsync(destination, WebSocketCloseStatus.InternalServerError, "Internal error occurred");
			}
			catch
			{
				// Best effort cleanup
			}
		}
	}

	private async Task CloseWebSocketAsync(WebSocket webSocket, WebSocketCloseStatus status, string description)
	{
		try
		{
			if (webSocket.State == WebSocketState.Open)
			{
				await webSocket.CloseAsync(status, description, CancellationToken.None);
			}
		}
		catch
		{
			// Best effort cleanup
		}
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
