// Program.cs
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http;
using System.Diagnostics;
using System.Net.Http;
using Amazon.S3;
using Amazon.S3.Model;
using Newtonsoft.Json;
using System.Linq;
using System.Security.Cryptography;
using DotNetEnv;
using System.Text;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRouting();

// Load environment variables
Env.Load();

// Use environment variables for AWS configuration
var awsAccessKeyId = Environment.GetEnvironmentVariable("AWS_ACCESS_KEY_ID");
var awsSecretAccessKey = Environment.GetEnvironmentVariable("AWS_SECRET_ACCESS_KEY");
var awsRegion = Environment.GetEnvironmentVariable("AWS_REGION");

var s3Client = new AmazonS3Client(awsAccessKeyId, awsSecretAccessKey, Amazon.RegionEndpoint.GetBySystemName(awsRegion));

var app = builder.Build();

app.MapGet("/{org}.git/info/refs", async (HttpContext ctx, string org) =>
{
	ctx.Response.ContentType = "application/x-git-upload-pack-advertisement";

	var response = new MemoryStream();
	await WritePacketLine(response, "# service=git-upload-pack\n");
	await WriteFlushPacket(response);

	// In real implementation, you'd then write actual refs here
	await ctx.Response.Body.WriteAsync(response.ToArray());
});

app.MapGet("/info/refs", async (HttpContext ctx) =>
{
	var query = ctx.Request.Query;
	if (query["service"] != "git-receive-pack")
	{
		ctx.Response.StatusCode = 403;
		await ctx.Response.WriteAsync("Unsupported service");
		return;
	}

	ctx.Response.ContentType = "application/x-git-receive-pack-advertisement";

	var response = new MemoryStream();

	// 1. Service header
	await WritePacketLine(response, "# service=git-receive-pack\n");
	await WriteFlushPacket(response);

	// 2. Refs - for example, advertise one ref that can be pushed to
	string headSha = "0123456789abcdef0123456789abcdef01234567"; // Fake HEAD commit
	string refName = "refs/heads/main";
	string capabilities = "report-status delete-refs side-band-64k ofs-delta";

	await WritePacketLine(response, $"{headSha} {refName}\0{capabilities}\n");

	// 3. Flush
	await WriteFlushPacket(response);

	await ctx.Response.Body.WriteAsync(response.ToArray());
});

app.MapPost("/git-receive-pack", async (HttpContext ctx) =>
{
	// Check for Authorization header
	if (!ctx.Request.Headers.TryGetValue("Authorization", out var authHeader) || !authHeader.ToString().StartsWith("Basic "))
	{
		// Respond with 401 to prompt the client to resend with credentials
		ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
		await ctx.Response.WriteAsync("Missing or invalid Authorization header.");
		return;
	}

	// Process the request with the provided credentials
	var encodedCredentials = authHeader.ToString().Substring("Basic ".Length).Trim();
	var credentials = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encodedCredentials));
	var parts = credentials.Split(':');
	var tenantId = parts[0]; // Use the username as the tenant ID
	var token = parts.Length > 1 ? parts[1] : null;

	// Sanitize tenantId
	if (tenantId.Length > 63 || !System.Text.RegularExpressions.Regex.IsMatch(tenantId, @"^[a-z0-9]([-a-z0-9]*[a-z0-9])?$"))
	{
		ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
		await ctx.Response.WriteAsync("Invalid tenant ID. Must be 1-63 characters long and contain only lowercase letters, numbers, and hyphens.");
		return;
	}

	var bucketName = tenantId.ToLower();

	try
	{
		// Check if the bucket exists
		var listResponse = await s3Client.ListBucketsAsync();
		var bucketExists = listResponse.Buckets.Any(b => b.BucketName == bucketName);

		if (!bucketExists)
		{
			// Generate a new token
			token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
			Console.WriteLine($"[Token] Generated token for '{tenantId}': {token}");

			// Create the bucket and store the token
			await s3Client.PutBucketAsync(new PutBucketRequest { BucketName = bucketName });
			var tokenPutRequest = new PutObjectRequest
			{
				BucketName = bucketName,
				Key = "token.txt",
				ContentBody = token
			};
			await s3Client.PutObjectAsync(tokenPutRequest);

			// Return the token to the client
			ctx.Response.ContentType = "application/json";
			await ctx.Response.WriteAsync(JsonConvert.SerializeObject(new { token }));
			return;
		}

		// If the bucket exists, verify the token
		if (token != null)
		{
			var tokenGetRequest = new GetObjectRequest
			{
				BucketName = bucketName,
				Key = "token.txt"
			};
			using var tokenResponse = await s3Client.GetObjectAsync(tokenGetRequest);
			using var reader = new StreamReader(tokenResponse.ResponseStream);
			var storedToken = await reader.ReadToEndAsync();

			if (token != storedToken)
			{
				ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
				await ctx.Response.WriteAsync("Invalid token.");
				return;
			}
		}
		else
		{
			ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
			await ctx.Response.WriteAsync("Token required.");
			return;
		}
	}
	catch (Exception ex)
	{
		Console.WriteLine($"[S3] Error: {ex.Message}");
		ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
		await ctx.Response.WriteAsync("Error processing request.");
		return;
	}

	// Proceed with the existing logic if the token is valid
	var tempPath = Path.Combine("/tmp", $"{tenantId}-push.pack");
	Directory.CreateDirectory("/tmp");
	using var fs = new FileStream(tempPath, FileMode.Create);
	await ctx.Request.Body.CopyToAsync(fs);

	Console.WriteLine($"[Push] Received pack from '{tenantId}' at '{tempPath}'");

	// Unpack and inspect the contents
	var unpackDir = Path.Combine("/tmp", $"{tenantId}-repo");
	Directory.CreateDirectory(unpackDir);

	var psi = new ProcessStartInfo("git", $"init --bare {unpackDir}")
	{
		RedirectStandardOutput = true,
		RedirectStandardError = true
	};
	Process.Start(psi)?.WaitForExit();

	var unpack = new ProcessStartInfo("git", $"unpack-objects -r < {tempPath}")
	{
		WorkingDirectory = unpackDir,
		FileName = "/bin/bash",
		Arguments = $"-c \"git unpack-objects -r < {tempPath}\"",
		RedirectStandardOutput = true,
		RedirectStandardError = true
	};
	var proc = Process.Start(unpack);
	proc?.WaitForExit();

	Console.WriteLine($"[Push] Unpacked pack file for '{tenantId}'");

	// JSON parsing logic
	try
	{
		var configJson = File.ReadAllText(Path.Combine(unpackDir, "config.json"));
		var config = JsonConvert.DeserializeObject<ProxyConfig>(configJson);
		// Store config.json in S3
		var putRequest = new PutObjectRequest
		{
			BucketName = bucketName,
			Key = "config.json",
			ContentBody = configJson
		};
		await s3Client.PutObjectAsync(putRequest);
		Console.WriteLine($"[S3] Stored config.json in bucket '{bucketName}'");
	}
	catch (JsonException jsonEx)
	{
		Console.WriteLine($"[JSON] Parsing error: {jsonEx.Message}");
		ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
		await ctx.Response.WriteAsync("Error parsing config.json.");
		return;
	}

	//ctx.Response.ContentType = "application/x-git-receive-pack-result";
	//await WriteFlushPacket(response);
	//await ctx.Response.WriteAsync("0000");


	ctx.Response.ContentType = "application/x-git-upload-pack-advertisement";

	var response = new MemoryStream();
	await WritePacketLine(response, "# service=git-upload-pack\n");
	await WriteFlushPacket(response);

	// In real implementation, you'd then write actual refs here
	await ctx.Response.Body.WriteAsync(response.ToArray());
});

static async Task WritePacketLine(Stream stream, string line)
{
    var content = Encoding.UTF8.GetBytes(line);
    var length = content.Length + 4; // Total packet line length including the prefix
    var lengthStr = length.ToString("x4"); // 4-digit hex, lower-case
    var prefix = Encoding.ASCII.GetBytes(lengthStr);
    await stream.WriteAsync(prefix);
    await stream.WriteAsync(content);
}

static async Task WriteFlushPacket(Stream stream)
{
    await stream.WriteAsync(Encoding.ASCII.GetBytes("0000"));
}

//app.Run("http://0.0.0.0:5001");
app.Run();

