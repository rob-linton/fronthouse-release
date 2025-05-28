using System;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using StackExchange.Redis;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;

namespace FrontHouse.Middleware
{
    public class RateLimitingMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly RateLimitOptions _options;

        public RateLimitingMiddleware(RequestDelegate next, RateLimitOptions options)
        {
            _next = next;
            _options = options;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            // Skip rate limiting for health checks
            if (context.Request.Path.StartsWithSegments("/ping"))
            {
                await _next(context);
                return;
            }

            var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
            var db = redis.GetDatabase();

            var clientId = GetClientIdentifier(context);
            var windowKey = $"ratelimit:{clientId}:{DateTime.UtcNow:yyyyMMddHHmm}";

            try
            {
                var count = await db.StringIncrementAsync(windowKey);
                
                if (count == 1)
                {
                    await db.KeyExpireAsync(windowKey, TimeSpan.FromMinutes(1));
                }

                if (count > _options.RequestsPerMinute)
                {
                    await HandleRateLimitExceeded(context, count);
                    return;
                }

                // Add rate limit headers
                context.Response.Headers["X-RateLimit-Limit"] = _options.RequestsPerMinute.ToString();
                context.Response.Headers["X-RateLimit-Remaining"] = Math.Max(0, _options.RequestsPerMinute - count).ToString();
                context.Response.Headers["X-RateLimit-Reset"] = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeSeconds().ToString();
            }
            catch (RedisException)
            {
                // If Redis is down, allow the request but log it
                context.Response.Headers["X-RateLimit-Status"] = "unavailable";
            }

            await _next(context);
        }

        private string GetClientIdentifier(HttpContext context)
        {
            // Try API key first
            if (context.Request.Headers.TryGetValue("X-API-Key", out var apiKey))
            {
                return $"key:{apiKey}";
            }

            // Fall back to IP address
            var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            
            // Check for forwarded IP
            if (context.Request.Headers.TryGetValue("X-Forwarded-For", out var forwardedFor))
            {
                ip = forwardedFor.ToString().Split(',')[0].Trim();
            }

            return $"ip:{ip}";
        }

        private async Task HandleRateLimitExceeded(HttpContext context, long count)
        {
            context.Response.StatusCode = 429;
            context.Response.Headers["Retry-After"] = "60";
            context.Response.ContentType = "application/json";

            var response = new
            {
                error = "Rate limit exceeded",
                message = $"Too many requests. Limit is {_options.RequestsPerMinute} per minute.",
                retryAfter = 60
            };

            await context.Response.WriteAsync(JsonSerializer.Serialize(response));
        }
    }

    public class RateLimitOptions
    {
        public int RequestsPerMinute { get; set; } = 60;
        public bool EnableKeyBasedLimiting { get; set; } = true;
    }
} 