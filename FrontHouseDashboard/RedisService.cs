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

			var options = new ConfigurationOptions
			{
				EndPoints = { connectionString }
#if DEBUG
#else
				,Ssl = true
#endif
			};

			_redis = ConnectionMultiplexer.Connect(options);
            _db = _redis.GetDatabase();
            _prefix = prefix;
        }


		public async Task<List<GraphPoint>> GetBlockRatesAsync()
		//public async Task<List<GraphPoint>> GetBlockRatesAsyncDummy()
		{
			var server = _redis.GetServer(_redis.GetEndPoints()[0]);
			var totalKeys = server.Keys(pattern: $"{_prefix}:req:total:*").ToArray();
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
				var blockedKey = $"{_prefix}:req:blocked:{suffix}";

				var isBlocked = await _db.KeyExistsAsync(blockedKey);

				var blockedVal = await _db.StringGetAsync(blockedKey);
				if (!double.TryParse(blockedVal, out double blocked)) blocked = 0;

				double credibility = (1 - (blocked / total)) * 100.0;
				var point = new GraphPoint ()
				{
					Total = total,
					Blocked = blocked,
					Credibility = credibility,
					TotalMinutes = totalMinutes,
					IsBlocked = isBlocked,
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
					Credibility = credibility,
					IsBlocked = blocked > 0 // Or however you want to define this
				};

				data.Add(point);
			}

			return data;
		}


	}
}