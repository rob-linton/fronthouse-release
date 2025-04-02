#pragma warning disable CS8600, CS8604

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using StackExchange.Redis;
using Amazon.Kinesis;
using Amazon.Kinesis.Model;
using Amazon.Runtime;
using DotNetEnv;

namespace KinesisRedisLookupApp
{
	class LookupTableConfig
	{
		public required string JsonKey { get; set; }
		public required string RedisKey { get; set; }
		public HashSet<string> LocalSet { get; set; } = new HashSet<string>();
	}


	class Program
	{
		const string ACTIVE_SHARDS_KEY = "activeShards";
		private static int REDISTRIBUTION_INTERVAL_SECONDS = 30;
		private static int ShardTimeoutSeconds = 60;
		private static int STATUS_LOG_INTERVAL_SECONDS = 60;

		private static async Task LoadLookupTableAsync(IDatabase redisDb, LookupTableConfig config)
		{
			var members = await redisDb.SetMembersAsync(config.RedisKey);
			config.LocalSet.Clear();
			foreach (var member in members)
			{
				config.LocalSet.Add(member.ToString());
			}
		}

		private static async Task LoadAllLookupTablesAsync(IDatabase redisDb, List<LookupTableConfig> lookupConfigs)
		{
			foreach (var config in lookupConfigs)
			{
				await LoadLookupTableAsync(redisDb, config);
			}
		}

		private static void SubscribeForUpdates(IConnectionMultiplexer redis, List<LookupTableConfig> lookupConfigs)
		{
			var subscriber = redis.GetSubscriber();
			subscriber.Subscribe(RedisChannel.Literal("lookupUpdates"), async (_, _) =>
			{
				Console.WriteLine("Lookup table update received, reloading local copies...");
				await LoadAllLookupTablesAsync(redis.GetDatabase(), lookupConfigs);
			});
		}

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
						string? value = propValue.GetString();
						if (string.IsNullOrWhiteSpace(value)) continue;

						bool isNewValue;
						lock (config.LocalSet)
							isNewValue = !config.LocalSet.Contains(value);

						if (isNewValue)
						{
							bool added = await redisDb.SetAddAsync(config.RedisKey, value);
							if (added)
							{
								Console.WriteLine($"[{config.JsonKey}] New value: {value}");
								lock (config.LocalSet)
									config.LocalSet.Add(value);
								await redisDb.Multiplexer.GetSubscriber().PublishAsync(RedisChannel.Literal("lookupUpdates"), "update");
							}
						}
					}
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine($"[JSON Error] {ex.Message}");
			}
		}

		private static async Task ProcessShardAsync(
			string shardId,
			string shardIterator,
			List<LookupTableConfig> lookupConfigs,
			IDatabase redisDb,
			AmazonKinesisClient kinesisClient,
			string instanceId)
		{
			string processingKey = $"processingShard:{shardId}";
			await redisDb.SortedSetAddAsync(ACTIVE_SHARDS_KEY, $"{instanceId}:{shardId}", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			await redisDb.KeyDeleteAsync(ACTIVE_SHARDS_KEY + ":SET");
			Console.WriteLine($"Instance {instanceId} processing shard {shardId}");

			while (true)
			{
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
					Console.WriteLine($"[Shard {shardId}] Error: {ex.Message}");
					await Task.Delay(1000);
					continue;
				}

				foreach (var record in response.Records)
				{
					string data = Encoding.UTF8.GetString(record.Data.ToArray());
					await ProcessJsonRecordAsync(data, lookupConfigs, redisDb);
					await redisDb.KeyExpireAsync(processingKey, TimeSpan.FromMinutes(1));
				}

				shardIterator = response.NextShardIterator;
				await Task.Delay(1000);
			}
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
					// Handle legacy format (direct endpoint)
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

		static async Task Main(string[] args)
		{
			Env.Load();

			string timeoutEnv = Environment.GetEnvironmentVariable("SHARD_TIMEOUT_SECONDS");
			if (int.TryParse(timeoutEnv, out int parsedTimeout))
			{
				ShardTimeoutSeconds = parsedTimeout;
			}

			string redistributionEnv = Environment.GetEnvironmentVariable("REDISTRIBUTION_INTERVAL_SECONDS");
			if (int.TryParse(redistributionEnv, out int parsedRedistrib))
			{
				REDISTRIBUTION_INTERVAL_SECONDS = parsedRedistrib;
			}

			string statusIntervalEnv = Environment.GetEnvironmentVariable("STATUS_LOG_INTERVAL_SECONDS");
			if (int.TryParse(statusIntervalEnv, out int parsedStatus))
			{
				STATUS_LOG_INTERVAL_SECONDS = parsedStatus;
			}

			string redisConnection = Environment.GetEnvironmentVariable("REDIS_CONNECTION")
				?? throw new InvalidOperationException("REDIS_CONNECTION not set");
			Console.WriteLine($"Using Redis connection: {redisConnection}");

			string kinesisStream = Environment.GetEnvironmentVariable("KINESIS_STREAM")
				?? throw new InvalidOperationException("KINESIS_STREAM not set");
			Console.WriteLine($"Using Kinesis stream: {kinesisStream}");

			string awsRegion = Environment.GetEnvironmentVariable("AWS_REGION") ?? "us-east-1";
			Console.WriteLine($"Using AWS region: {awsRegion}");

			string lookupTablesConfig = Environment.GetEnvironmentVariable("LOOKUP_TABLES") ?? "url:lookupUrls,source_ip:lookupIps";
			Console.WriteLine($"Lookup tables: {lookupTablesConfig}");

			string maxShardsStr = Environment.GetEnvironmentVariable("MAX_SHARDS");

			int maxShards = int.TryParse(maxShardsStr, out var parsed) ? parsed : int.MaxValue;

			var lookupConfigs = new List<LookupTableConfig>();
			foreach (var pair in lookupTablesConfig.Split(',', StringSplitOptions.RemoveEmptyEntries))
			{
				var keyValue = pair.Split(':');
				if (keyValue.Length == 2)
				{
					lookupConfigs.Add(new LookupTableConfig
					{
						JsonKey = keyValue[0].Trim(),
						RedisKey = keyValue[1].Trim()
					});
				}
			}

			string awsAccessKey = Environment.GetEnvironmentVariable("AWS_ACCESS_KEY_ID")
				?? throw new InvalidOperationException("AWS_ACCESS_KEY_ID not set");
			string awsSecretKey = Environment.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY")
				?? throw new InvalidOperationException("AWS_SECRET_ACCESS_KEY not set");

			string instanceId = Guid.NewGuid().ToString();

			var options = ParseConnectionString(redisConnection);
			var redis = ConnectionMultiplexer.Connect(options);
			var redisDb = redis.GetDatabase();


			await LoadAllLookupTablesAsync(redisDb, lookupConfigs);
			Console.WriteLine("Lookup tables loaded.");
			SubscribeForUpdates(redis, lookupConfigs);

			var kinesisClient = new AmazonKinesisClient(new BasicAWSCredentials(awsAccessKey, awsSecretKey), new AmazonKinesisConfig
			{
				RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(awsRegion)
			});

			var describeResponse = await kinesisClient.DescribeStreamAsync(new DescribeStreamRequest { StreamName = kinesisStream });
			var shardTasks = new List<Task>();
			int shardsClaimed = 0;

			foreach (var shard in describeResponse.StreamDescription.Shards)
			{
				if (shardsClaimed >= maxShards) break;

				string processingKey = $"processingShard:{shard.ShardId}";
				bool claimed = await redisDb.StringSetAsync(processingKey, instanceId, TimeSpan.FromMinutes(1), When.NotExists);
				if (!claimed) continue;

				await redisDb.SortedSetAddAsync(ACTIVE_SHARDS_KEY, $"{instanceId}:{shard.ShardId}", DateTimeOffset.UtcNow.ToUnixTimeSeconds());

				var iteratorResponse = await kinesisClient.GetShardIteratorAsync(new GetShardIteratorRequest
				{
					StreamName = kinesisStream,
					ShardId = shard.ShardId,
					ShardIteratorType = ShardIteratorType.LATEST
				});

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

			// Dynamic redistribution
			_ = Task.Run(async () =>
			{
				while (true)
				{
					try
					{
						// Cleanup expired shard entries (older than 60s)
						var cutoff = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ShardTimeoutSeconds;
						await redisDb.SortedSetRemoveRangeByScoreAsync(ACTIVE_SHARDS_KEY, double.NegativeInfinity, cutoff);

						var response = await kinesisClient.DescribeStreamAsync(new DescribeStreamRequest { StreamName = kinesisStream });
						foreach (var shard in response.StreamDescription.Shards)
						{
							string key = $"processingShard:{shard.ShardId}";
							bool exists = await redisDb.KeyExistsAsync(key);
							if (!exists)
							{
								bool claimed = await redisDb.StringSetAsync(key, instanceId, TimeSpan.FromMinutes(1), When.NotExists);
								if (claimed)
								{
									await redisDb.SortedSetAddAsync(ACTIVE_SHARDS_KEY, $"{instanceId}:{shard.ShardId}", DateTimeOffset.UtcNow.ToUnixTimeSeconds());

									var iteratorResponse = await kinesisClient.GetShardIteratorAsync(new GetShardIteratorRequest
									{
										StreamName = kinesisStream,
										ShardId = shard.ShardId,
										ShardIteratorType = ShardIteratorType.LATEST
									});
									string shardIterator = iteratorResponse.ShardIterator;

									Console.WriteLine($"[Dynamic] Claimed shard {shard.ShardId}");
									_ = ProcessShardAsync(shard.ShardId, shardIterator, lookupConfigs, redisDb, kinesisClient, instanceId);
								}
							}
						}
					}
					catch (Exception ex)
					{
						Console.WriteLine($"[Redistribution] Error: {ex.Message}");
					}

					await Task.Delay(TimeSpan.FromSeconds(REDISTRIBUTION_INTERVAL_SECONDS));
				}
			});

			// Health/status logging
			_ = Task.Run(async () =>
			{
				while (true)
				{
					try
					{
						var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
						var allActive = await redisDb.SortedSetRangeByScoreAsync(ACTIVE_SHARDS_KEY, now - ShardTimeoutSeconds, now);
						var localShards = new List<string>();

						foreach (var entry in allActive)
						{
							if (entry.ToString().StartsWith($"{instanceId}:"))
							{
								localShards.Add(entry);
							}
						}

						Console.WriteLine("------ INSTANCE STATUS ------");
						Console.WriteLine($"This instance: {localShards.Count} shard(s)");
						foreach (var shard in localShards)
							Console.WriteLine($" - {shard}");
						Console.WriteLine($"Total active shards: {allActive.Length}");
						Console.WriteLine("------------------------------");
					}
					catch (Exception ex)
					{
						Console.WriteLine($"[Status Logger] Error: {ex.Message}");
					}

					await Task.Delay(TimeSpan.FromSeconds(STATUS_LOG_INTERVAL_SECONDS));
				}
			});

			if (shardTasks.Count > 0)
			{
				await Task.WhenAll(shardTasks);
			}
			else
			{
				Console.WriteLine("No shards available to claim. Waiting for redistribution thread to assign shards...");
				await Task.Delay(-1); // Keep process alive indefinitely
			}
		}
	}
}
