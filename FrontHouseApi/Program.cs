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
builder.Services.AddAWSService<IAmazonS3>();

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
	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();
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
	var s3 = context.RequestServices.GetRequiredService<IAmazonS3>();

	// 🔐 Admin check still required for POST
	var isAdmin = AuthHelper.IsAdmin(context);

	// 🔑 Folder name is taken from X-API-Key header
	if (!context.Request.Headers.TryGetValue("X-API-Key", out var apiKey))
	{
		context.Response.StatusCode = 403;
		await context.Response.WriteAsync("Missing X-API-Key header.");
		return;
	}

	var bucketName = Environment.GetEnvironmentVariable("AWS_BUCKET_NAME") ?? "front-house-api";
	var objectKey = $"{apiKey}/config.json";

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
		catch (Amazon.S3.AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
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
		if (!isAdmin)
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


// Admin Token Management (still uses Redis)
app.MapMethods("/admin/tokens", new[] { "GET", "POST", "DELETE" }, async (HttpContext context) =>
{
	if (!AuthHelper.IsAdmin(context))
	{
		context.Response.StatusCode = 403;
		await context.Response.WriteAsync("Admin token required.");
		return;
	}

	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();

	if (context.Request.Method == "GET")
	{
		var entries = await db.HashGetAllAsync("apiTokens");
		var result = entries.ToDictionary(e => e.Name.ToString(), e => e.Value.ToString());
		var json = JsonConvert.SerializeObject(result, Formatting.Indented);
		context.Response.ContentType = "application/json";
		await context.Response.WriteAsync(json);
	}
	else if (context.Request.Method == "POST")
	{
		var body = await new StreamReader(context.Request.Body).ReadToEndAsync();
		var obj = JsonConvert.DeserializeObject<Dictionary<string, string>>(body);

		if (obj != null && obj.TryGetValue("token", out var token) && obj.TryGetValue("key", out var key))
		{
			await db.HashSetAsync("apiTokens", token, key);

			if (obj.TryGetValue("expires", out var expires) && DateTime.TryParse(expires, out var expiry))
			{
				await db.HashSetAsync("tokenExpirations", token, expiry.ToString("o"));
			}

			context.Response.StatusCode = 201;
			await context.Response.WriteAsync("Token added.");
		}
		else
		{
			context.Response.StatusCode = 400;
			await context.Response.WriteAsync("Invalid request payload.");
		}
	}
	else if (context.Request.Method == "DELETE")
	{
		var body = await new StreamReader(context.Request.Body).ReadToEndAsync();
		var obj = JsonConvert.DeserializeObject<Dictionary<string, string>>(body);

		if (obj != null && obj.TryGetValue("token", out var token))
		{
			await db.HashDeleteAsync("apiTokens", token);
			await db.HashDeleteAsync("tokenExpirations", token);
			await context.Response.WriteAsync("Token deleted.");
		}
		else
		{
			context.Response.StatusCode = 400;
			await context.Response.WriteAsync("Token field is required.");
		}
	}
});

// Lookup endpoints
app.MapGet("/lookup", async (HttpContext context) =>
{
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();
	var members = await db.SetMembersAsync("lookupUrls");
	var result = members.Select(m => m.ToString()).ToList();
	var json = JsonConvert.SerializeObject(result, Formatting.Indented);

	context.Response.ContentType = "application/json";
	await context.Response.WriteAsync(json);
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

app.Run();
