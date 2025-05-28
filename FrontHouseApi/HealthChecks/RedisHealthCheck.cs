using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace FrontHouse.HealthChecks
{
    public class RedisHealthCheck : IHealthCheck
    {
        private readonly IConnectionMultiplexer _redis;

        public RedisHealthCheck(IConnectionMultiplexer redis)
        {
            _redis = redis;
        }

        public async Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var db = _redis.GetDatabase();
                await db.PingAsync();
                
                return HealthCheckResult.Healthy("Redis connection is healthy");
            }
            catch (RedisConnectionException ex)
            {
                return HealthCheckResult.Unhealthy("Redis connection failed", ex);
            }
            catch (Exception ex)
            {
                return HealthCheckResult.Degraded("Redis check encountered an error", ex);
            }
        }
    }
} 