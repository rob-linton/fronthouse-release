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

            Console.WriteLine($"[ConnectionTrackingMiddleware] Processing request: {context.Request.Method} {context.Request.Path} from {connectionInfo.ClientIp}");

            var stopwatch = Stopwatch.StartNew();

            // Capture request size
            if (context.Request.ContentLength.HasValue)
            {
                context.Items["BytesReceived"] = context.Request.ContentLength.Value;
            }

            // Store original body stream to calculate response size
            var originalBodyStream = context.Response.Body;
            using var responseBody = new System.IO.MemoryStream();
            context.Response.Body = responseBody;

            try
            {
                await _next(context);
                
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
                throw;
            }
            finally
            {
                stopwatch.Stop();

                // Copy response body back and track size
                responseBody.Position = 0;
                await responseBody.CopyToAsync(originalBodyStream);
                context.Response.Body = originalBodyStream;

                // Store bytes sent for UpdateConnection
                context.Items["BytesSent"] = responseBody.Length;

                // Update connection with all request info
                _tracker.UpdateConnection(sessionId, context);
            }
        }
    }
} 