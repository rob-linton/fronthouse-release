using DotNetEnv;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
using Newtonsoft.Json;
using System.Linq;
using FrontHouse;
using Amazon.S3;
using Amazon.Extensions.NETCore.Setup;
using FrontHouse.Common;
using System.Net.Http;
using Newtonsoft.Json.Linq;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;

// Print startup banner
Console.WriteLine(@"
╔═══════════════════════════════════════════╗
║           FrontHouse API Server           ║
║              Starting up...               ║
╚═══════════════════════════════════════════╝
");

// Load .env variables
Console.WriteLine("📝 Loading environment variables...");
Env.Load();

var builder = WebApplication.CreateBuilder(args);

// Register Redis with custom connection options
Console.WriteLine("🔌 Configuring Redis connection...");
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
	RedisConnectionFactory.GetFromEnvironment("REDIS_CONNECTION"));

// Register Amazon S3 client
Console.WriteLine("📦 Configuring Amazon S3 client...");
Console.WriteLine("📦 Configuring Amazon S3 client with custom credentials...");

builder.Services.AddSingleton<IAmazonS3>(_ =>
{
	var accessKey = Environment.GetEnvironmentVariable("GIT_AWS_ACCESS_KEY_ID");
	var secretKey = Environment.GetEnvironmentVariable("GIT_AWS_SECRET_ACCESS_KEY");
	var region = Environment.GetEnvironmentVariable("GIT_AWS_REGION");

	if (string.IsNullOrWhiteSpace(accessKey) || string.IsNullOrWhiteSpace(secretKey) || string.IsNullOrWhiteSpace(region))
	{
		throw new InvalidOperationException("Missing AWS credentials or region in environment variables.");
	}

	var credentials = new Amazon.Runtime.BasicAWSCredentials(accessKey, secretKey);
	var regionEndpoint = Amazon.RegionEndpoint.GetBySystemName(region);

	return new AmazonS3Client(credentials, regionEndpoint);
});

// Register Amazon Bedrock client
Console.WriteLine("🤖 Configuring Amazon Bedrock client with custom credentials...");
builder.Services.AddSingleton<Amazon.BedrockRuntime.IAmazonBedrockRuntime>(_ =>
{
	var accessKey = Environment.GetEnvironmentVariable("GIT_AWS_ACCESS_KEY_ID");
	var secretKey = Environment.GetEnvironmentVariable("GIT_AWS_SECRET_ACCESS_KEY");
	var region = Environment.GetEnvironmentVariable("GIT_AWS_REGION");

	if (string.IsNullOrWhiteSpace(accessKey) || string.IsNullOrWhiteSpace(secretKey) || string.IsNullOrWhiteSpace(region))
	{
		throw new InvalidOperationException("Missing AWS credentials or region in environment variables.");
	}

	var credentials = new Amazon.Runtime.BasicAWSCredentials(accessKey, secretKey);
	var regionEndpoint = Amazon.RegionEndpoint.GetBySystemName(region);

	return new Amazon.BedrockRuntime.AmazonBedrockRuntimeClient(credentials, regionEndpoint);
});

// Register HttpClient for Slack and Bedrock calls
builder.Services.AddHttpClient();

var app = builder.Build();

// Print listening information
var urls = app.Urls.ToList();
if (urls.Any())
{
	Console.WriteLine("\n🚀 Server is listening on:");
	foreach (var url in urls)
	{
		Console.WriteLine($"   {url}");
	}
}
else
{
	Console.WriteLine("\n🚀 Server is starting...");
}

Console.WriteLine("✨ FrontHouse API is ready to accept requests\n");

// Middleware for S3 token auth + Redis logging
app.Use(async (context, next) =>
{
	if (context.Request.Path.StartsWithSegments("/ping"))
	{
		await next();
		return;
	}

	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	
	
	// ----------------------------------------------------------------------------
	
	
	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
	// ----------------------------------------------------------------------------



	var db = redis.GetDatabase();

	var authResult = await AuthHelper.ValidateApiRequest(context, s3);
	if (!authResult.IsValid)
	{
		context.Response.StatusCode = authResult.ErrorMessage!.Contains("Rate limit") ? 429 : 403;
		await context.Response.WriteAsync(authResult.ErrorMessage!);
		return;
	}

	var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
	var logEntry = new
	{
		Time = DateTime.UtcNow,
		IP = ip,
		Token = authResult.Token,
		Path = context.Request.Path,
		Method = context.Request.Method
	};

	await db.ListLeftPushAsync("requestLogs", JsonConvert.SerializeObject(logEntry));
	await db.ListTrimAsync("requestLogs", 0, 999);

	await next();
});

// Config API
app.MapMethods("/config/{key}", new[] { "GET", "POST" }, async (HttpContext context, string key) =>
{
	if (!context.Request.Headers.TryGetValue("X-API-Key", out var apiKey) || apiKey != key)
	{
		if (!AuthHelper.IsAdmin(context))
		{
			context.Response.StatusCode = 403;
			await context.Response.WriteAsync("Admin token required.");
			return;
		}
	}

	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();

	var bucketName = Environment.GetEnvironmentVariable("GIT_MAIN_BUCKET_NAME") ?? "front-house-api";
	var objectKey = $"{key}/config.json";

	if (context.Request.Method == "GET")
	{
		try
		{
			var response = await s3.GetObjectAsync(new Amazon.S3.Model.GetObjectRequest
			{
				BucketName = bucketName,
				Key = objectKey
			});

			using var reader = new StreamReader(response.ResponseStream);
			var contents = await reader.ReadToEndAsync();

			context.Response.ContentType = "application/json";
			await context.Response.WriteAsync(contents);
		}
		catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
		{
			context.Response.StatusCode = 404;
			await context.Response.WriteAsync("Config not found.");
		}
		catch (Exception ex)
		{
			context.Response.StatusCode = 500;
			await context.Response.WriteAsync($"Error loading config: {ex.Message}");
		}
	}
	else if (context.Request.Method == "POST")
	{
		if (!AuthHelper.IsAdmin(context))
		{
			context.Response.StatusCode = 403;
			await context.Response.WriteAsync("Admin token required to update config.");
			return;
		}

		var body = await new StreamReader(context.Request.Body).ReadToEndAsync();
		try
		{
			await s3.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest
			{
				BucketName = bucketName,
				Key = objectKey,
				ContentBody = body
			});

			await context.Response.WriteAsync("Config updated.");
		}
		catch (Exception ex)
		{
			context.Response.StatusCode = 500;
			await context.Response.WriteAsync($"Error writing config: {ex.Message}");
		}
	}
});


// Admin Token Management 
app.MapMethods("/admin/token/{key}", new[] { "GET", "POST", "DELETE" }, async (HttpContext context, string key) =>
{
	if (!context.Request.Headers.TryGetValue("X-API-Key", out var apiKey) || apiKey != key)
	{
		if (!AuthHelper.IsAdmin(context))
		{
			context.Response.StatusCode = 403;
			await context.Response.WriteAsync("Admin token required.");
			return;
		}
	}

	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
	var bucketName = Environment.GetEnvironmentVariable("GIT_MAIN_BUCKET_NAME") ?? "front-house-api";
	var objectKey = $"{key}/token.txt";

	if (context.Request.Method == "GET")
	{
		try
		{
			var response = await s3.GetObjectAsync(new Amazon.S3.Model.GetObjectRequest
			{
				BucketName = bucketName,
				Key = objectKey
			});

			using var reader = new StreamReader(response.ResponseStream);
			var token = await reader.ReadToEndAsync();

			context.Response.ContentType = "text/plain";
			await context.Response.WriteAsync(token);
		}
		catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
		{
			context.Response.StatusCode = 404;
			await context.Response.WriteAsync("Token not found.");
		}
		catch (Exception ex)
		{
			context.Response.StatusCode = 500;
			await context.Response.WriteAsync($"Error loading token: {ex.Message}");
		}
	}
	else if (context.Request.Method == "POST")
	{
		var token = await new StreamReader(context.Request.Body).ReadToEndAsync();

		try
		{
			var putRequest = new Amazon.S3.Model.PutObjectRequest
			{
				BucketName = bucketName,
				Key = objectKey,
				ContentBody = token
			};

			await s3.PutObjectAsync(putRequest);

			context.Response.StatusCode = 201;
			await context.Response.WriteAsync("Token updated.");
		}
		catch (Exception ex)
		{
			context.Response.StatusCode = 500;
			await context.Response.WriteAsync($"Error updating token: {ex.Message}");
		}
	}
	else if (context.Request.Method == "DELETE")
	{
		try
		{
			await s3.DeleteObjectAsync(new Amazon.S3.Model.DeleteObjectRequest
			{
				BucketName = bucketName,
				Key = objectKey
			});

			await context.Response.WriteAsync("Token deleted.");
		}
		catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
		{
			context.Response.StatusCode = 404;
			await context.Response.WriteAsync("Token not found.");
		}
		catch (Exception ex)
		{
			context.Response.StatusCode = 500;
			await context.Response.WriteAsync($"Error deleting token: {ex.Message}");
		}
	}
});


app.MapGet("/lookup/ips", async (HttpContext context) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();
	var members = await db.SetMembersAsync("lookupIps");
	var result = members.Select(m => m.ToString()).ToList();
	var json = JsonConvert.SerializeObject(result, Formatting.Indented);

	context.Response.ContentType = "application/json";
	await context.Response.WriteAsync(json);
});

app.MapGet("/lookup/urls", async (HttpContext context) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();
	var members = await db.SetMembersAsync("lookupUrls");
	var result = members.Select(m => m.ToString()).ToList();
	var json = JsonConvert.SerializeObject(result, Formatting.Indented);

	context.Response.ContentType = "application/json";
	await context.Response.WriteAsync(json);
});

app.MapGet("/ping", async (HttpContext context) =>
{
	var response = new
	{
		ping = "pong",
		redis = "FAIL"  // Default to FAIL
	};

	try
	{
		var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
		IDatabase db;

		try
		{
			db = redis.GetDatabase();
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Failed to get Redis database: {ex.Message}");
			context.Response.ContentType = "application/json";
			await context.Response.WriteAsync(JsonConvert.SerializeObject(response));
			return;
		}

		try
		{
			await db.PingAsync();
			response = new { ping = "pong", redis = "OK" };
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Failed to ping Redis: {ex.Message}");
		}
	}
	catch (Exception ex)
	{
		Console.WriteLine($"Failed to get Redis multiplexer: {ex.Message}");
	}

	context.Response.ContentType = "application/json";
	await context.Response.WriteAsync(JsonConvert.SerializeObject(response));
});

app.MapGet("/owasp-crs/{key}/files", async (HttpContext context, string key) =>
{
	if (!context.Request.Headers.TryGetValue("X-API-Key", out var apiKey) || apiKey != key)
	{
		context.Response.StatusCode = 403;
		await context.Response.WriteAsync("Invalid or missing API key.");
		return;
	}

	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
	var bucketName = Environment.GetEnvironmentVariable("GIT_MAIN_BUCKET_NAME") ?? "front-house-api";
	var prefix = $"{key}/owasp-crs/";

	try
	{
		var listResponse = await s3.ListObjectsV2Async(new Amazon.S3.Model.ListObjectsV2Request
		{
			BucketName = bucketName,
			Prefix = prefix
		});

		var files = listResponse.S3Objects
			.Where(o => !o.Key.EndsWith("/"))
			.Select(o => o.Key.Substring(prefix.Length))
			.ToList();

		context.Response.ContentType = "application/json";
		await context.Response.WriteAsync(JsonConvert.SerializeObject(files));
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error listing files: {ex.Message}");
	}
});

app.MapGet("/owasp-crs/{key}/files/{**filePath}", async (HttpContext context, string key, string filePath) =>
{
	if (!context.Request.Headers.TryGetValue("X-API-Key", out var apiKey) || apiKey != key)
	{
		context.Response.StatusCode = 403;
		await context.Response.WriteAsync("Invalid or missing API key.");
		return;
	}

	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
	var bucketName = Environment.GetEnvironmentVariable("GIT_MAIN_BUCKET_NAME") ?? "front-house-api";
	var objectKey = $"{key}/owasp-crs/{filePath}";

	try
	{
		var response = await s3.GetObjectAsync(new Amazon.S3.Model.GetObjectRequest
		{
			BucketName = bucketName,
			Key = objectKey
		});

		context.Response.ContentType = "application/octet-stream";
		await response.ResponseStream.CopyToAsync(context.Response.Body);
	}
	catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
	{
		context.Response.StatusCode = 404;
		await context.Response.WriteAsync("File not found.");
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error downloading file: {ex.Message}");
	}
});

app.MapGet("/whitelist/{key}", async (HttpContext context, string key) =>
{
	if (!context.Request.Headers.TryGetValue("X-API-Key", out var apiKey) || apiKey != key)
	{
		context.Response.StatusCode = 403;
		await context.Response.WriteAsync("Invalid or missing API key.");
		return;
	}

	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
	var bucketName = Environment.GetEnvironmentVariable("GIT_MAIN_BUCKET_NAME") ?? "front-house-api";
	var objectKey = $"{key}/whitelist.txt";

	try
	{
		var response = await s3.GetObjectAsync(new Amazon.S3.Model.GetObjectRequest
		{
			BucketName = bucketName,
			Key = objectKey
		});

		using var reader = new StreamReader(response.ResponseStream);
		var contents = await reader.ReadToEndAsync();

		context.Response.ContentType = "text/plain";
		await context.Response.WriteAsync(contents);
	}
	catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
	{
		context.Response.ContentType = "text/plain";
		await context.Response.WriteAsync("");
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error loading whitelist: {ex.Message}");
	}
});

app.MapGet("/blacklist/{key}", async (HttpContext context, string key) =>
{
	if (!context.Request.Headers.TryGetValue("X-API-Key", out var apiKey) || apiKey != key)
	{
		context.Response.StatusCode = 403;
		await context.Response.WriteAsync("Invalid or missing API key.");
		return;
	}

	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
	var bucketName = Environment.GetEnvironmentVariable("GIT_MAIN_BUCKET_NAME") ?? "front-house-api";
	var objectKey = $"{key}/blacklist.txt";

	try
	{
		var response = await s3.GetObjectAsync(new Amazon.S3.Model.GetObjectRequest
		{
			BucketName = bucketName,
			Key = objectKey
		});

		using var reader = new StreamReader(response.ResponseStream);
		var contents = await reader.ReadToEndAsync();

		context.Response.ContentType = "text/plain";
		await context.Response.WriteAsync(contents);
	}
	catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
	{
		context.Response.ContentType = "text/plain";
		await context.Response.WriteAsync("");
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error loading blacklist: {ex.Message}");
	}
});

app.MapPost("/owasp/log/{key}", async (HttpContext context, string key) =>
{
	try
	{
		var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
		var bedrock = context.RequestServices.GetRequiredService<Amazon.BedrockRuntime.IAmazonBedrockRuntime>();
		var httpClientFactory = context.RequestServices.GetRequiredService<IHttpClientFactory>();
		var httpClient = httpClientFactory.CreateClient();
		var authResult = await AuthHelper.ValidateApiRequest(context, s3);
		if (!authResult.IsValid)
		{
			context.Response.StatusCode = 403;
			await context.Response.WriteAsync(authResult.ErrorMessage!);
			return;
		}

		string body;
		using (var reader = new StreamReader(context.Request.Body))
			body = await reader.ReadToEndAsync();

		JObject logJson;
		try { logJson = JObject.Parse(body); }
		catch
		{
			context.Response.StatusCode = 400;
			await context.Response.WriteAsync("Invalid JSON.");
			return;
		}

		// Respond immediately
		context.Response.StatusCode = 202;
		await context.Response.WriteAsync("Log accepted for processing.");

		// Process in background
		_ = Task.Run(async () =>
		{
			try
			{
				// Extract ruleId, uri path, and timestamp
				var ruleId = OwaspLogHelper.ExtractRuleId(logJson);
				var uriPath = OwaspLogHelper.ExtractUriPath(logJson);
				var filename = OwaspLogHelper.ExtractFilename(logJson);
				var lineNumber = OwaspLogHelper.ExtractLineNumber(logJson);

				var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000; // microseconds

				// Save JSON to S3
				var bucketName = Environment.GetEnvironmentVariable("GIT_MAIN_BUCKET_NAME") ?? "front-house-api";
				var s3Folder = $"{key}/owasp/{ruleId}/{uriPath}";
				var s3Key = $"{s3Folder}/{timestamp}.json";
				await s3.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest
				{
					BucketName = bucketName,
					Key = s3Key,
					ContentBody = body
				});

				// Load config.json for Slack webhooks
				var config = await S3ConfigHelper.LoadConfigJson(s3, bucketName, key);
				if (config == null) return;
				var logSlackWebhook = S3ConfigHelper.GetSlackWebhook(config, "Logs");
				var aiSlackWebhook = S3ConfigHelper.GetSlackWebhook(config, "Messages");

				// If either webhook is missing or empty, fetch from SlackChannelHelper.GetChannelForTenant
				if (string.IsNullOrWhiteSpace(logSlackWebhook))
				{
					var (logChannelId, _) = await SlackChannelHelper.GetChannelForTenant(s3, bucketName, key, "Logs");
					if (!string.IsNullOrWhiteSpace(logChannelId))
						logSlackWebhook = logChannelId;
				}
				if (string.IsNullOrWhiteSpace(aiSlackWebhook))
				{
					var (messageChannelId, _) = await SlackChannelHelper.GetChannelForTenant(s3, bucketName, key, "Messages");
					if (!string.IsNullOrWhiteSpace(messageChannelId))
						aiSlackWebhook = messageChannelId;
				}

				// Check if this is the first time for this ruleId+uriPath
				var listResp = await s3.ListObjectsV2Async(new Amazon.S3.Model.ListObjectsV2Request
				{
					BucketName = bucketName,
					Prefix = s3Folder + "/"
				});
				bool isFirst = listResp.S3Objects.Count == 1; // Only this file

				// Send log summary to Slack
				var slackBotToken = Environment.GetEnvironmentVariable("SLACK_BOT_TOKEN");
				if (!string.IsNullOrWhiteSpace(logSlackWebhook) && !string.IsNullOrWhiteSpace(slackBotToken))
				{
					var summary = OwaspLogHelper.FormatLogSummary(logJson, key);
					await SlackHelper.SendSlackMessage(httpClient, logSlackWebhook, summary, slackBotToken);
				}

				// If first time, call LLM and send to Slack
				if (isFirst && !string.IsNullOrWhiteSpace(aiSlackWebhook) && !string.IsNullOrWhiteSpace(slackBotToken))
				{
					string prompt = OwaspLogHelper.BuildLLMPrompt(logJson, body);
					string llmResponse = await BedrockHelper.GetLLMResponse(bedrock, prompt);

					string msg = $@"*🚨 AI Analysis for {key} - Rule {ruleId} on {uriPath} 🚨*
*File:* {filename}
*Line:* {lineNumber}

{llmResponse}";
					Console.WriteLine(msg);

					await SlackHelper.SendSlackMessage(httpClient, aiSlackWebhook, msg, slackBotToken);
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine($"[OWASP LOG BACKGROUND ERROR] {ex}");
			}
		});
	}
	catch (Exception ex)
	{
		Console.WriteLine($"[OWASP LOG HANDLER ERROR] {ex}");
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync("Internal server error.");
	}
});

app.MapPost("/slack/send/{key}", async (HttpContext context, string key) =>
{
	try
	{
		// Auth (same as other endpoints)
		if (!context.Request.Headers.TryGetValue("X-API-Key", out var apiKey) || apiKey != key)
		{
			if (!AuthHelper.IsAdmin(context))
			{
				context.Response.StatusCode = 403;
				await context.Response.WriteAsync("Admin token required.");
				return;
			}
		}

		// Parse body
		string body;
		using (var reader = new StreamReader(context.Request.Body))
			body = await reader.ReadToEndAsync();

		dynamic? postData;
		try { postData = JObject.Parse(body); }
		catch
		{
			context.Response.StatusCode = 400;
			await context.Response.WriteAsync("Invalid JSON.");
			return;
		}

		string? msg = postData?.msg;
		string? logType = postData?.log;

		if (string.IsNullOrWhiteSpace(msg) || string.IsNullOrWhiteSpace(logType))
		{
			context.Response.StatusCode = 400;
			await context.Response.WriteAsync("Missing 'msg' or 'log' field.");
			return;
		}

		// Only allow "logs" or "messages"
		logType = logType.ToLowerInvariant();
		if (logType != "logs" && logType != "messages")
		{
			context.Response.StatusCode = 400;
			await context.Response.WriteAsync("Field 'log' must be either 'logs' or 'messages'.");
			return;
		}

		var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
		var httpClientFactory = context.RequestServices.GetRequiredService<IHttpClientFactory>();
		var httpClient = httpClientFactory.CreateClient();

		var bucketName = Environment.GetEnvironmentVariable("GIT_MAIN_BUCKET_NAME") ?? "front-house-api";

		// Load config
		var config = await S3ConfigHelper.LoadConfigJson(s3, bucketName, key);
		string? slackWebhook = null;
		if (config != null)
		{
			slackWebhook = S3ConfigHelper.GetSlackWebhook(config, logType.Equals("logs") ? "Logs" : "Messages");
		}

		// Fallback to SlackChannelHelper if needed
		if (string.IsNullOrWhiteSpace(slackWebhook))
		{
			var (channelId, _) = await SlackChannelHelper.GetChannelForTenant(s3, bucketName, key, logType.Equals("logs") ? "logs" : "messages");
			if (!string.IsNullOrWhiteSpace(channelId))
				slackWebhook = channelId;
		}

		if (string.IsNullOrWhiteSpace(slackWebhook))
		{
			context.Response.StatusCode = 500;
			await context.Response.WriteAsync("No Slack webhook/channel found for this tenant.");
			return;
		}

		var slackBotToken = Environment.GetEnvironmentVariable("SLACK_BOT_TOKEN");
		if (string.IsNullOrWhiteSpace(slackBotToken))
		{
			context.Response.StatusCode = 500;
			await context.Response.WriteAsync("SLACK_BOT_TOKEN is not configured.");
			return;
		}

		
		await SlackHelper.SendSlackMessage(httpClient, slackWebhook, msg, slackBotToken);

		context.Response.StatusCode = 200;
		await context.Response.WriteAsync("Message sent to Slack.");
	}
	catch (Exception ex)
	{
		Console.WriteLine($"[SLACK SEND ERROR] {ex}");
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync("Internal server error.");
	}
});

// Data Storage API
app.MapMethods("/data/{tag}/{key}", new[] { "GET", "POST" }, async (HttpContext context, string tag, string key) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();
	var redisKey = $"{key}:data:{tag}";

	if (context.Request.Method == "GET")
	{
		try
		{
			var value = await db.StringGetAsync(redisKey);
			if (value.IsNullOrEmpty)
			{
				context.Response.StatusCode = 404;
				await context.Response.WriteAsync("Data not found.");
				return;
			}

			context.Response.ContentType = "application/json";
			await context.Response.WriteAsync(value!);
		}
		catch (Exception ex)
		{
			context.Response.StatusCode = 500;
			await context.Response.WriteAsync($"Error retrieving data: {ex.Message}");
		}
	}
	else if (context.Request.Method == "POST")
	{
		try
		{
			string body;
			using (var reader = new StreamReader(context.Request.Body))
				body = await reader.ReadToEndAsync();

			// Validate JSON
			try
			{
				JObject.Parse(body);
			}
			catch
			{
				context.Response.StatusCode = 400;
				await context.Response.WriteAsync("Invalid JSON payload.");
				return;
			}

			// Store in Redis with 24-hour expiration
			var expiry = TimeSpan.FromHours(24);
			await db.StringSetAsync(redisKey, body, expiry);

			context.Response.StatusCode = 201;
			await context.Response.WriteAsync($"Data stored successfully. Key: {redisKey}");
		}
		catch (Exception ex)
		{
			context.Response.StatusCode = 500;
			await context.Response.WriteAsync($"Error storing data: {ex.Message}");
		}
	}
});

app.Run();

