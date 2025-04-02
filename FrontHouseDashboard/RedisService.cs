using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace RedisGraphViewer
{
    public class RedisService
    {
        private readonly ConnectionMultiplexer _redis;
        private readonly IDatabase _db;
        private readonly string _prefix;

        public RedisService(string connectionString, string prefix)
        {
            var options = ParseConnectionString(connectionString);
            _redis = ConnectionMultiplexer.Connect(options);
            _db = _redis.GetDatabase();
            _prefix = prefix;
        }

        private static ConfigurationOptions ParseConnectionString(string connectionString)
        {
            var options = new ConfigurationOptions();

            try
            {
                if (connectionString.StartsWith("redis://") || connectionString.StartsWith("rediss://"))
                {
                    var uri = new Uri(connectionString);
                    
                    // Set SSL based on scheme
                    options.Ssl = uri.Scheme == "rediss";

                    // Parse host and port
                    options.EndPoints.Add(uri.Host, uri.Port > 0 ? uri.Port : 6379);

                    // Parse username and password from UserInfo
                    if (!string.IsNullOrEmpty(uri.UserInfo))
                    {
                        var credentials = uri.UserInfo.Split(':');
                        if (credentials.Length == 2)
                        {
                            // If we have both username and password
                            if (!string.IsNullOrEmpty(credentials[0]))
                            {
                                options.User = Uri.UnescapeDataString(credentials[0]);
                            }
                            options.Password = Uri.UnescapeDataString(credentials[1]);
                        }
                        else if (credentials.Length == 1)
                        {
                            // If we only have password (format redis://:<password>@host)
                            options.Password = Uri.UnescapeDataString(credentials[0]);
                        }
                    }
                }
                else
                {
                    // Handle legacy format (direct endpoint) - assume non-SSL
                    options.EndPoints.Add(connectionString);
                    options.Ssl = false;
                }

                return options;
            }
            catch (Exception ex)
            {
                throw new ArgumentException($"Invalid Redis connection string format: {ex.Message}", nameof(connectionString));
            }
        }

		public async Task<List<GraphPoint>> GetBlockRatesAsync()
		//public async Task<List<GraphPoint>> GetBlockRatesAsyncDummy()
		{
			var server = _redis.GetServer(_redis.GetEndPoints()[0]);
			var totalKeys = server.Keys(pattern: $"{_prefix}req:total:*").ToArray();
			var data = new List<GraphPoint>();

			foreach (var totalKey in totalKeys)
			{
				// Determine time remaining (TTL) and convert it to the target DateTime (now - ttl)
				var ttl = await _db.KeyTimeToLiveAsync(totalKey);
				if (ttl == null) continue; // Skip keys without expiry

				//var timestamp = DateTime.UtcNow.Add(-ttl.Value); // We want to graph from "how old is this data point"
				var totalMinutes = Convert.ToInt32(ttl.Value.TotalMinutes);

				var totalVal = await _db.StringGetAsync(totalKey);
				if (!double.TryParse(totalVal, out double total) || total <= 0) continue;

				// Get the matching blocked key
				string suffix = totalKey.ToString().Split(':').Last(); // Get the unique suffix
				var blockedKey = $"{_prefix}req:blocked:{suffix}";

				var blockedVal = await _db.StringGetAsync(blockedKey);
				if (!double.TryParse(blockedVal, out double blocked)) blocked = 0;

				double credibility = (1 - (blocked / total)) * 100.0;
				var point = new GraphPoint ()
				{
					Total = total,
					Blocked = blocked,
					Credibility = credibility,
					TotalMinutes = totalMinutes,
					IpAddress = suffix
				};
				data.Add(point);
			}

			return data;
		}

		public async Task<List<GraphPoint>> GetBlockRatesAsyncDD()
		{
			// Simulate network latency (100-300ms)
			await Task.Delay(new Random().Next(100, 300));
			
			var data = new List<GraphPoint>();
			var rand = new Random();

			for (int i = 0; i < 1000; i++)
			{
				int totalMinutes = rand.Next(1, 1501); // 1 to 1500
				double total = rand.Next(1, 1000); // total > 0
				double blocked = rand.NextDouble() * total; // blocked <= total
				double credibility = (1 - (blocked / total)) * 100.0;

				var point = new GraphPoint
				{
					TotalMinutes = totalMinutes,
					Total = total,
					Blocked = blocked,
					Credibility = credibility
				};

				data.Add(point);
			}

			return data;
		}


	}
}