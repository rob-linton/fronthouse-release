using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using System.IO;
using System.Threading.Tasks;

var builder = WebApplication.CreateBuilder(args);

// Port can be overridden via ASPNETCORE_URLS environment variable
// Instance ID can be set via INSTANCE_ID environment variable for load balancing tests
var instanceId = Environment.GetEnvironmentVariable("INSTANCE_ID") ?? "1";
var defaultPort = Environment.GetEnvironmentVariable("ASPNETCORE_URLS") == null ? "http://0.0.0.0:8081" : null;
if (defaultPort != null)
{
    builder.WebHost.UseUrls(defaultPort);
}

// Configure logging filters
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.Kestrel", LogLevel.Warning);
builder.Logging.AddFilter("Grpc", LogLevel.Warning);
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);
builder.Logging.AddFilter("System.Net.Http.Http2", LogLevel.Warning);

var app = builder.Build();

app.MapGet("/ping", () => $"pong (instance {instanceId})");

// Echo all request headers as JSON (for testing proxy transparency)
app.MapGet("/headers", (HttpContext context) =>
{
    var headers = new Dictionary<string, string>();
    foreach (var header in context.Request.Headers)
    {
        headers[header.Key] = header.Value.ToString();
    }
    return Results.Json(new
    {
        instance = instanceId,
        method = context.Request.Method,
        path = context.Request.Path.ToString(),
        headers = headers
    });
});

app.Map("{*url}", async context =>
{
	var path = context.Request.Path.ToString();
	var query = context.Request.QueryString.ToString();

	//Console.WriteLine("=== Incoming Request ===");
	//Console.WriteLine("-------------------------------------------------");
	Console.WriteLine($"*** => 🔒 [Backend {instanceId}] PASS OK: {context.Request.Method} {path}{query}");
	//Console.WriteLine("-------------------------------------------------");

	// Log headers
	//foreach (var header in context.Request.Headers)
	//{
	//	Console.WriteLine($"{header.Key}: {header.Value}");
	//}

	// Log body if present
/*
	if (context.Request.ContentLength > 0)
	{
		context.Request.EnableBuffering();
		using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
		var body = await reader.ReadToEndAsync();
		context.Request.Body.Position = 0;
		Console.WriteLine("Body:");
		Console.WriteLine(body);
	}
*/
	//Console.WriteLine("========================");

	if (path.StartsWith("/fronthouse-good-good-good-test"))
	{
		context.Response.StatusCode = 200;

		// add headers
		try { 
			context.Response.Headers.Append("X-Header-1", "good1");
			context.Response.Headers.Append("X-Header-2", "good2");
		}
		catch 
		{
			//Console.WriteLine($"Error adding headers: {ex.Message}");
		}

		await context.Response.WriteAsync($"OK GOOD (instance {instanceId})");
	}
	else if (path.StartsWith("/fronthouse-bad-bad-bad-test"))
	{
		context.Response.StatusCode = 400;

		// add headers
		try
		{
			context.Response.Headers.Append("X-Header-1", "bad1");
			context.Response.Headers.Append("X-Header-2", "bad2");
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Error adding headers: {ex.Message}");
		}

		await context.Response.WriteAsync($"Bad Request (instance {instanceId})");
	}
	else
	{
		context.Response.StatusCode = 200;
		await context.Response.WriteAsync($"OK (instance {instanceId})");
	}
});

Console.WriteLine($"Starting backend server (Instance {instanceId})...");
app.Run();

