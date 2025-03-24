using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using StackExchange.Redis;
using Amazon.Kinesis;
using Amazon.Kinesis.Model;
using Amazon.Runtime;
using DotNetEnv; // Install DotNetEnv via NuGet

namespace KinesisRedisLookupApp
{



	// Represents the configuration for a lookup table.
	class LookupTableConfig
	{
		// The key in the JSON record to inspect.
		public string JsonKey { get; set; }
		// The Redis set key that stores values for this lookup.
		public string RedisKey { get; set; }
		// The local in-memory cache for quick lookups.
		public HashSet<string> LocalSet { get; set; } = new HashSet<string>();
	}

	class Program
	{
		// Loads one lookup table from Redis into the provided LookupTableConfig.
		private static async Task LoadLookupTableAsync(IDatabase redisDb, LookupTableConfig config)
		{
			var members = await redisDb.SetMembersAsync(config.RedisKey);
			config.LocalSet.Clear();
			foreach (var member in members)
			{
				config.LocalSet.Add(member.ToString());
			}
		}

		// Loads all lookup tables defined in the configuration.
		private static async Task LoadAllLookupTablesAsync(IDatabase redisDb, List<LookupTableConfig> lookupConfigs)
		{
			foreach (var config in lookupConfigs)
			{
				await LoadLookupTableAsync(redisDb, config);
			}
		}

		// Subscribes to the "lookupUpdates" channel and reloads all lookup tables on update.
		private static void SubscribeForUpdates(IConnectionMultiplexer redis, List<LookupTableConfig> lookupConfigs)
		{
			var subscriber = redis.GetSubscriber();
			subscriber.Subscribe("lookupUpdates", async (channel, message) =>
			{
				Console.WriteLine("Lookup table update received, reloading local copies...");
				var redisDb = redis.GetDatabase();
				await LoadAllLookupTablesAsync(redisDb, lookupConfigs);
			});
		}

		// Processes a JSON record from Kinesis.
		// For each configured lookup table, if the JSON contains the key and the value is new,
		// the value is added to the corresponding Redis set and local cache.
		private static async Task ProcessJsonRecordAsync(
			string record,
			List<LookupTableConfig> lookupConfigs,
			IDatabase redisDb)
		{
			try
			{
				using var jsonDoc = JsonDocument.Parse(record);
				var root = jsonDoc.RootElement;

				foreach (var config in lookupConfigs)
				{
					if (root.TryGetProperty(config.JsonKey, out JsonElement propValue))
					{
						string value = propValue.GetString();
						bool isNewValue = false;
						lock (config.LocalSet)
						{
							if (!config.LocalSet.Contains(value))
							{
								isNewValue = true;
							}
						}
						if (isNewValue)
						{
							bool added = await redisDb.SetAddAsync(config.RedisKey, value);
							if (added)
							{
								Console.WriteLine($"Value '{value}' for JSON key '{config.JsonKey}' added to Redis set '{config.RedisKey}'.");
								lock (config.LocalSet)
								{
									config.LocalSet.Add(value);
								}
								await redisDb.Multiplexer.GetSubscriber().PublishAsync("lookupUpdates", "update");
							}
							else
							{
								Console.WriteLine($"Value '{value}' for JSON key '{config.JsonKey}' already exists in Redis set '{config.RedisKey}'.");
							}
						}
					}
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Error processing JSON record: {ex.Message}");
			}
		}

		// Processes a single shard from Kinesis.
		private static async Task ProcessShardAsync(
			string shardId,
			string shardIterator,
			List<LookupTableConfig> lookupConfigs,
			IDatabase redisDb,
			AmazonKinesisClient kinesisClient,
			string instanceId)
		{
			// Create a Redis key to claim this shard.
			string processingKey = $"processingShard:{shardId}";
			Console.WriteLine($"Instance {instanceId} processing shard {shardId}.");

			while (true)
			{
				// Refresh the shard claim's TTL (heartbeat).
				await redisDb.KeyExpireAsync(processingKey, TimeSpan.FromMinutes(1));

				var getRecordsRequest = new GetRecordsRequest
				{
					ShardIterator = shardIterator,
					Limit = 10
				};

				GetRecordsResponse response;
				try
				{
					response = await kinesisClient.GetRecordsAsync(getRecordsRequest);
				}
				catch (Exception ex)
				{
					Console.WriteLine($"Error reading from shard {shardId}: {ex.Message}");
					await Task.Delay(1000);
					continue;
				}

				foreach (var record in response.Records)
				{
					// Assume record data is UTF8-encoded JSON.
					string data = Encoding.UTF8.GetString(record.Data.ToArray());
					await ProcessJsonRecordAsync(data, lookupConfigs, redisDb);
					// Refresh TTL after processing each record.
					await redisDb.KeyExpireAsync(processingKey, TimeSpan.FromMinutes(1));
				}

				shardIterator = response.NextShardIterator;
				await Task.Delay(1000);
			}
		}

		static async Task Main(string[] args)
		{
			// Load environment variables from .env file.
			Env.Load();

			// Read configuration variables.
			string redisConnection = Environment.GetEnvironmentVariable("REDIS_CONNECTION") ?? "localhost:6379";
			string kinesisStream = Environment.GetEnvironmentVariable("KINESIS_STREAM") ?? "YourKinesisStreamName";
			string awsRegion = Environment.GetEnvironmentVariable("AWS_REGION") ?? "us-east-1";
			// LOOKUP_TABLES is a comma-separated list of JSON key and Redis set key pairs (e.g.: "url:lookupUrls,source_ip:lookupIps").
			string lookupTablesConfig = Environment.GetEnvironmentVariable("LOOKUP_TABLES") ?? "url:lookupUrls,source_ip:lookupIps";

			// Read the maximum number of shards to process by this instance.
			string maxShardsStr = Environment.GetEnvironmentVariable("MAX_SHARDS");
			int maxShards = int.MaxValue;
			if (!string.IsNullOrEmpty(maxShardsStr) && int.TryParse(maxShardsStr, out int parsedMax))
			{
				maxShards = parsedMax;
			}

			// Parse the lookup tables configuration.
			var lookupConfigs = new List<LookupTableConfig>();
			var pairs = lookupTablesConfig.Split(',', StringSplitOptions.RemoveEmptyEntries);
			foreach (var pair in pairs)
			{
				var keyValue = pair.Split(':', StringSplitOptions.RemoveEmptyEntries);
				if (keyValue.Length == 2)
				{
					lookupConfigs.Add(new LookupTableConfig
					{
						JsonKey = keyValue[0].Trim(),
						RedisKey = keyValue[1].Trim()
					});
				}
				else
				{
					Console.WriteLine($"Invalid lookup table configuration entry: {pair}");
				}
			}

			// AWS Credentials from environment.
			string awsAccessKey = Environment.GetEnvironmentVariable("AWS_ACCESS_KEY_ID");
			string awsSecretKey = Environment.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY");
			if (string.IsNullOrEmpty(awsAccessKey) || string.IsNullOrEmpty(awsSecretKey))
			{
				Console.WriteLine("AWS credentials not provided in the environment.");
				return;
			}

			// Create a unique identifier for this instance.
			string instanceId = Guid.NewGuid().ToString();

			// Connect to Redis.
			var redis = ConnectionMultiplexer.Connect(redisConnection);
			var redisDb = redis.GetDatabase();

			// Load all lookup tables from Redis into local memory.
			await LoadAllLookupTablesAsync(redisDb, lookupConfigs);
			Console.WriteLine("Local lookup tables loaded.");

			// Subscribe for lookup table update notifications.
			SubscribeForUpdates(redis, lookupConfigs);

			// Configure AWS Kinesis client.
			var kinesisConfig = new AmazonKinesisConfig
			{
				RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(awsRegion)
			};
			var awsCredentials = new BasicAWSCredentials(awsAccessKey, awsSecretKey);

			using (var kinesisClient = new AmazonKinesisClient(awsCredentials, kinesisConfig))
			{
				// Describe the Kinesis stream to get shard information.
				var describeStreamResponse = await kinesisClient.DescribeStreamAsync(
					new DescribeStreamRequest { StreamName = kinesisStream });
				var shardTasks = new List<Task>();

				int shardsClaimed = 0;
				foreach (var shard in describeStreamResponse.StreamDescription.Shards)
				{
					if (shardsClaimed >= maxShards)
					{
						Console.WriteLine($"Maximum number of shards ({maxShards}) reached for this instance. Skipping remaining shards.");
						break;
					}

					string processingKey = $"processingShard:{shard.ShardId}";
					// Claim the shard with a 1‑minute expiration.
					bool claimed = await redisDb.StringSetAsync(processingKey, instanceId, TimeSpan.FromMinutes(1), when: When.NotExists);
					if (!claimed)
					{
						Console.WriteLine($"Shard {shard.ShardId} is already being processed by another instance. Skipping.");
						continue;
					}

					var iteratorRequest = new GetShardIteratorRequest
					{
						StreamName = kinesisStream,
						ShardId = shard.ShardId,
						ShardIteratorType = ShardIteratorType.LATEST
					};
					var iteratorResponse = await kinesisClient.GetShardIteratorAsync(iteratorRequest);
					string shardIterator = iteratorResponse.ShardIterator;

					shardTasks.Add(ProcessShardAsync(
						shard.ShardId,
						shardIterator,
						lookupConfigs,
						redisDb,
						kinesisClient,
						instanceId));
					shardsClaimed++;
				}

				if (shardTasks.Count > 0)
				{
					await Task.WhenAll(shardTasks);
				}
				else
				{
					Console.WriteLine("No shards available for processing.");
				}
			}
		}
	}
}
