using System.Net;
using StackExchange.Redis;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Primitives;
using FrontHouseClient.Services;

public class ProxyMiddleware
{
	private readonly RequestDelegate _next;
	private readonly IHttpClientFactory _httpClientFactory;
	private static readonly string ClientPrefix = EnvHelper.Require("KEY");


	public ProxyMiddleware(RequestDelegate next, IHttpClientFactory httpClientFactory)
	{
		_next = next;
		_httpClientFactory = httpClientFactory;
	}

	//
	// start the main ingestion
	//

	public async Task Invoke(HttpContext context)
	{
		var path = context.Request.Path.ToString();
		var ip = context.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "unknown";
		
		Console.WriteLine($"\n[ProxyMiddleware] ====== NEW REQUEST ======");
		Console.WriteLine($"[ProxyMiddleware] {context.Request.Method} {path} from {ip}");
		Console.WriteLine($"[ProxyMiddleware] User-Agent: {context.Request.Headers["User-Agent"].FirstOrDefault() ?? "None"}");
		
		if (context.Request.Headers.TryGetValue("X-Forwarded-For", out var forwardedFor))
		{
			ip = forwardedFor.FirstOrDefault()?.Split(',')[0].Trim() ?? ip;
			Console.WriteLine($"[ProxyMiddleware] X-Forwarded-For: {ip}");
		}
		
		var route = ProxyConfig.Current?.Routes.FirstOrDefault(r => r.CompiledRegex.IsMatch(context.Request.Path));
		if (route == null)
		{
			context.Response.StatusCode = 502;
			await context.Response.WriteAsync("No matching route");
			return;
		}

		// Check if this is a gRPC request
		if (IsGrpcRequest(context.Request))
		{
			await HandleGrpcRequest(context, route);
			return;
		}

		// Check if this is a WebSocket request
		if (context.WebSockets.IsWebSocketRequest)
		{
			await HandleWebSocketRequest(context, route);
			return;
		}

		IDatabase? redis = null;
		try
		{
			redis = ProxyConfig.RedisConnection?.GetDatabase();
			if (redis == null)
				throw new Exception("Redis is not initialized.");
		}
		catch (Exception ex)
		{
			Console.WriteLine($"❌ [ProxyMiddleware] Redis unavailable: {ex.Message}");
			// Fail open: set safe defaults
		}
		string totalKey = $"{ClientPrefix}:req:total:{ip}";
		string blockedKey = $"{ClientPrefix}:req:blocked:{ip}";
		string allowAllKey = $"{ClientPrefix}:req:allow:{ip}";

		long total = 1, blockedCount = 0;
		try
		{
			if (redis != null)
			{
				total = (long)(await redis.StringGetAsync(totalKey));
				blockedCount = (long)(await redis.StringGetAsync(blockedKey));
			}
		}
		catch (Exception ex)
		{
			Console.WriteLine($"❌ [ProxyMiddleware] Redis read error: {ex.Message}");
			// Fail open: use safe defaults
			total = 1; blockedCount = 0;
		}
		double credibility = 1.0 - (double)blockedCount / total;
		
		Console.WriteLine($"[ProxyMiddleware] IP Credibility: {credibility:P0} (Total: {total}, Blocked: {blockedCount})");
		
		double blockThreshold = EnvHelper.GetDouble("BLOCK_THRESHOLD", 0.5);

		// 🔒 Rate limiting check
		var (isLimited, limitInfo) = await RateLimiter.IsLimitedAsync(ip, path);
		if (isLimited)
		{
			context.Items["RateLimited"] = true;
			Console.WriteLine($"[ProxyMiddleware] RATE LIMITED: {ip} - Path: {path}");
			Console.WriteLine($"[ProxyMiddleware]   Type: {limitInfo!.Type} - Current: {limitInfo.Current}/{limitInfo.Limit}");
			Console.WriteLine($"[ProxyMiddleware]   Reset at: {limitInfo.ResetAt}");
			
			context.Response.StatusCode = 429;
			context.Response.Headers.Append("X-RateLimit-Type", limitInfo!.Type);
			context.Response.Headers.Append("X-RateLimit-Limit", limitInfo.Limit.ToString());
			context.Response.Headers.Append("X-RateLimit-Current", limitInfo.Current.ToString());
			context.Response.Headers.Append("X-RateLimit-Reset", limitInfo.ResetAt);
			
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
			
			Console.WriteLine($"[ProxyMiddleware] BLOCKED: {ip} - Path: {path}");
			Console.WriteLine($"[ProxyMiddleware]   Decision: {decision}");
			Console.WriteLine($"[ProxyMiddleware]   Credibility: {credibility:P0}");
			
			// Add this line to set the context item
			if (penalize)
			{
				context.Items["BlockedByBlacklist"] = true;
				Console.WriteLine($"[ProxyMiddleware]   Reason: IP is blacklisted (penalized)");
			}
			else
			{
				Console.WriteLine($"[ProxyMiddleware]   Reason: Path/URL pattern blocked");
			}
			
			await TrackIpAsync(ip, blocked: penalize);
			context.Response.StatusCode = 403;
			await context.Response.WriteAsync("Blocked");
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
					var db = ProxyConfig.RedisConnection?.GetDatabase();
					var now = DateTime.UtcNow;
					var trainingKey = $"{ClientPrefix}:training:circuit:violations";
					var violation = $"{now:yyyy-MM-dd HH:mm}|{context.Request.Path}|{route.CircuitBreaker.OpenPeriodSeconds}s";
					try
					{
						if (db != null)
							await db.SetAddAsync(trainingKey, violation);
					}
					catch (Exception ex)
					{
						Console.WriteLine($"❌ [ProxyMiddleware] Redis circuit breaker log error: {ex.Message}");
						// Fail open: do nothing
					}
					Console.WriteLine($"🔍 [Training] Circuit breaker would have blocked request to {context.Request.Path} from {ip}, credibility ({credibility:P0})");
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

		// Use the named "proxy" client from the factory
		var httpClient = _httpClientFactory.CreateClient("proxy");
		
		// Handle client certificates if needed
		if (route.ClientCertificate?.CachedCert != null)
		{
			// Note: Client certificates need to be configured via HttpClientHandler in the factory
			// This is a limitation that needs to be addressed in production
			Console.WriteLine($"[ProxyMiddleware] WARNING: Client certificate for route not applied - configure in HttpClientFactory");
		}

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
			// write the header for debugging:
			//Console.WriteLine($"Header: {header.Key} = {header.Value}");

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
		// Remove the duplicate declaration since we already have 'ip' variable

		// Append X-Real-IP header
		if (requestMessage.Headers.Contains("X-Real-IP"))
		{
			var existingValues = requestMessage.Headers.GetValues("X-Real-IP").ToList();
			existingValues.Add(ip);
			requestMessage.Headers.Remove("X-Real-IP");
			requestMessage.Headers.TryAddWithoutValidation("X-Real-IP", existingValues);
		}
		else
		{
			requestMessage.Headers.TryAddWithoutValidation("X-Real-IP", ip);
		}

		// set the host
		requestMessage.Headers.Host = targetUri.Host;

		//
		// now we can send the request
		//

		

		HttpResponseMessage? responseMessage = null;
		HttpResponseMessage? responseWafMessage = null;
		Exception? lastEx = null;

		// TODO send request to OWASP CRS
		// if the result is 200 then continue as normal
		// if the request is a 400 then dont send the request and process a 400 as per normal

		// send to WAF
		bool requestOK = true;
		if (EnvHelper.GetBool("OWASP_CRS_ENABLED", true))
		{
			var wafUrl = EnvHelper.Require("OWASP_CRS_URL");

			// console output
			Console.WriteLine("-----------------------------------------------------------------------------------------");
			Console.WriteLine($"*** => 🔒 [WAF] Sending request to WAF: {wafUrl}");
			Console.WriteLine($"*** => 🔒 [WAF] Request to WAF: {requestMessage.RequestUri}");
			Console.WriteLine($"*** => 🔒 [WAF] Request method: {requestMessage.Method}");
			//Console.WriteLine($"*** => 🔒 [WAF] Request headers: {string.Join(", ", requestMessage.Headers)}");

			// Build wafRequest to mimic the incoming request
			var wafUri = new UriBuilder(wafUrl)
			{
				Path = context.Request.Path,
				Query = context.Request.QueryString.HasValue ? context.Request.QueryString.Value : string.Empty
			}.Uri;
			var wafRequest = new HttpRequestMessage
			{
				Method = new HttpMethod(context.Request.Method),
				RequestUri = wafUri,
				Content = new StreamContent(bodyStream)
			};

			// Copy content-type and other content headers
			if (context.Request.ContentType != null)
			{
				wafRequest.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(context.Request.ContentType);
			}

			if (context.Request.ContentLength.HasValue)
			{
				wafRequest.Content.Headers.ContentLength = context.Request.ContentLength.Value;
			}

			foreach (var header in context.Request.Headers)
			{
				if (header.Key.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) &&
					header.Key != "Content-Length" &&
					header.Key != "Content-Type")
				{
					wafRequest.Content.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
				}
				else
				{
					wafRequest.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
				}
			}
			try
			{
				responseWafMessage = await httpClient.SendAsync(wafRequest);
				if (responseWafMessage.StatusCode != HttpStatusCode.OK)
				{
					requestOK = false;
				}
			}
			catch 
			{ 
				// Log the error
				Console.WriteLine($"*** => ⚠️ [WAF] Error sending request to WAF: {lastEx?.Message}");
				
				// fail open
				requestOK = true;
			}
			finally
			{
				bodyStream.Position = 0;  // Reset position for the actual request
			}
			Console.WriteLine($"*** => ✅ [WAF] OK");
		}

		// Add WAF blocking logic
		if (!requestOK)
		{
			context.Items["WafBlocked"] = true;
			Console.WriteLine($"[ProxyMiddleware] WAF BLOCKED: {ip} - Path: {path}");
			Console.WriteLine($"[ProxyMiddleware]   WAF Response Status: {responseWafMessage?.StatusCode}");
			Console.WriteLine($"[ProxyMiddleware]   WAF Headers: {string.Join(", ", responseWafMessage?.Headers.Select(h => $"{h.Key}={h.Value.FirstOrDefault()}") ?? Enumerable.Empty<string>())}");
			
			context.Response.Headers["X-ModSecurity-Block"] = "true";
			context.Response.StatusCode = 403;
			await context.Response.WriteAsync("Blocked by WAF");
			return;
		}

		if (requestOK)
		{
			for (int attempt = 0; attempt <= (route.RetryPolicy?.MaxRetries ?? 0); attempt++)
			{

				try
				{
					Console.WriteLine($"Sending request to {targetUrl} with method {requestMessage.Method}");
					responseMessage = await httpClient.SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead);

					// check if it is a 200-299 or 302
					if (responseMessage.IsSuccessStatusCode || ((int)responseMessage.StatusCode >= 300 && (int)responseMessage.StatusCode <= 399))
					{
						// Log success
						Console.WriteLine($"*** => ℹ️ [Information] Request to {targetUrl} succeeded");
					}
					else
					{
						Console.WriteLine($"*** => ℹ️ [Information] Request to {targetUrl} failed with status code {(int)responseMessage.StatusCode}");
						//Console.WriteLine($"   Response: {await responseMessage.Content.ReadAsStringAsync()}");
					}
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
		}

		if (responseMessage == null)
		{
			context.Response.StatusCode = 502;
			await context.Response.WriteAsync($"Upstream error: {lastEx?.Message}");
			return;
		}

		// If the response was successful, record it as a success
		if (responseMessage.IsSuccessStatusCode || ((int)responseMessage.StatusCode >= 300 && (int)responseMessage.StatusCode <= 399))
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

		// Only blacklist 4xx responses, whitelist 2xx and 3xx, ignore 5xx
		var statusCode = (int)responseMessage.StatusCode;
		if (statusCode < 500)  // Only process 2xx, 3xx, and 4xx
		{
			bool responseSuccess = statusCode < 400;  // 2xx and 3xx are success
			await BlacklistService.UpdateLocalListsAsync(path, responseSuccess);
			await TrackIpAsync(ip, blocked: !responseSuccess);
		}

		await responseMessage.Content.CopyToAsync(context.Response.Body);
		await context.Response.Body.FlushAsync();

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
		

		// Log headers for debugging
		foreach (var header in context.Request.Headers)
		{
			Console.WriteLine($"    {header.Key}: {header.Value}");
		}

		var clientWebSocket = new ClientWebSocket();
		
		// Fix header access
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
		clientWebSocket.Options.SetRequestHeader("X-Forwarded-For", context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
		clientWebSocket.Options.SetRequestHeader("X-Forwarded-Proto", context.Request.Scheme);
		clientWebSocket.Options.SetRequestHeader("X-Real-IP", context.Connection.RemoteIpAddress?.ToString() ?? "unknown");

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
					// Fix header handling by using the indexer syntax
					context.Response.Headers["grpc-status"] = ((int)StatusCode.Internal).ToString();
					context.Response.Headers["grpc-message"] = $"WebSocket connection failed: {ex.Message}";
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
		IDatabase? redis = null;
		try
		{
			redis = ProxyConfig.RedisConnection?.GetDatabase();
			if (redis == null)
				throw new Exception("Redis is not initialized.");

			string totalKey = $"{ClientPrefix}:req:total:{ip}";
			string blockedKey = $"{ClientPrefix}:req:blocked:{ip}";
			string allowAllKey = $"{ClientPrefix}:req:allow:{ip}";
			TimeSpan ttl = TimeSpan.FromHours(24);

			var total = await redis.StringIncrementAsync(totalKey);
			await redis.KeyExpireAsync(totalKey, ttl);

			if (blocked)
			{
				await redis.StringIncrementAsync(blockedKey);
				await redis.KeyExpireAsync(blockedKey, ttl);
			}

			var blockedCount = (long)(await redis.StringGetAsync(blockedKey));
			var credibility = 1.0 - (double)blockedCount / total;
			double blockThreshold = EnvHelper.GetDouble("BLOCK_THRESHOLD", 0.5);

			if (credibility >= blockThreshold)
			{
				await redis.StringSetAsync(allowAllKey, "1", ttl);
				Console.WriteLine($"*** => 🛡️ [IP Credibility] {ip} is whitelisted, credibility ({credibility:P0})");
			}
			else
			{
				await redis.KeyDeleteAsync(allowAllKey);
				Console.WriteLine($"*** => 🛡️ [IP Credibility] {ip} is NOT trusted, credibility ({credibility:P0})");
			}
		}
		catch (Exception ex)
		{
			Console.WriteLine($"❌ [TrackIpAsync] Redis error: {ex.Message}");
			// Fail open: do nothing
		}
	}

	private bool IsGrpcRequest(HttpRequest request)
	{
		return request.ContentType?.StartsWith("application/grpc") == true ||
			   request.Headers.ContainsKey("grpc-timeout") ||
			   request.Headers.ContainsKey("grpc-encoding") ||
			   request.Headers.ContainsKey("grpc-accept-encoding");
	}

	private async Task HandleGrpcRequest(HttpContext context, ProxyRoute route)
	{
		var targetUrl = route.SelectTarget(context);
		
		// Configure gRPC channel
		var channelOptions = new GrpcChannelOptions
		{
			HttpHandler = new SocketsHttpHandler
			{
				EnableMultipleHttp2Connections = true,
				KeepAlivePingDelay = TimeSpan.FromSeconds(60),
				KeepAlivePingTimeout = TimeSpan.FromSeconds(30),
				PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
				SslOptions = new System.Net.Security.SslClientAuthenticationOptions
				{
					EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
					RemoteCertificateValidationCallback = (sender, certificate, chain, errors) => true
				}
			},
			MaxReceiveMessageSize = null, // No limit
			MaxSendMessageSize = null     // No limit
		};

		using var channel = GrpcChannel.ForAddress(targetUrl, channelOptions);

		try
		{
			// Create bidirectional pipe for request/response streaming
			var requestStream = new MemoryStream();
			await context.Request.Body.CopyToAsync(requestStream);
			requestStream.Position = 0;

			// Forward headers
			var headers = new Metadata();
			foreach (var header in context.Request.Headers)
			{
				if (!IsRestrictedHeader(header.Key))
				{
					var headerValue = header.Value.ToString();
					if (!string.IsNullOrEmpty(headerValue))
					{
						headers.Add(header.Key, headerValue);
					}
				}
			}

			// Add forwarding headers
			headers.Add("x-real-ip", context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
			headers.Add("x-forwarded-for", context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
			headers.Add("x-forwarded-proto", context.Request.Scheme);

			// Create call invoker for the gRPC channel
			var invoker = channel.CreateCallInvoker();

			// Create method definition
			var methodName = context.Request.Path.ToString().TrimStart('/');
			var serviceName = context.Request.Headers["grpc-service"].ToString() ?? "UnknownService";

			var method = new Method<byte[], byte[]>(
				MethodType.Unary,
				serviceName,
				methodName,
				new Marshaller<byte[]>(x => x, x => x),
				new Marshaller<byte[]>(x => x, x => x)
			);

			// Make the call
			var call = invoker.AsyncUnaryCall(
				method,
				serviceName,
				new CallOptions(headers),
				requestStream.ToArray()
			);

			try
			{
				var response = await call.ResponseAsync;

				// Forward response headers
				foreach (var header in call.GetTrailers())
				{
					if (!IsRestrictedHeader(header.Key))
					{
						context.Response.Headers[header.Key] = header.Value;
					}
				}

				// Set response content type
				context.Response.Headers["Content-Type"] = "application/grpc";
				
				// Write response
				await context.Response.Body.WriteAsync(response);
			}
			catch (RpcException ex)
			{
				context.Response.StatusCode = StatusCodeToHttpStatus(ex.StatusCode);
				context.Response.Headers["grpc-status"] = ((int)ex.StatusCode).ToString();
				if (!string.IsNullOrEmpty(ex.Status.Detail))
				{
					context.Response.Headers["grpc-message"] = ex.Status.Detail;
				}
			}
			catch (Exception ex)
			{
				context.Response.StatusCode = 502;
				context.Response.Headers["grpc-status"] = ((int)StatusCode.Internal).ToString();
				context.Response.Headers["grpc-message"] = $"Proxy error: {ex.Message}";
			}
		}
		catch (Exception ex)
		{
			context.Response.StatusCode = 502;
			context.Response.Headers.Append("grpc-status", ((int)StatusCode.Internal).ToString());
			context.Response.Headers.Append("grpc-message", $"Proxy error: {ex.Message}");
		}
	}

	private int StatusCodeToHttpStatus(StatusCode statusCode)
	{
		return statusCode switch
		{
			StatusCode.OK => 200,
			StatusCode.Cancelled => 408,
			StatusCode.Unknown => 500,
			StatusCode.InvalidArgument => 400,
			StatusCode.DeadlineExceeded => 504,
			StatusCode.NotFound => 404,
			StatusCode.AlreadyExists => 409,
			StatusCode.PermissionDenied => 403,
			StatusCode.ResourceExhausted => 429,
			StatusCode.FailedPrecondition => 412,
			StatusCode.Aborted => 409,
			StatusCode.OutOfRange => 400,
			StatusCode.Unimplemented => 501,
			StatusCode.Internal => 500,
			StatusCode.Unavailable => 503,
			StatusCode.DataLoss => 500,
			StatusCode.Unauthenticated => 401,
			_ => 500
		};
	}
}
