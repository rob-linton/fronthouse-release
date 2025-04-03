using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using StackExchange.Redis;
using FrontHouse.Common;

namespace RedisGraphViewer
{
    public class RedisService
    {
        private readonly IConnectionMultiplexer _redis;
        private readonly IDatabase _db;
        private readonly string _prefix;

        public RedisService(string connectionString, string prefix)
        {
            _redis = RedisConnectionFactory.GetConnection(connectionString);
            _db = _redis.GetDatabase();
            _prefix = prefix;
        }

		public async Task<List<GraphPoint>> GetBlockRatesAsync()
		//public async Task<List<GraphPoint>> GetBlockRatesAsyncDummy()
		{
			try
			{
				var server = _redis.GetServer(_redis.GetEndPoints()[0]);
				var totalKeys = server.Keys(pattern: $"{_prefix}req:total:*").ToArray();
				var data = new List<GraphPoint>();

				if (!totalKeys.Any())
				{
					Console.WriteLine($"No keys found matching pattern: {_prefix}req:total:*");
					return new List<GraphPoint>(); // Return empty list instead of null
				}

				foreach (var totalKey in totalKeys)
				{
					try
					{
						// Determine time remaining (TTL) and convert it to the target DateTime
						var ttl = await _db.KeyTimeToLiveAsync(totalKey);
						if (ttl == null)
						{
							Console.WriteLine($"Skipping key without TTL: {totalKey}");
							continue;
						}

						var totalMinutes = Convert.ToInt32(ttl.Value.TotalMinutes);

						var totalVal = await _db.StringGetAsync(totalKey);
						if (!double.TryParse(totalVal, out double total) || total <= 0)
						{
							Console.WriteLine($"Invalid total value for key {totalKey}: {totalVal}");
							continue;
						}

						// Get the matching blocked key
						string suffix = totalKey.ToString().Split(':').Last();
						var blockedKey = $"{_prefix}req:blocked:{suffix}";

						var blockedVal = await _db.StringGetAsync(blockedKey);
						if (!double.TryParse(blockedVal, out double blocked)) blocked = 0;

						double credibility = (1 - (blocked / total)) * 100.0;
						var point = new GraphPoint()
						{
							Total = total,
							Blocked = blocked,
							Credibility = credibility,
							TotalMinutes = totalMinutes,
							IpAddress = suffix
						};
						data.Add(point);
					}
					catch (Exception ex)
					{
						Console.WriteLine($"Error processing key {totalKey}: {ex.Message}");
						continue; // Skip this key and continue with others
					}
				}

				return data;
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Error fetching block rates: {ex.Message}");
				return new List<GraphPoint>(); // Return empty list on error
			}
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