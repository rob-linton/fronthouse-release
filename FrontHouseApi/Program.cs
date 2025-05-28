using DotNetEnv;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;
using Newtonsoft.Json;
using System.Linq;
using FrontHouse;
using FrontHouse.Configuration;
using FrontHouse.Middleware;
using FrontHouse.Services;
using FrontHouse.Helpers;
using Amazon.S3;
using Amazon.Extensions.NETCore.Setup;
using FrontHouse.Common;
using System.Net.Http;
using Newtonsoft.Json.Linq;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using System.IO.Compression;
using Microsoft.Extensions.Logging;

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

// Validate configuration early
Console.WriteLine("✅ Validating configuration...");
try
{
	AppConfiguration.ValidateConfiguration();
}
catch (InvalidOperationException ex)
{
	Console.WriteLine($"❌ Configuration validation failed: {ex.Message}");
	Environment.Exit(1);
}

var builder = WebApplication.CreateBuilder(args);

// Configure logging
builder.Logging.ClearProviders();
builder.Logging.AddConsole();
builder.Logging.AddDebug();
builder.Logging.SetMinimumLevel(LogLevel.Information);

// Add services
builder.Services.AddControllers();
builder.Services.AddHealthChecks()
	.AddCheck("self", () => HealthCheckResult.Healthy())
	.AddCheck("redis", () =>
	{
		try
		{
			using var scope = builder.Services.BuildServiceProvider().CreateScope();
			var redis = scope.ServiceProvider.GetRequiredService<IConnectionMultiplexer>();
			redis.GetDatabase().Ping();
			return HealthCheckResult.Healthy();
		}
		catch
		{
			return HealthCheckResult.Unhealthy("Redis connection failed");
		}
	}, tags: new[] { "ready" });

// Add background task service
builder.Services.AddBackgroundTaskService();

// Configure request size limits
builder.Services.Configure<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>(options =>
{
	options.Limits.MaxRequestBodySize = 10 * 1024 * 1024; // 10MB
});

// Register Redis with custom connection options
Console.WriteLine("🔌 Configuring Redis connection...");
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
	RedisConnectionFactory.GetFromEnvironment(AppConfiguration.RedisConnection));

// Register Amazon S3 client
Console.WriteLine("📦 Configuring Amazon S3 client...");
builder.Services.AddSingleton<IAmazonS3>(_ =>
{
	var credentials = new Amazon.Runtime.BasicAWSCredentials(
		AppConfiguration.AwsAccessKeyId, 
		AppConfiguration.AwsSecretAccessKey);
	var regionEndpoint = Amazon.RegionEndpoint.GetBySystemName(AppConfiguration.AwsRegion);
	return new AmazonS3Client(credentials, regionEndpoint);
});

// Register Amazon Bedrock client
Console.WriteLine("🤖 Configuring Amazon Bedrock client...");
builder.Services.AddSingleton<IAmazonBedrockRuntime>(_ =>
{
	var credentials = new Amazon.Runtime.BasicAWSCredentials(
		AppConfiguration.AwsAccessKeyId, 
		AppConfiguration.AwsSecretAccessKey);
	var regionEndpoint = Amazon.RegionEndpoint.GetBySystemName(AppConfiguration.AwsRegion);
	return new AmazonBedrockRuntimeClient(credentials, regionEndpoint);
});

// Register HttpClient for Slack and Bedrock calls
builder.Services.AddHttpClient();

var app = builder.Build();

// Configure the HTTP request pipeline
if (app.Environment.IsDevelopment())
{
	app.UseDeveloperExceptionPage();
}

// Add global error handling middleware FIRST
app.UseMiddleware<GlobalErrorHandlingMiddleware>();

// Add rate limiting middleware
app.UseMiddleware<RateLimitingMiddleware>(new RateLimitOptions 
{ 
	RequestsPerMinute = 60,
	EnableKeyBasedLimiting = true 
});

// Add health checks
app.MapHealthChecks("/health");
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
	Predicate = check => check.Tags.Contains("ready")
});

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

// Middleware to handle gzip-compressed requests
app.Use(async (context, next) =>
{
	if (context.Request.Headers.ContentEncoding.Contains("gzip"))
	{
		context.Request.EnableBuffering();
		var originalBody = context.Request.Body;
		
		try
		{
			using var decompressedStream = new MemoryStream();
			using (var gzipStream = new GZipStream(originalBody, CompressionMode.Decompress))
			{
				await gzipStream.CopyToAsync(decompressedStream);
			}
			
			decompressedStream.Position = 0;
			context.Request.Body = decompressedStream;
			context.Request.ContentLength = decompressedStream.Length;
			
			await next();
		}
		finally
		{
			context.Request.Body = originalBody;
		}
	}
	else
	{
		await next();
	}
});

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
		var statusCode = 403;
		if (authResult.ErrorMessage != null && authResult.ErrorMessage.Contains("Rate limit"))
		{
			statusCode = 429;
		}
		context.Response.StatusCode = statusCode;
		await context.Response.WriteAsync(authResult.ErrorMessage ?? "Authentication failed");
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

	var bucketName = AppConfiguration.BucketName;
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
	var bucketName = AppConfiguration.BucketName;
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
	// Add authentication check
	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
	var authResult = await AuthHelper.ValidateApiRequest(context, s3);
	if (!authResult.IsValid)
	{
		context.Response.StatusCode = 403;
		await context.Response.WriteAsync(authResult.ErrorMessage ?? "Authentication required");
		return;
	}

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
	// Add authentication check
	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
	var authResult = await AuthHelper.ValidateApiRequest(context, s3);
	if (!authResult.IsValid)
	{
		context.Response.StatusCode = 403;
		await context.Response.WriteAsync(authResult.ErrorMessage ?? "Authentication required");
		return;
	}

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
	var bucketName = AppConfiguration.BucketName;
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

	// Validate file path to prevent path traversal
	if (!ValidationHelper.IsValidPath(filePath))
	{
		context.Response.StatusCode = 400;
		await context.Response.WriteAsync("Invalid file path.");
		return;
	}

	// Sanitize the path
	filePath = ValidationHelper.SanitizePath(filePath);

	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
	var bucketName = AppConfiguration.BucketName;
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
	var bucketName = AppConfiguration.BucketName;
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
	var bucketName = AppConfiguration.BucketName;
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

		// Process in background using BackgroundTaskService
		var backgroundTaskService = context.RequestServices.GetRequiredService<BackgroundTaskService>();
		await backgroundTaskService.QueueBackgroundWorkItemAsync(async (cancellationToken) =>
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
				var bucketName = AppConfiguration.BucketName;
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
				var slackBotToken = AppConfiguration.SlackBotToken;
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

		var bucketName = AppConfiguration.BucketName;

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

		var slackBotToken = AppConfiguration.SlackBotToken;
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
	// Use full authentication validation
	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
	var authResult = await AuthHelper.ValidateApiRequest(context, s3);
	if (!authResult.IsValid)
	{
		context.Response.StatusCode = 403;
		await context.Response.WriteAsync(authResult.ErrorMessage!);
		return;
	}

	// Verify the API key matches the URL parameter
	if (authResult.Key != key)
	{
		context.Response.StatusCode = 403;
		await context.Response.WriteAsync("API key does not match the resource key.");
		return;
	}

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
			// Validate request size
			if (!ValidationHelper.IsValidJsonSize(context.Request.ContentLength ?? 0))
			{
				context.Response.StatusCode = 413; // Payload Too Large
				await context.Response.WriteAsync("Request payload too large. Maximum size is 10MB.");
				return;
			}

			// Validate tag format
			if (!ValidationHelper.IsValidKey(tag))
			{
				context.Response.StatusCode = 400;
				await context.Response.WriteAsync("Invalid tag format. Only alphanumeric characters, hyphens, and underscores are allowed.");
				return;
			}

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

// Get active connections
app.MapGet("/connections/active/{key}", async (HttpContext context, string key) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();
	var redisKey = $"{key}:data:connections-active";

	try
	{
		var value = await db.StringGetAsync(redisKey);
		if (value.IsNullOrEmpty)
		{
			context.Response.ContentType = "application/json";
			await context.Response.WriteAsync(JsonConvert.SerializeObject(new { connections = new List<object>() }));
			return;
		}

		var data = JObject.Parse(value!);
		var activeConnections = data["connections"] ?? new JArray();

		context.Response.ContentType = "application/json";
		await context.Response.WriteAsync(JsonConvert.SerializeObject(new 
		{ 
			timestamp = data["timestamp"],
			serverInfo = data["serverInfo"],
			totalActive = activeConnections.Count(),
			connections = activeConnections
		}));
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error retrieving active connections: {ex.Message}");
	}
});

// Get connection summary statistics
app.MapGet("/connections/summary/{key}", async (HttpContext context, string key) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();
	
	try
	{
		// Get both active and closed connections
		var activeKey = $"{key}:data:connections-active";
		var closedKey = $"{key}:data:connections-closed";
		
		var activeData = await db.StringGetAsync(activeKey);
		var closedData = await db.StringGetAsync(closedKey);
		
		var stats = new
		{
			timestamp = DateTime.UtcNow,
			active = new { total = 0, blocked = 0, allowed = 0, avgCredibility = 0.0 },
			closed = new { total = 0, blocked = 0, allowed = 0, avgCredibility = 0.0 },
			total = new { requests = 0, blocked = 0, allowed = 0, avgCredibility = 0.0 },
			topPaths = new List<object>(),
			statusCodeDistribution = new Dictionary<string, int>()
		};

		// Process active connections
		if (!activeData.IsNullOrEmpty)
		{
			var active = JObject.Parse(activeData!);
			var connections = active["connections"] as JArray ?? new JArray();
			
			stats = stats with
			{
				active = new
				{
					total = connections.Count,
					blocked = connections.Sum(c => (int)(c["blockedRequests"] ?? 0)),
					allowed = connections.Sum(c => (int)(c["allowedRequests"] ?? 0)),
					avgCredibility = connections.Any() ? connections.Average(c => (double)(c["credibility"] ?? 100)) : 100.0
				}
			};
		}

		// Process closed connections
		if (!closedData.IsNullOrEmpty)
		{
			var closed = JObject.Parse(closedData!);
			var connections = closed["connections"] as JArray ?? new JArray();
			
			stats = stats with
			{
				closed = new
				{
					total = connections.Count,
					blocked = connections.Sum(c => (int)(c["blockedRequests"] ?? 0)),
					allowed = connections.Sum(c => (int)(c["allowedRequests"] ?? 0)),
					avgCredibility = connections.Any() ? connections.Average(c => (double)(c["credibility"] ?? 100)) : 100.0
				}
			};
		}

		// Calculate totals
		stats = stats with
		{
			total = new
			{
				requests = stats.active.allowed + stats.active.blocked + stats.closed.allowed + stats.closed.blocked,
				blocked = stats.active.blocked + stats.closed.blocked,
				allowed = stats.active.allowed + stats.closed.allowed,
				avgCredibility = (stats.active.avgCredibility + stats.closed.avgCredibility) / 2
			}
		};

		context.Response.ContentType = "application/json";
		await context.Response.WriteAsync(JsonConvert.SerializeObject(stats, Formatting.Indented));
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error generating summary: {ex.Message}");
	}
});

// Get credibility scores for all IPs
app.MapGet("/connections/credibility/{key}", async (HttpContext context, string key) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();
	
	try
	{
		var activeKey = $"{key}:data:connections-active";
		var closedKey = $"{key}:data:connections-closed";
		
		var activeData = await db.StringGetAsync(activeKey);
		var closedData = await db.StringGetAsync(closedKey);
		
		var ipCredibility = new Dictionary<string, object>();

		// Process active connections
		if (!activeData.IsNullOrEmpty)
		{
			var active = JObject.Parse(activeData!);
			var connections = active["connections"] as JArray ?? new JArray();
			
			foreach (var conn in connections)
			{
				var ip = conn["ip"]?.ToString() ?? "unknown";
				var credibility = (double)(conn["credibility"] ?? 100);
				var totalRequests = (int)(conn["totalRequests"] ?? 0);
				var blockedRequests = (int)(conn["blockedRequests"] ?? 0);
				
				ipCredibility[ip] = new
				{
					ip = ip,
					credibility = credibility,
					totalRequests = totalRequests,
					blockedRequests = blockedRequests,
					status = "active",
					classification = credibility >= 80 ? "trusted" : credibility >= 50 ? "suspicious" : "untrusted"
				};
			}
		}

		// Process closed connections (update existing or add new)
		if (!closedData.IsNullOrEmpty)
		{
			var closed = JObject.Parse(closedData!);
			var connections = closed["connections"] as JArray ?? new JArray();
			
			foreach (var conn in connections)
			{
				var ip = conn["ip"]?.ToString() ?? "unknown";
				if (ipCredibility.ContainsKey(ip))
				{
					// Update existing entry with aggregated data
					var existing = ipCredibility[ip] as dynamic;
					var totalRequests = existing.totalRequests + (int)(conn["totalRequests"] ?? 0);
					var blockedRequests = existing.blockedRequests + (int)(conn["blockedRequests"] ?? 0);
					var credibility = totalRequests > 0 ? ((double)(totalRequests - blockedRequests) / totalRequests) * 100 : 100;
					
					ipCredibility[ip] = new
					{
						ip = ip,
						credibility = Math.Round(credibility, 2),
						totalRequests = totalRequests,
						blockedRequests = blockedRequests,
						status = "mixed",
						classification = credibility >= 80 ? "trusted" : credibility >= 50 ? "suspicious" : "untrusted"
					};
				}
				else
				{
					var credibility = (double)(conn["credibility"] ?? 100);
					ipCredibility[ip] = new
					{
						ip = ip,
						credibility = credibility,
						totalRequests = (int)(conn["totalRequests"] ?? 0),
						blockedRequests = (int)(conn["blockedRequests"] ?? 0),
						status = "closed",
						classification = credibility >= 80 ? "trusted" : credibility >= 50 ? "suspicious" : "untrusted"
					};
				}
			}
		}

		// Sort by credibility (ascending - worst first)
		var sorted = ipCredibility.Values.OrderBy(x => ((dynamic)x).credibility).ToList();

		context.Response.ContentType = "application/json";
		await context.Response.WriteAsync(JsonConvert.SerializeObject(new
		{
			timestamp = DateTime.UtcNow,
			total = sorted.Count,
			credibilityScores = sorted
		}, Formatting.Indented));
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error retrieving credibility scores: {ex.Message}");
	}
});

// Get IPs with high block rates
app.MapGet("/connections/blocked/{key}", async (HttpContext context, string key) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();
	
	// Get optional threshold parameter (default 30%)
	var thresholdStr = context.Request.Query["threshold"].FirstOrDefault() ?? "30";
	if (!double.TryParse(thresholdStr, out var threshold))
		threshold = 30;

	try
	{
		var activeKey = $"{key}:data:connections-active";
		var closedKey = $"{key}:data:connections-closed";
		
		var activeData = await db.StringGetAsync(activeKey);
		var closedData = await db.StringGetAsync(closedKey);
		
		var blockedIPs = new List<object>();

		// Process all connections
		var allConnections = new List<JToken>();
		
		if (!activeData.IsNullOrEmpty)
		{
			var active = JObject.Parse(activeData!);
			allConnections.AddRange((active["connections"] as JArray) ?? new JArray());
		}
		
		if (!closedData.IsNullOrEmpty)
		{
			var closed = JObject.Parse(closedData!);
			allConnections.AddRange((closed["connections"] as JArray) ?? new JArray());
		}

		// Group by IP and calculate block rates
		var ipGroups = allConnections.GroupBy(c => c["ip"]?.ToString() ?? "unknown");
		
		foreach (var group in ipGroups)
		{
			var totalRequests = group.Sum(c => (int)(c["totalRequests"] ?? 0));
			var blockedRequests = group.Sum(c => (int)(c["blockedRequests"] ?? 0));
			var blockRate = totalRequests > 0 ? ((double)blockedRequests / totalRequests) * 100 : 0;
			
			if (blockRate >= threshold)
			{
				var latestConnection = group.OrderByDescending(c => c["connectedAt"]).FirstOrDefault();
				blockedIPs.Add(new
				{
					ip = group.Key,
					blockRate = Math.Round(blockRate, 2),
					totalRequests = totalRequests,
					blockedRequests = blockedRequests,
					blacklistHits = group.Sum(c => (int)(c["blacklistHits"] ?? 0)),
					rateLimitHits = group.Sum(c => (int)(c["rateLimitHits"] ?? 0)),
					modSecurityBlocks = group.Sum(c => (int)(c["modSecurityBlocks"] ?? 0)),
					userAgent = latestConnection?["userAgent"]?.ToString(),
					lastSeen = latestConnection?["connectedAt"]
				});
			}
		}

		// Sort by block rate (descending - worst first)
		blockedIPs = blockedIPs.OrderByDescending(x => ((dynamic)x).blockRate).ToList();

		context.Response.ContentType = "application/json";
		await context.Response.WriteAsync(JsonConvert.SerializeObject(new
		{
			timestamp = DateTime.UtcNow,
			threshold = threshold,
			total = blockedIPs.Count,
			blockedIPs = blockedIPs
		}, Formatting.Indented));
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error retrieving blocked IPs: {ex.Message}");
	}
});

// Get suspicious connections based on patterns
app.MapGet("/connections/suspicious/{key}", async (HttpContext context, string key) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();
	
	try
	{
		var activeKey = $"{key}:data:connections-active";
		var closedKey = $"{key}:data:connections-closed";
		
		var activeData = await db.StringGetAsync(activeKey);
		var closedData = await db.StringGetAsync(closedKey);
		
		var suspiciousConnections = new List<object>();

		// Process all connections
		var allConnections = new List<JToken>();
		
		if (!activeData.IsNullOrEmpty)
		{
			var active = JObject.Parse(activeData!);
			allConnections.AddRange((active["connections"] as JArray) ?? new JArray());
		}
		
		if (!closedData.IsNullOrEmpty)
		{
			var closed = JObject.Parse(closedData!);
			allConnections.AddRange((closed["connections"] as JArray) ?? new JArray());
		}

		foreach (var conn in allConnections)
		{
			var suspiciousReasons = new List<string>();
			
			// Check for suspicious patterns
			var credibility = (double)(conn["credibility"] ?? 100);
			var requestedPaths = conn["requestedPaths"] as JArray ?? new JArray();
			var totalRequests = (int)(conn["totalRequests"] ?? 0);
			var failedRequests = (int)(conn["failedRequests"] ?? 0);
			var blacklistHits = (int)(conn["blacklistHits"] ?? 0);
			var rateLimitHits = (int)(conn["rateLimitHits"] ?? 0);
			var modSecurityBlocks = (int)(conn["modSecurityBlocks"] ?? 0);
			
			// Suspicious pattern checks
			if (credibility < 50)
				suspiciousReasons.Add($"Low credibility: {credibility:F1}%");
			
			if (blacklistHits > 0)
				suspiciousReasons.Add($"Blacklist hits: {blacklistHits}");
			
			if (rateLimitHits > 5)
				suspiciousReasons.Add($"Excessive rate limit hits: {rateLimitHits}");
			
			if (modSecurityBlocks > 0)
				suspiciousReasons.Add($"ModSecurity blocks: {modSecurityBlocks}");
			
			if (totalRequests > 0 && ((double)failedRequests / totalRequests) > 0.5)
				suspiciousReasons.Add($"High failure rate: {(double)failedRequests / totalRequests * 100:F1}%");
			
			// Check for scanning patterns
			var scanPaths = requestedPaths.Where(p => 
				p.ToString().Contains("admin", StringComparison.OrdinalIgnoreCase) ||
				p.ToString().Contains("wp-", StringComparison.OrdinalIgnoreCase) ||
				p.ToString().Contains(".php", StringComparison.OrdinalIgnoreCase) ||
				p.ToString().Contains("config", StringComparison.OrdinalIgnoreCase) ||
				p.ToString().Contains("backup", StringComparison.OrdinalIgnoreCase)
			).Count();
			
			if (scanPaths > 3)
				suspiciousReasons.Add($"Potential scanning: {scanPaths} suspicious paths");
			
			// Check for no user agent
			if (string.IsNullOrEmpty(conn["userAgent"]?.ToString()))
				suspiciousReasons.Add("No user agent");
			
			// If any suspicious reasons found, add to list
			if (suspiciousReasons.Any())
			{
				suspiciousConnections.Add(new
				{
					ip = conn["ip"],
					credibility = credibility,
					reasons = suspiciousReasons,
					totalRequests = totalRequests,
					blockedRequests = conn["blockedRequests"],
					failedRequests = failedRequests,
					userAgent = conn["userAgent"],
					active = conn["active"] ?? false,
					connectedAt = conn["connectedAt"],
					duration = conn["duration"],
					requestedPaths = requestedPaths.Take(10) // Limit to 10 paths
				});
			}
		}

		// Sort by number of suspicious reasons (descending)
		suspiciousConnections = suspiciousConnections
			.OrderByDescending(x => ((dynamic)x).reasons.Count)
			.ThenBy(x => ((dynamic)x).credibility)
			.ToList();

		context.Response.ContentType = "application/json";
		await context.Response.WriteAsync(JsonConvert.SerializeObject(new
		{
			timestamp = DateTime.UtcNow,
			total = suspiciousConnections.Count,
			suspiciousConnections = suspiciousConnections
		}, Formatting.Indented));
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error retrieving suspicious connections: {ex.Message}");
	}
});

// Block IP endpoint
app.MapPost("/block", async (HttpContext context) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();

	try
	{
		string body;
		using (var reader = new StreamReader(context.Request.Body))
			body = await reader.ReadToEndAsync();

		var data = JObject.Parse(body);
		var ip = data["ip"]?.ToString();

		if (string.IsNullOrWhiteSpace(ip))
		{
			context.Response.StatusCode = 400;
			await context.Response.WriteAsync("Missing 'ip' field.");
			return;
		}

		// Add IP to blacklist in Redis
		var blacklistKey = "blacklist:ips";
		await db.SetAddAsync(blacklistKey, ip);

		// Also add to S3 blacklist if using API key authentication
		if (context.Request.Headers.TryGetValue("X-API-Key", out var key))
		{
			var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
			var bucketName = AppConfiguration.BucketName;
			var objectKey = $"{key}/blacklist.txt";

			// Get current blacklist
			var blacklist = new HashSet<string>();
			try
			{
				var response = await s3.GetObjectAsync(new Amazon.S3.Model.GetObjectRequest
				{
					BucketName = bucketName,
					Key = objectKey
				});
				using var reader2 = new StreamReader(response.ResponseStream);
				var contents = await reader2.ReadToEndAsync();
				blacklist = new HashSet<string>(contents.Split('\n', StringSplitOptions.RemoveEmptyEntries));
			}
			catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
			{
				// Blacklist doesn't exist yet, that's ok
			}

			// Add IP and save back
			blacklist.Add(ip);
			await s3.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest
			{
				BucketName = bucketName,
				Key = objectKey,
				ContentBody = string.Join("\n", blacklist.OrderBy(x => x))
			});
		}

		await context.Response.WriteAsync($"IP {ip} has been blocked.");
	}
	catch (JsonException)
	{
		context.Response.StatusCode = 400;
		await context.Response.WriteAsync("Invalid JSON.");
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error blocking IP: {ex.Message}");
	}
});

// Unblock IP endpoint
app.MapDelete("/block/{ip}", async (HttpContext context, string ip) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();

	try
	{
		// Remove IP from blacklist in Redis
		var blacklistKey = "blacklist:ips";
		await db.SetRemoveAsync(blacklistKey, ip);

		// Also remove from S3 blacklist if using API key authentication
		if (context.Request.Headers.TryGetValue("X-API-Key", out var key))
		{
			var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
			var bucketName = AppConfiguration.BucketName;
			var objectKey = $"{key}/blacklist.txt";

			// Get current blacklist
			var blacklist = new HashSet<string>();
			try
			{
				var response = await s3.GetObjectAsync(new Amazon.S3.Model.GetObjectRequest
				{
					BucketName = bucketName,
					Key = objectKey
				});
				using var reader = new StreamReader(response.ResponseStream);
				var contents = await reader.ReadToEndAsync();
				blacklist = new HashSet<string>(contents.Split('\n', StringSplitOptions.RemoveEmptyEntries));
			}
			catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
			{
				// Blacklist doesn't exist, nothing to remove
				await context.Response.WriteAsync($"IP {ip} was not blocked.");
				return;
			}

			// Remove IP and save back
			if (blacklist.Remove(ip))
			{
				await s3.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest
				{
					BucketName = bucketName,
					Key = objectKey,
					ContentBody = string.Join("\n", blacklist.OrderBy(x => x))
				});
				await context.Response.WriteAsync($"IP {ip} has been unblocked.");
			}
			else
			{
				await context.Response.WriteAsync($"IP {ip} was not blocked.");
			}
		}
		else
		{
			await context.Response.WriteAsync($"IP {ip} has been unblocked.");
		}
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error unblocking IP: {ex.Message}");
	}
});

// Status endpoint
app.MapGet("/status", async (HttpContext context) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();

	try
	{
		// Get blocked IPs count
		var blacklistKey = "blacklist:ips";
		var blockedIps = await db.SetMembersAsync(blacklistKey);
		
		// Get last ping time from request logs
		var requestLogs = await db.ListRangeAsync("requestLogs", 0, 0);
		DateTime? lastPing = null;
		if (requestLogs.Length > 0)
		{
			var logValue = requestLogs[0].ToString();
			if (!string.IsNullOrEmpty(logValue))
			{
				var lastLog = JsonConvert.DeserializeObject<dynamic>(logValue);
				lastPing = lastLog?.Time;
			}
		}

		// Get recent events (last 10 blocked requests)
		var recentEvents = new List<string>();
		if (context.Request.Headers.TryGetValue("X-API-Key", out var key))
		{
			// Look for recent blocks in the connection data
			var suspiciousKey = $"{key}:data:connections-suspicious";
			var suspiciousData = await db.StringGetAsync(suspiciousKey);
			
			if (!suspiciousData.IsNullOrEmpty)
			{
				try
				{
					var data = JObject.Parse(suspiciousData!);
					if (data["suspiciousConnections"] is JArray connections)
					{
						foreach (var conn in connections.Take(5))
						{
							var ip = conn["ip"]?.ToString();
							var credibility = conn["credibility"]?.Value<double>() ?? 0;
							recentEvents.Add($"{ip} - Credibility: {credibility:F1}%");
						}
					}
				}
				catch { }
			}
		}

		var status = new
		{
			blocked = blockedIps.Select(ip => ip.ToString()).ToArray(),
			lastPing = lastPing?.ToString("yyyy-MM-dd HH:mm:ss UTC") ?? "Unknown",
			recentEvents = recentEvents,
			redis = "OK",
			timestamp = DateTime.UtcNow
		};

		context.Response.ContentType = "application/json";
		await context.Response.WriteAsync(JsonConvert.SerializeObject(status, Formatting.Indented));
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error getting status: {ex.Message}");
	}
});

// Get all IPs with connection statistics
app.MapGet("/connections/all-ips/{key}", async (HttpContext context, string key) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();
	
	try
	{
		var ipStats = new Dictionary<string, dynamic>();
		
		// 1. Get data from connection tracking (active + closed)
		var activeKey = $"{key}:data:connections-active";
		var closedKey = $"{key}:data:connections-closed";
		
		var activeData = await db.StringGetAsync(activeKey);
		var closedData = await db.StringGetAsync(closedKey);
		
		// Process active connections
		if (!activeData.IsNullOrEmpty)
		{
			var active = JObject.Parse(activeData!);
			var connections = active["connections"] as JArray ?? new JArray();
			
			foreach (var conn in connections)
			{
				var ip = conn["ip"]?.ToString() ?? "unknown";
				if (!ipStats.ContainsKey(ip))
				{
					ipStats[ip] = new
					{
						ip = ip,
						totalConnections = 0,
						activeConnections = 0,
						totalRequests = 0,
						blockedRequests = 0,
						failedRequests = 0,
						credibility = 100.0,
						isBlocked = false,
						lastSeen = DateTime.MinValue
					};
				}
				
				dynamic stats = ipStats[ip];
				stats.totalConnections += 1;
				stats.activeConnections += 1;
				stats.totalRequests += (int)(conn["totalRequests"] ?? 0);
				stats.blockedRequests += (int)(conn["blockedRequests"] ?? 0);
				stats.failedRequests += (int)(conn["failedRequests"] ?? 0);
				stats.credibility = (double)(conn["credibility"] ?? 100);
				
				var connectedAt = conn["connectedAt"]?.Value<DateTime>() ?? DateTime.MinValue;
				if (connectedAt > stats.lastSeen)
					stats.lastSeen = connectedAt;
			}
		}
		
		// Process closed connections
		if (!closedData.IsNullOrEmpty)
		{
			var closed = JObject.Parse(closedData!);
			var connections = closed["connections"] as JArray ?? new JArray();
			
			foreach (var conn in connections)
			{
				var ip = conn["ip"]?.ToString() ?? "unknown";
				if (!ipStats.ContainsKey(ip))
				{
					ipStats[ip] = new
					{
						ip = ip,
						totalConnections = 0,
						activeConnections = 0,
						totalRequests = 0,
						blockedRequests = 0,
						failedRequests = 0,
						credibility = 100.0,
						isBlocked = false,
						lastSeen = DateTime.MinValue
					};
				}
				
				dynamic stats = ipStats[ip];
				stats.totalConnections += 1;
				stats.totalRequests += (int)(conn["totalRequests"] ?? 0);
				stats.blockedRequests += (int)(conn["blockedRequests"] ?? 0);
				stats.failedRequests += (int)(conn["failedRequests"] ?? 0);
				
				// Recalculate credibility based on total stats
				if (stats.totalRequests > 0)
				{
					stats.credibility = ((double)(stats.totalRequests - stats.blockedRequests) / stats.totalRequests) * 100;
				}
				
				var connectedAt = conn["connectedAt"]?.Value<DateTime>() ?? DateTime.MinValue;
				if (connectedAt > stats.lastSeen)
					stats.lastSeen = connectedAt;
			}
		}
		
		// 2. Also check legacy Redis keys for any IPs not in connection data
		var pattern = $"{key}:req:total:*";
		var server = redis.GetServer(redis.GetEndPoints().First());
		var keys = server.Keys(pattern: pattern);
		
		foreach (var totalKey in keys)
		{
			var ip = totalKey.ToString().Split(':').Last();
			var blockedKey = $"{key}:req:blocked:{ip}";
			
			var total = (long)(await db.StringGetAsync(totalKey));
			var blocked = (long)(await db.StringGetAsync(blockedKey));
			
			if (!ipStats.ContainsKey(ip))
			{
				ipStats[ip] = new
				{
					ip = ip,
					totalConnections = 0,
					activeConnections = 0,
					totalRequests = total,
					blockedRequests = blocked,
					failedRequests = 0,
					credibility = total > 0 ? ((double)(total - blocked) / total) * 100 : 100,
					isBlocked = false,
					lastSeen = DateTime.MinValue,
					source = "legacy"
				};
			}
			else
			{
				// Update with legacy data if it has more requests
				dynamic stats = ipStats[ip];
				if (total > stats.totalRequests)
				{
					stats.totalRequests = total;
					stats.blockedRequests = blocked;
					stats.credibility = total > 0 ? ((double)(total - blocked) / total) * 100 : 100;
				}
			}
		}
		
		// 3. Check blocked IPs
		var blockedIps = await db.SetMembersAsync("blacklist:ips");
		foreach (var blockedIp in blockedIps)
		{
			var ip = blockedIp.ToString();
			if (ipStats.ContainsKey(ip))
			{
				ipStats[ip].isBlocked = true;
			}
			else
			{
				ipStats[ip] = new
				{
					ip = ip,
					totalConnections = 0,
					activeConnections = 0,
					totalRequests = 0,
					blockedRequests = 0,
					failedRequests = 0,
					credibility = 0.0,
					isBlocked = true,
					lastSeen = DateTime.MinValue,
					source = "blocklist_only"
				};
			}
		}
		
		// Convert to list and sort
		var sortedIps = ipStats.Values
			.Select(x => new
			{
				ip = x.ip,
				totalConnections = x.totalConnections,
				activeConnections = x.activeConnections,
				totalRequests = x.totalRequests,
				blockedRequests = x.blockedRequests,
				failedRequests = x.failedRequests,
				badRequests = x.blockedRequests + x.failedRequests, // Combined bad requests
				credibility = Math.Round(x.credibility, 2),
				blockRate = x.totalRequests > 0 ? Math.Round(((double)x.blockedRequests / x.totalRequests) * 100, 2) : 0,
				isBlocked = x.isBlocked,
				lastSeen = x.lastSeen == DateTime.MinValue ? null : (DateTime?)x.lastSeen,
				source = x.source ?? "connection_tracking"
			})
			.OrderByDescending(x => x.totalRequests)
			.ToList();
		
		// Add summary statistics
		var summary = new
		{
			totalIps = sortedIps.Count,
			blockedIps = sortedIps.Count(x => x.isBlocked),
			activeIps = sortedIps.Count(x => x.activeConnections > 0),
			totalRequests = sortedIps.Sum(x => x.totalRequests),
			totalBlocked = sortedIps.Sum(x => x.blockedRequests),
			totalFailed = sortedIps.Sum(x => x.failedRequests),
			averageCredibility = sortedIps.Any() ? sortedIps.Average(x => x.credibility) : 100.0
		};

		context.Response.ContentType = "application/json";
		await context.Response.WriteAsync(JsonConvert.SerializeObject(new
		{
			timestamp = DateTime.UtcNow,
			summary = summary,
			ips = sortedIps
		}, Formatting.Indented));
	}
	catch (Exception ex)
	{
		context.Response.StatusCode = 500;
		await context.Response.WriteAsync($"Error retrieving IP statistics: {ex.Message}");
	}
});

app.Run();

