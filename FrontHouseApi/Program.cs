using DotNetEnv;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
using Newtonsoft.Json;
using System.Linq;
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

// Middleware for authentication, rate limiting, expiration, and logging
app.Use(async (context, next) =>
{
	// Skip authentication for ping endpoint
	if (context.Request.Path.StartsWithSegments("/ping"))
	{
		await next();
		return;
	}

	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();

	var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
	var now = DateTime.UtcNow;

	// IP rate limiting
	var ipRateKey = $"API:rate:ip:{ip}";
	var ipRequestCount = await db.StringIncrementAsync(ipRateKey);
	await db.KeyExpireAsync(ipRateKey, TimeSpan.FromMinutes(1));

	if (ipRequestCount > 100)
	{
		context.Response.StatusCode = 429;
		await context.Response.WriteAsync("Rate limit exceeded for IP. Try again later.");
		return;
	}

	if (!context.Request.Headers.TryGetValue("X-API-Token", out var token))
	{
		context.Response.StatusCode = 401;
		await context.Response.WriteAsync("API token is missing.");
		return;
	}

	if (!context.Request.Headers.TryGetValue("X-API-Key", out var apiKey))
	{
		context.Response.StatusCode = 401;
		await context.Response.WriteAsync("API key is missing.");
		return;
	}

	var storedKey = await db.HashGetAsync("apiTokens", token.ToString());

	if (storedKey.IsNullOrEmpty || storedKey != apiKey.ToString())
	{
		context.Response.StatusCode = 403;
		await context.Response.WriteAsync("Invalid API token or key.");
		return;
	}

	var expiration = await db.HashGetAsync("tokenExpirations", token.ToString());
	if (!expiration.IsNullOrEmpty && DateTime.TryParse(expiration.ToString(), out var expiryDate))
	{
		if (now > expiryDate)
		{
			context.Response.StatusCode = 403;
			await context.Response.WriteAsync("API token has expired.");
			return;
		}
	}

	var tokenRateKey = $"API:rate:token:{token}";
	var tokenRequestCount = await db.StringIncrementAsync(tokenRateKey);
	await db.KeyExpireAsync(tokenRateKey, TimeSpan.FromMinutes(1));

	if (tokenRequestCount > 60)
	{
		context.Response.StatusCode = 429;
		await context.Response.WriteAsync("Rate limit exceeded for token. Try again later.");
		return;
	}

	var logEntry = new
	{
		Time = now,
		IP = ip,
		Token = token.ToString(),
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
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();

	var isAdmin = context.Request.Headers.TryGetValue("X-Admin-Token", out var adminTokenHeader) &&
				  adminTokenHeader == (Environment.GetEnvironmentVariable("ADMIN_TOKEN") ?? "supersecret");

	var isAuthenticated = context.Request.Headers.TryGetValue("X-API-Token", out var tokenHeader) &&
						  context.Request.Headers.TryGetValue("X-API-Key", out var keyHeader) &&
						  await db.HashGetAsync("apiTokens", tokenHeader.ToString()) == keyHeader.ToString();

	if (!isAuthenticated)
	{
		context.Response.StatusCode = 403;
		await context.Response.WriteAsync("Valid API token/key required.");
		return;
	}

	const string redisConfigKey = "config";

	if (context.Request.Method == "GET")
	{
		var value = await db.HashGetAsync(redisConfigKey, key);

		if (value.IsNullOrEmpty)
		{
			context.Response.StatusCode = 404;
			await context.Response.WriteAsync($"Config key '{key}' does not exist.");
			return;
		}

		var json = JsonConvert.SerializeObject(new { key, value = value.ToString() }, Formatting.Indented);
		context.Response.ContentType = "application/json";
		await context.Response.WriteAsync(json);
	}
	else if (context.Request.Method == "POST")
	{
		if (!isAdmin)
		{
			context.Response.StatusCode = 403;
			await context.Response.WriteAsync("Admin token required to set config values.");
			return;
		}

		var body = await new StreamReader(context.Request.Body).ReadToEndAsync();
		var obj = JsonConvert.DeserializeObject<Dictionary<string, string>>(body);

		if (obj != null && obj.TryGetValue("value", out var newValue))
		{
			await db.HashSetAsync(redisConfigKey, key, newValue);
			await context.Response.WriteAsync($"Config key '{key}' set to new value.");
		}
		else
		{
			context.Response.StatusCode = 400;
			await context.Response.WriteAsync("Missing or invalid 'value' in request body.");
		}
	}
});

// Admin Token Management
app.MapMethods("/admin/tokens", new[] { "GET", "POST", "DELETE" }, async (HttpContext context) =>
{
	var adminToken = Environment.GetEnvironmentVariable("ADMIN_TOKEN") ?? "supersecret";

	if (!context.Request.Headers.TryGetValue("X-Admin-Token", out var suppliedToken) || suppliedToken != adminToken)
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
