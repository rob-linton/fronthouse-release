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
var mainBucketName = Environment.GetEnvironmentVariable("MAIN_BUCKET_NAME");

var s3Client = new AmazonS3Client(awsAccessKeyId, awsSecretAccessKey, Amazon.RegionEndpoint.GetBySystemName(awsRegion));

var app = builder.Build();

app.MapGet("/{org}/info/refs", async (HttpContext ctx, string org) =>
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
	//string capabilities = "report-status delete-refs ofs-delta";

	await WritePacketLine(response, $"{headSha} {refName}\0{capabilities}\n");

	// 3. Flush
	await WriteFlushPacket(response);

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
	//string capabilities = "report-status delete-refs ofs-delta";

	await WritePacketLine(response, $"{headSha} {refName}\0{capabilities}\n");

	// 3. Flush
	await WriteFlushPacket(response);

	await ctx.Response.Body.WriteAsync(response.ToArray());
});

app.MapPost("/{tenantId}/git-receive-pack", async (HttpContext ctx, string tenantId) =>
{
	// Sanitize tenantId
	if (tenantId.Length > 63 || !System.Text.RegularExpressions.Regex.IsMatch(tenantId, @"^[a-z0-9]([-a-z0-9]*[a-z0-9])?$"))
	{
		ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
		await ctx.Response.WriteAsync("Invalid tenant ID. Must be 1-63 characters long and contain only lowercase letters, numbers, and hyphens.");
		return;
	}

	var tenantFolder = tenantId.ToLower();

	try
	{
		// Check if the main bucket exists
		var listResponse = await s3Client.ListBucketsAsync();
		var mainBucketExists = listResponse.Buckets.Any(b => b.BucketName == mainBucketName);

		if (!mainBucketExists)
		{
			ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
			await ctx.Response.WriteAsync("Main bucket does not exist.");
			return;
		}

		// Check if the tenant folder exists by attempting to get the token
		var tokenGetRequest = new GetObjectRequest
		{
			BucketName = mainBucketName,
			Key = $"{tenantFolder}/token.txt"
		};

		bool folderExists = true;
		string storedToken = null;

		try
		{
			using var tokenResponse = await s3Client.GetObjectAsync(tokenGetRequest);
			using var reader = new StreamReader(tokenResponse.ResponseStream);
			storedToken = await reader.ReadToEndAsync();
		}
		catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
		{
			// If the token file is not found, assume the folder does not exist
			folderExists = false;
		}

		if (folderExists)
		{
			// Check for X-Access-Token header
			if (!ctx.Request.Headers.TryGetValue("X-Access-Token", out var accessToken))
			{
				ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
				await ctx.Response.WriteAsync("Invalid token.");
				return;
			}

			if (accessToken != storedToken)
			{
				ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
				await ctx.Response.WriteAsync("Invalid token.");
				return;
			}
		}
		else
		{
			// Generate a new token
			storedToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
			Console.WriteLine($"[Token] Generated token for '{tenantId}': {storedToken}");
/*
			// Store the token in the new folder
			var tokenPutRequest = new PutObjectRequest
			{
				BucketName = mainBucketName,
				Key = $"{tenantFolder}/token.txt",
				ContentBody = storedToken
			};
			await s3Client.PutObjectAsync(tokenPutRequest);
*/
		}

		// Proceed with the existing logic
		var tempPath = Path.Combine("/tmp", $"{tenantId}-push.pack");
		Directory.CreateDirectory("/tmp");
		using var fs = new FileStream(tempPath, FileMode.Create);
		await ctx.Request.Body.CopyToAsync(fs);
		
		// added rjl
		await fs.FlushAsync();
		fs.Close();

		Console.WriteLine($"[Push] Received pack from '{tenantId}' at '{tempPath}'");

		// ----------------------------------------------------------------------------------------
		// debugging
		// Ensure the response logic is retained
		ctx.Response.ContentType = "application/x-git-receive-pack-result";

		var stream = new MemoryStream();
		await WritePacketLine(stream, "unpack ok\n");
		await WritePacketLine(stream, "ok refs/heads/main\n"); // match your ref
		await WriteFlushPacket(stream);

		await ctx.Response.Body.WriteAsync(stream.ToArray());

		return;
		// ----------------------------------------------------------------------------------------

		// Unpack and inspect the contents
		var unpackDir = Path.Combine("/tmp", $"{tenantId}-repo");
		Directory.CreateDirectory(unpackDir);

		// Initialize a bare repository
		var initProcess = new ProcessStartInfo("git", $"init --bare {unpackDir}")
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false
		};
		Process.Start(initProcess)?.WaitForExit();

		// Unpack objects
		var unpackProcess = new ProcessStartInfo("git", $"unpack-objects -r < {tempPath}")
		{
			WorkingDirectory = unpackDir,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false
		};
		Process.Start(unpackProcess)?.WaitForExit();

		Console.WriteLine($"[Push] Unpacked pack file for '{tenantId}'");

		// JSON parsing logic
		try
		{
			var configJson = File.ReadAllText(Path.Combine(unpackDir, "config.json"));
			var config = JsonConvert.DeserializeObject<ProxyConfig>(configJson);
			// Store config.json in S3
			var putRequest = new PutObjectRequest
			{
				BucketName = mainBucketName,
				Key = $"{tenantFolder}/config.json",
				ContentBody = configJson
			};
			await s3Client.PutObjectAsync(putRequest);
			Console.WriteLine($"[S3] Stored config.json in folder '{tenantFolder}' of bucket '{mainBucketName}'");
		}
		catch (JsonException jsonEx)
		{
			Console.WriteLine($"[JSON] Parsing error: {jsonEx.Message}");
			ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
			await ctx.Response.WriteAsync("Error parsing config.json.");
			return;
		}

		// Ensure the response logic is retained
		ctx.Response.ContentType = "application/x-git-upload-pack-advertisement";
		var response = new MemoryStream();
		await WriteFlushPacket(response);
		await ctx.Response.Body.WriteAsync(response.ToArray());
	}
	catch (Exception ex)
	{
		Console.WriteLine($"[S3] Error: {ex.Message}");
		ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
		await ctx.Response.WriteAsync("Error processing request.");
		return;
	}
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

