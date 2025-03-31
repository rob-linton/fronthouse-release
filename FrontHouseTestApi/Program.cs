using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using System.IO;
using System.Threading.Tasks;

var app = WebApplication.Create();

app.MapGet("/ping", () => "pong");

app.Map("{*url}", async context =>
{
	var path = context.Request.Path.ToString();

	Console.WriteLine("=== Incoming Request ===");
	Console.WriteLine("-------------------------------------------------");
	Console.WriteLine($"{context.Request.Method} {path}");
	Console.WriteLine("-------------------------------------------------");

	// Log headers
	foreach (var header in context.Request.Headers)
	{
		Console.WriteLine($"{header.Key}: {header.Value}");
	}

	// Log body if present
	if (context.Request.ContentLength > 0)
	{
		context.Request.EnableBuffering();
		using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
		var body = await reader.ReadToEndAsync();
		context.Request.Body.Position = 0;
		Console.WriteLine("Body:");
		Console.WriteLine(body);
	}

	Console.WriteLine("========================");

	if (path.StartsWith("/good/"))
	{
		context.Response.StatusCode = 200;
		await context.Response.WriteAsync("OK");
	}
	else if (path.StartsWith("/bad/"))
	{
		context.Response.StatusCode = 400;
		await context.Response.WriteAsync("Bad Request");
	}
	else
	{
		context.Response.StatusCode = 404;
		await context.Response.WriteAsync("Not Found");
	}
});

app.Run();
