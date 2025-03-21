using DotNetEnv; // Install the DotNetEnv NuGet package
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;
using System.Linq;

// Load environment variables from the .env file
Env.Load();

var builder = WebApplication.CreateBuilder(args);

// Configure Redis connection using the environment variable from the .env file
var redisConnectionString = Environment.GetEnvironmentVariable("REDIS_CONNECTION_STRING") ?? "localhost:6379";
builder.Services.AddSingleton<IConnectionMultiplexer>(sp => ConnectionMultiplexer.Connect(redisConnectionString));

var app = builder.Build();

// Middleware to enforce API token and key authentication using a Redis hash
app.Use(async (context, next) =>
{
	// Expect the token in header "X-API-Token" and the key in header "X-API-Key"
	if (!context.Request.Headers.TryGetValue("X-API-Token", out var token))
	{
		context.Response.StatusCode = 401; // Unauthorized
		await context.Response.WriteAsync("API token is missing.");
		return;
	}

	if (!context.Request.Headers.TryGetValue("X-API-Key", out var apiKey))
	{
		context.Response.StatusCode = 401; // Unauthorized
		await context.Response.WriteAsync("API key is missing.");
		return;
	}

	// Validate token and key against the Redis hash "apiTokens"
	// The hash stores token as the field and its associated key as the value.
	var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
	var db = redis.GetDatabase();
	var storedKey = await db.HashGetAsync("apiTokens", token.ToString());

	// Check if the token exists and the stored key matches the provided key.
	if (storedKey.IsNullOrEmpty || storedKey != apiKey.ToString())
	{
		context.Response.StatusCode = 403; // Forbidden
		await context.Response.WriteAsync("Invalid API token or key.");
		return;
	}

	await next();
});

// Protected endpoint to return all values from the Redis set "lookupSet"
app.MapGet("/lookup", async (IConnectionMultiplexer redis) =>
{
	var db = redis.GetDatabase();
	var members = await db.SetMembersAsync("lookupSet");
	var result = members.Select(m => m.ToString()).ToList();
	return Results.Json(result);
});

app.Run();
