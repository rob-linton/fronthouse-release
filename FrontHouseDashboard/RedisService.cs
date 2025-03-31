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

		public async Task<Dictionary<DateTime, double>> GetBlockRatesAsync()
		{
			var server = _redis.GetServer(_redis.GetEndPoints()[0]);
			var totalKeys = server.Keys(pattern: $"{_prefix}:req:total:*").ToArray();
			var data = new Dictionary<DateTime, double>();

			foreach (var totalKey in totalKeys)
			{
				// Determine time remaining (TTL) and convert it to the target DateTime (now - ttl)
				var ttl = await _db.KeyTimeToLiveAsync(totalKey);
				if (ttl == null) continue; // Skip keys without expiry

				var timestamp = DateTime.UtcNow.Add(-ttl.Value); // We want to graph from "how old is this data point"
				var totalVal = await _db.StringGetAsync(totalKey);
				if (!double.TryParse(totalVal, out double total) || total <= 0) continue;

				// Get the matching blocked key
				string suffix = totalKey.ToString().Split(':').Last(); // Get the unique suffix
				var blockedKey = $"{_prefix}:req:blocked:{suffix}";

				if (!await _db.KeyExistsAsync(blockedKey)) continue;

				var blockedVal = await _db.StringGetAsync(blockedKey);
				if (!double.TryParse(blockedVal, out double blocked)) continue;

				data[timestamp] = (blocked / total) * 100.0;
			}

			return data;
		}

	}
}