using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using FrontHouseClient.Services;
using System.Linq;

namespace FrontHouseClient.Middleware
{
    public class ConnectionTrackingMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<ConnectionTrackingMiddleware> _logger;
        private readonly ConnectionTracker _tracker;

        public ConnectionTrackingMiddleware(RequestDelegate next, 
            ILogger<ConnectionTrackingMiddleware> logger,
            ConnectionTracker tracker)
        {
            _next = next;
            _logger = logger;
            _tracker = tracker;
            Console.WriteLine("[ConnectionTrackingMiddleware] Middleware initialized");
        }

        public async Task InvokeAsync(HttpContext context)
        {
            // Get client IP for session tracking
            var clientIp = context.Request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',')[0].Trim()
                ?? context.Request.Headers["X-Real-IP"].FirstOrDefault()
                ?? context.Connection.RemoteIpAddress?.ToString() 
                ?? "unknown";
            
            // Use IP address as session identifier
            var sessionId = clientIp;
            var connectionInfo = _tracker.GetOrCreateConnection(sessionId, context);

            // Store request start info
            var requestStart = DateTime.UtcNow;
            var initialRequestBodyPosition = context.Request.Body.CanSeek ? context.Request.Body.Position : 0;
            var initialResponseBodyPosition = context.Response.Body.CanSeek ? context.Response.Body.Position : 0;

            Console.WriteLine($"[ConnectionTrackingMiddleware] Processing request: {context.Request.Method} {context.Request.Path} from {connectionInfo.ClientIp}");

            // Track request start
            connectionInfo.TotalRequests++;
            var stopwatch = Stopwatch.StartNew();

            // Capture request size
            if (context.Request.ContentLength.HasValue)
            {
                connectionInfo.BytesReceived += context.Request.ContentLength.Value;
            }

            // Store original body stream to calculate response size
            var originalBodyStream = context.Response.Body;
            using var responseBody = new System.IO.MemoryStream();
            context.Response.Body = responseBody;

            var requestPath = context.Request.Path.ToString();
            var wasBlocked = false;

            try
            {
                await _next(context);

                // Track response
                connectionInfo.StatusCodeCounts.TryAdd(context.Response.StatusCode, 0);
                connectionInfo.StatusCodeCounts[context.Response.StatusCode]++;

                if (context.Response.StatusCode >= 400)
                {
                    connectionInfo.FailedRequests++;
                    if (context.Response.StatusCode == 403 || context.Response.StatusCode == 429)
                    {
                        wasBlocked = true;
                        connectionInfo.BlockedRequests++;
                    }
                }
                else
                {
                    connectionInfo.AllowedRequests++;
                }

                // Track unique paths (limit to prevent memory issues)
                if (connectionInfo.RequestedPaths.Count < 100 && 
                    !connectionInfo.RequestedPaths.Contains(requestPath))
                {
                    connectionInfo.RequestedPaths.Add(requestPath);
                }

                // Calculate bytes transferred
                if (context.Request.Body.CanSeek)
                {
                    var bytesReceived = context.Request.Body.Position - initialRequestBodyPosition;
                    context.Items["BytesReceived"] = bytesReceived;
                }
                
                if (context.Response.Body.CanSeek)
                {
                    var bytesSent = context.Response.Body.Position - initialResponseBodyPosition;
                    context.Items["BytesSent"] = bytesSent;
                }
                
                // Update connection with request info
                _tracker.UpdateConnection(sessionId, context);
                
                var duration = (DateTime.UtcNow - requestStart).TotalMilliseconds;
                Console.WriteLine($"[ConnectionTrackingMiddleware] Request completed: {context.Request.Method} {context.Request.Path} " +
                                $"- Status: {context.Response.StatusCode} - Duration: {duration:F0}ms");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ConnectionTrackingMiddleware] Request failed: {context.Request.Method} {context.Request.Path} " +
                                $"- Error: {ex.GetType().Name}: {ex.Message}");
                
                // Mark as failed request
                context.Response.StatusCode = 500;
                _tracker.UpdateConnection(sessionId, context);
                
                connectionInfo.FailedRequests++;
                wasBlocked = true;
                connectionInfo.BlockedRequests++;
                throw;
            }
            finally
            {
                stopwatch.Stop();

                // Copy response body back and track size
                responseBody.Position = 0;
                await responseBody.CopyToAsync(originalBodyStream);
                context.Response.Body = originalBodyStream;

                connectionInfo.BytesSent += responseBody.Length;

                // Check if this was blocked by blacklist
                if (wasBlocked && context.Items.ContainsKey("BlockedByBlacklist"))
                {
                    connectionInfo.BlacklistHits++;
                }

                // Check for rate limiting
                if (context.Response.StatusCode == 429)
                {
                    connectionInfo.RateLimitHits++;
                }

                // Check for ModSecurity blocks (usually indicated by specific headers or status)
                if (wasBlocked && context.Response.Headers.ContainsKey("X-ModSecurity-Block"))
                {
                    connectionInfo.ModSecurityBlocks++;
                }
            }
        }
    }
} 