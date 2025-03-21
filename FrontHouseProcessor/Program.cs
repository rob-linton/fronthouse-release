using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using StackExchange.Redis;
using Amazon.Kinesis;
using Amazon.Kinesis.Model;
using Amazon.Runtime; // For AWS credentials
using DotNetEnv; // Install DotNetEnv via NuGet

namespace KinesisRedisLookupApp
{
	class Program
	{
		// Loads the lookup table from Redis (stored as a set) into a local HashSet.
		private static async Task<HashSet<string>> LoadLookupTableAsync(IDatabase redisDb, string redisKey)
		{
			var members = await redisDb.SetMembersAsync(redisKey);
			var set = new HashSet<string>();
			foreach (var member in members)
			{
				set.Add(member.ToString());
			}
			return set;
		}

		// Subscribe to Redis Pub/Sub channel to refresh the local lookup table when an update occurs.
		private static void SubscribeForUpdates(IConnectionMultiplexer redis, HashSet<string> localLookupTable, string redisKey)
		{
			var subscriber = redis.GetSubscriber();
			subscriber.Subscribe("lookupUpdates", async (channel, message) =>
			{
				Console.WriteLine("Lookup table update received, reloading local copy...");
				var newTable = await LoadLookupTableAsync(redis.GetDatabase(), redisKey);
				lock (localLookupTable)
				{
					localLookupTable.Clear();
					foreach (var record in newTable)
					{
						localLookupTable.Add(record);
					}
				}
			});
		}

		// Process a single Kinesis record.
		private static async Task ProcessRecordAsync(string record, HashSet<string> localLookupTable, IDatabase redisDb, string redisKey)
		{
			lock (localLookupTable)
			{
				if (localLookupTable.Contains(record))
				{
					Console.WriteLine($"Record '{record}' exists locally. Discarding.");
					return;
				}
			}

			// Atomically add to the Redis lookup set.
			bool added = await redisDb.SetAddAsync(redisKey, record);
			if (added)
			{
				Console.WriteLine($"Record '{record}' added to Redis lookup table.");
				lock (localLookupTable)
				{
					localLookupTable.Add(record);
				}
				// Publish an update so that all clients reload their lookup table.
				await redisDb.Multiplexer.GetSubscriber().PublishAsync("lookupUpdates", "update");
			}
			else
			{
				Console.WriteLine($"Record '{record}' already exists in Redis. Discarding.");
			}
		}

		// Process a single shard from Kinesis.
		private static async Task ProcessShardAsync(
			string shardId,
			string shardIterator,
			HashSet<string> localLookupTable,
			IDatabase redisDb,
			string redisLookupKey,
			AmazonKinesisClient kinesisClient,
			string instanceId)
		{
			// Create a Redis key to claim the shard.
			string processingKey = $"processingShard:{shardId}";
			Console.WriteLine($"Instance {instanceId} processing shard {shardId}.");

			while (true)
			{
				// Refresh the shard claim's TTL (heartbeat) regardless of whether records are read.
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
					// Assume record data is UTF8-encoded text.
					string data = Encoding.UTF8.GetString(record.Data.ToArray());
					string sequenceNumber = record.SequenceNumber;
					Console.WriteLine($"Read record {shardId}:{sequenceNumber}");

					await ProcessRecordAsync(data, localLookupTable, redisDb, redisLookupKey);
					// Refresh TTL after processing each record.
					await redisDb.KeyExpireAsync(processingKey, TimeSpan.FromMinutes(1));
				}

				// Update the shard iterator for the next batch.
				shardIterator = response.NextShardIterator;
				await Task.Delay(1000);
			}
		}

		static async Task Main(string[] args)
		{
			// Load environment variables from .env file.
			Env.Load();

			// Read configuration variables from environment.
			string redisConnection = Environment.GetEnvironmentVariable("REDIS_CONNECTION") ?? "localhost:6379";
			string redisLookupKey = Environment.GetEnvironmentVariable("REDIS_LOOKUP_KEY") ?? "lookupSet";
			string kinesisStream = Environment.GetEnvironmentVariable("KINESIS_STREAM") ?? "YourKinesisStreamName";
			string awsRegion = Environment.GetEnvironmentVariable("AWS_REGION") ?? "us-east-1";

			string maxShards = Environment.GetEnvironmentVariable("MAX_SHARDS_TO_PROCESS") ?? "50";
			int maxShardsToProcess = 50;
			try
			{
				maxShardsToProcess = int.Parse(maxShards);
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Invalid value for MAX_SHARDS_TO_PROCESS: {ex.Message}");
				return;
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
			var options = new ConfigurationOptions
			{
				EndPoints = { redisConnection },
#if DEBUG
				Ssl = false
#else
				Ssl = true
#endif
			};


			// Connect to Redis.
			var redis = ConnectionMultiplexer.Connect(options);
			var redisDb = redis.GetDatabase();

			// Load the initial lookup table from Redis into local memory.
			var localLookupTable = await LoadLookupTableAsync(redisDb, redisLookupKey);
			Console.WriteLine("Local lookup table loaded.");

			// Subscribe to lookup table update notifications.
			SubscribeForUpdates(redis, localLookupTable, redisLookupKey);

			// Configure AWS Kinesis client configuration using the region.
			var kinesisConfig = new AmazonKinesisConfig
			{
				RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(awsRegion)
			};

			// Create AWS credentials.
			var awsCredentials = new BasicAWSCredentials(awsAccessKey, awsSecretKey);

			using (var kinesisClient = new AmazonKinesisClient(awsCredentials, kinesisConfig))
			{
				// Get the list of shards in the stream.
				var describeStreamResponse = await kinesisClient.DescribeStreamAsync(new DescribeStreamRequest { StreamName = kinesisStream });
				var shardTasks = new List<Task>();

				int i = 0;
				foreach (var shard in describeStreamResponse.StreamDescription.Shards)
				{
					string processingKey = $"processingShard:{shard.ShardId}";
					// Attempt to claim the shard; set a 1‑minute expiration.
					bool claimed = await redisDb.StringSetAsync(processingKey, instanceId, TimeSpan.FromMinutes(1), when: When.NotExists);
					if (!claimed)
					{
						Console.WriteLine($"Shard {shard.ShardId} is already being processed by another instance. Skipping.");
						continue;
					}

					// Get the shard iterator for the claimed shard.
					var iteratorRequest = new GetShardIteratorRequest
					{
						StreamName = kinesisStream,
						ShardId = shard.ShardId,
						ShardIteratorType = ShardIteratorType.LATEST
					};
					var iteratorResponse = await kinesisClient.GetShardIteratorAsync(iteratorRequest);
					string shardIterator = iteratorResponse.ShardIterator;

					// Start processing the shard.
					shardTasks.Add(ProcessShardAsync(shard.ShardId, shardIterator, localLookupTable, redisDb, redisLookupKey, kinesisClient, instanceId));

					if (++i >= maxShardsToProcess)
					{
						Console.WriteLine($"Maximum number of shards to process ({maxShardsToProcess}) reached.");
						break;
					}
					i++;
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
