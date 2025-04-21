using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.IO;
using Amazon.S3;
using Amazon.S3.Model;
using System.Net.Http;
using DotNetEnv;
using FrontHouseGitServer2;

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

app.MapGet("/{repo}/info/refs", async (HttpContext ctx, string repo) =>
{
	var service = ctx.Request.Query["service"];
	var allRefs = InMemoryGitRepoStore.Instance.GetAllRefs();

	if (service == "git-upload-pack")
	{
		
		ctx.Response.ContentType = "application/x-git-upload-pack-advertisement";
		var response = new MemoryStream();
		await WritePacketLine(response, "# service=git-upload-pack\n");
		await WriteFlushPacket(response);

		if (allRefs.TryGetValue($"refs/heads/{repo}", out var sha) &&
			sha != "0000000000000000000000000000000000000000") 
		{
			await WritePacketLine(response, $"{sha} refs/heads/{repo}\0multi_ack_detailed side-band-64k thin-pack\n");
		}

		await WriteFlushPacket(response);
		await ctx.Response.Body.WriteAsync(response.ToArray());
	}
	else if (service == "git-receive-pack")
	{
		ctx.Response.ContentType = "application/x-git-receive-pack-advertisement";
		var response = new MemoryStream();
		await WritePacketLine(response, "# service=git-receive-pack\n");
		await WriteFlushPacket(response);

		var sha = allRefs.TryGetValue("refs/heads/{repo}", out var refSha)
			? refSha
			: "0000000000000000000000000000000000000000";

		await WritePacketLine(response, $"{sha} refs/heads/{repo}\0report-status delete-refs side-band-64k\n");

		await WriteFlushPacket(response);
		await ctx.Response.Body.WriteAsync(response.ToArray());
	}
	else
	{
		ctx.Response.StatusCode = 403;
		await ctx.Response.WriteAsync("Unsupported service");
	}
});

app.MapPost("/{tenantId}/git-receive-pack", async (HttpContext ctx, string tenantId) =>
{
	// Sanitize tenantId
	if (tenantId.Length > 63 || !Regex.IsMatch(tenantId, @"^[a-z0-9]([-a-z0-9]*[a-z0-9])?$"))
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
		string storedToken = string.Empty;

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
		}

		// Proceed with the existing logic
		var tempPath = Path.Combine("/tmp", $"{tenantId}-push.pack");
		Directory.CreateDirectory("/tmp");
		using var fs = new FileStream(tempPath, FileMode.Create);

		var buffer = new MemoryStream();
		var fullBuffer = new MemoryStream();

		await ctx.Request.Body.CopyToAsync(fullBuffer);

		buffer = Helper.ExtractPackFromBuffer(fullBuffer);

		//await ctx.Request.Body.CopyToAsync(fs);
		buffer.Position = 0;
		fullBuffer.Position = 0;

		await buffer.CopyToAsync(fs);
		await fs.FlushAsync();
		fs.Close();


		Console.WriteLine($"[Push] Received pack from '{tenantId}' at '{tempPath}'");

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

		using var inputStream = new FileStream(tempPath, FileMode.Open, FileAccess.Read);

		var unpackProcess = new Process
		{
			StartInfo = new ProcessStartInfo
			{
				FileName = "git",
				Arguments = "unpack-objects -r",
				WorkingDirectory = unpackDir,
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false
			}
		};

		unpackProcess.Start();

		// Pipe the pack file into stdin
		await inputStream.CopyToAsync(unpackProcess.StandardInput.BaseStream);
		unpackProcess.StandardInput.Close();

		string stdout = await unpackProcess.StandardOutput.ReadToEndAsync();
		string stderr = await unpackProcess.StandardError.ReadToEndAsync();

		unpackProcess.WaitForExit();

		Console.WriteLine($"[unpack stdout] {stdout}");
		Console.WriteLine($"[unpack stderr] {stderr}");


		Console.WriteLine($"[Push] Unpacked pack file for '{tenantId}'");

		//
		// delete the pack file
		try
		{
			//File.Delete(tempPath);
		}
		catch { }

		

		ctx.Response.ContentType = "application/x-git-receive-pack-result";

		//using var buffer = new MemoryStream();
		//await ctx.Request.Body.CopyToAsync(buffer);
		//buffer.Position = 0;

		string refName = string.Empty, newSha = string.Empty;

		if (fullBuffer.Length >= 4)
		{
			var lenBytes = new byte[4];
			fullBuffer.Read(lenBytes, 0, 4);
			var len = Convert.ToInt32(Encoding.ASCII.GetString(lenBytes), 16);

			if (len > 4)
			{
				var lineBytes = new byte[len - 4];
				fullBuffer.Read(lineBytes, 0, lineBytes.Length);
				var line = Encoding.UTF8.GetString(lineBytes);
				var parts = line.Split(' ');
				if (parts.Length >= 3)
				{
					newSha = parts[1] ?? string.Empty;
					refName = parts[2].Split('\0')[0] ?? string.Empty;
				}
			}
		}

		fullBuffer.Dispose();
		buffer.Dispose();

		if (!string.IsNullOrEmpty(refName) && !string.IsNullOrEmpty(newSha))
		{
			InMemoryGitRepoStore.Instance.SetRef(tenantId, newSha);
		}

		if (!string.IsNullOrEmpty(refName) && !string.IsNullOrEmpty(newSha) && refName.StartsWith("refs/heads/"))
		{
			string refPath = Path.Combine(unpackDir, refName.Replace('/', Path.DirectorySeparatorChar));
			Directory.CreateDirectory(Path.GetDirectoryName(refPath)!);
			await File.WriteAllTextAsync(refPath, newSha + "\n");

			Console.WriteLine($"[Git] Updated ref '{refName}' to {newSha}");
		}

		// --
		// Additional logic for handling unpacked objects can be added here
		// ---------------------------------------------------------------------------
		string configJson = await Helper.ExtractConfigJsonWithGit(unpackDir) ?? string.Empty;
		// ---------------------------------------------------------------------------

		var response = new MemoryStream();

		// Write "unpack ok" as a pkt-line, then wrap it in side-band
		using (var inner = new MemoryStream())
		{
			await WritePacketLine(inner, "unpack ok\n");
			await WriteSidebandPacket(response, 1, inner.ToArray());
			// await WriteSidebandPacket(response, 1, "unpack ok\n");
		}

		using (var inner = new MemoryStream())
		{
			await WritePacketLine(inner, $"ok {refName}\n");
			await WriteSidebandPacket(response, 1, inner.ToArray());
		}

		using (var inner = new MemoryStream())
		{
			//await WritePacketLine(inner, "0000\n");
			await WriteFlushPacket(inner);
			await WriteSidebandPacket(response, 1, inner.ToArray());
		}

		await WriteFlushPacket(response);
		byte[] t = response.ToArray();
		await ctx.Response.Body.WriteAsync(t);
	}
	catch (Exception ex)
	{
		Console.WriteLine($"[Error] {ex.Message}");
		ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
		await ctx.Response.WriteAsync("Error processing request.");
		return;
	}
});


app.MapPost("/{repo}.git/git-upload-pack", async (HttpContext ctx, string repo) =>
{
	ctx.Response.ContentType = "application/x-git-upload-pack-result";
	var gitRepo = new InMemoryGitRepo();
	var response = new MemoryStream();
	await WritePacketLine(response, "NAK\n");

	var pack = gitRepo.PackFile;
	var packet = new byte[pack.Length + 1];
	packet[0] = 1;
	Buffer.BlockCopy(pack, 0, packet, 1, pack.Length);

	await WriteRawSidebandPacket(response, packet);
	await WriteFlushPacket(response);
	await ctx.Response.Body.WriteAsync(response.ToArray());
});

app.Run("http://localhost:5000");

// --- Helpers ---
static async Task WritePacketLine(Stream stream, string line)
{
	var content = Encoding.UTF8.GetBytes(line);
	var length = content.Length + 4;
	var lengthStr = length.ToString("x4");
	await stream.WriteAsync(Encoding.ASCII.GetBytes(lengthStr));
	await stream.WriteAsync(content);
}

static async Task WriteFlushPacket(Stream stream)
{
	await stream.WriteAsync(Encoding.ASCII.GetBytes("0000"));
}

static async Task WriteSidebandPacket(Stream stream, byte band, byte[] contentBytes)
{
	//var contentBytes = Encoding.UTF8.GetBytes(content);
	var packet = new byte[contentBytes.Length + 1];
	packet[0] = band;
	Buffer.BlockCopy(contentBytes, 0, packet, 1, contentBytes.Length);
	var length = packet.Length + 4;
	var lengthStr = length.ToString("x4");
	await stream.WriteAsync(Encoding.ASCII.GetBytes(lengthStr));
	await stream.WriteAsync(packet);
}

static async Task WriteRawSidebandPacket(Stream stream, byte[] packet)
{
	var length = packet.Length + 4;
	var lengthStr = length.ToString("x4");
	await stream.WriteAsync(Encoding.ASCII.GetBytes(lengthStr));
	await stream.WriteAsync(packet);
}

// --- Git Repo Mock ---
class InMemoryGitRepo
{
	public byte[] PackFile { get; private set; }

	public InMemoryGitRepo()
	{
		PackFile = CreateEmptyPack();
	}

	private byte[] CreateEmptyPack()
	{
		var header = new byte[] {
			(byte)'P', (byte)'A', (byte)'C', (byte)'K', 0, 0, 0, 2, 0, 0, 0, 0
		};
		using var sha1 = System.Security.Cryptography.SHA1.Create();
		var digest = sha1.ComputeHash(header);
		var pack = new byte[header.Length + digest.Length];
		Buffer.BlockCopy(header, 0, pack, 0, header.Length);
		Buffer.BlockCopy(digest, 0, pack, header.Length, digest.Length);
		return pack;
	}
}

class InMemoryGitRepoStore
{
	private static readonly Lazy<InMemoryGitRepoStore> _instance = new(() => new InMemoryGitRepoStore());
	public static InMemoryGitRepoStore Instance => _instance.Value;
	private readonly Dictionary<string, string> _refs = new();
	public void SetRef(string name, string sha) => _refs[name] = sha;
	public Dictionary<string, string> GetAllRefs() => new(_refs);
}


