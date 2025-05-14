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
using FluentValidation.Results;
using FrontHouseClient.Models.Config;
using Newtonsoft.Json;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRouting();

// Load environment variables
Env.Load();

// Use environment variables for AWS configuration
var awsAccessKeyId = Environment.GetEnvironmentVariable("GIT_AWS_ACCESS_KEY_ID");
var awsSecretAccessKey = Environment.GetEnvironmentVariable("GIT_AWS_SECRET_ACCESS_KEY");
var awsRegion = Environment.GetEnvironmentVariable("GIT_AWS_REGION");
var mainBucketName = Environment.GetEnvironmentVariable("GIT_MAIN_BUCKET_NAME");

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
		await Helper.WritePacketLine(response, "# service=git-upload-pack\n");
		await Helper.WriteFlushPacket(response);

		if (allRefs.TryGetValue($"refs/heads/{repo}", out var sha) &&
			sha != "0000000000000000000000000000000000000000") 
		{
			await Helper.WritePacketLine(response, $"{sha} refs/heads/{repo}\0multi_ack_detailed side-band-64k thin-pack\n");
		}

		await Helper.WriteFlushPacket(response);
		await ctx.Response.Body.WriteAsync(response.ToArray());
	}
	else if (service == "git-receive-pack")
	{
		ctx.Response.ContentType = "application/x-git-receive-pack-advertisement";
		var response = new MemoryStream();
		await Helper.WritePacketLine(response, "# service=git-receive-pack\n");
		await Helper.WriteFlushPacket(response);

		var sha = allRefs.TryGetValue("refs/heads/{repo}", out var refSha)
			? refSha
			: "0000000000000000000000000000000000000000";

		await Helper.WritePacketLine(response, $"{sha} refs/heads/{repo}\0report-status delete-refs side-band-64k\n");

		await Helper.WriteFlushPacket(response);
		await ctx.Response.Body.WriteAsync(response.ToArray());
	}
	else
	{
		await Helper.WriteGitErrorSideBand(ctx, "Unsupported service");
	}
});

app.MapPost("/{tenantId}/git-receive-pack", async (HttpContext ctx, string tenantId) =>
{
#if DEBUG
	// get the system temp dir
	var tempDir = "C:\\tmp";
#else
	// get the system temp dir
	var tempDir = Path.GetTempPath();
#endif


	Console.WriteLine($"[TempDir] {tempDir}");

	string[] bits = tenantId.Split(':');
	tenantId = bits[0];
	string token = bits.Length > 1 ? bits[1] : string.Empty;

	//Console.WriteLine( $"AUTH {tenantId}:{token}");
	// Sanitize tenantId
	if (tenantId.Length > 63 || !Regex.IsMatch(tenantId, @"^[a-z0-9]([-a-z0-9]*[a-z0-9])?$"))
	{
		await Helper.WriteGitErrorSideBand(ctx, "Invalid tenant ID. Must be 1-63 characters long and contain only lowercase letters, numbers, and hyphens.");
		return;
	}

	var tenantFolder = tenantId.ToLower();
	string tempPath = string.Empty;
	string unpackDir = string.Empty;
	string checkoutDir = string.Empty;
	try
	{
		// Check if the main bucket exists
		var listResponse = await s3Client.ListBucketsAsync();
		var mainBucketExists = listResponse.Buckets.Any(b => b.BucketName == mainBucketName);

		if (!mainBucketExists)
		{
			await Helper.WriteGitErrorSideBand(ctx, "Main bucket does not exist.");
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

		bool tokenGenerated = false;
		if (folderExists)
		{
			// Check for X-Access-Token header
			if (token == "")
			{
				await Helper.WriteGitErrorSideBand(ctx, "Missing or invalid X-Access-Token.");
				return;
			}

			if (token != storedToken)
			{
				await Helper.WriteGitErrorSideBand(ctx, "Missing or invalid X-Access-Token.");
				return;
			}

		}
		else
		{
			// Generate a new token
			storedToken = Helper.GenerateToken(32);
			Console.WriteLine($"[Token] Generated token for '{tenantId}': {storedToken}");
			tokenGenerated = true;

			// Store the token in the S3 bucket
			var tokenPutRequest = new PutObjectRequest
			{
				BucketName = mainBucketName,
				Key = $"{tenantFolder}/token.txt",
				ContentBody = storedToken,
				ContentType = "text/plain"
			};

			try
			{
				await s3Client.PutObjectAsync(tokenPutRequest);
				Console.WriteLine($"[S3] Stored token for '{tenantId}' in S3 bucket");
			}
			catch (AmazonS3Exception e)
			{
				Console.WriteLine($"[Error] Failed to store token: {e.Message}");
				ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
				await ctx.Response.WriteAsync("Error storing token.");
				return;
			}
		}

		if (tokenGenerated)
		{
			await Helper.WriteGitLogSideBandSeperator(ctx);
			await Helper.WriteGitLogSideBand(ctx, $"[Token] Generated token for '{tenantId}': {storedToken}");
			await Helper.WriteGitLogSideBand(ctx, $"Please record this for future access to this tenant");
			await Helper.WriteGitLogSideBand(ctx, $"Append onto the tenant name. eg.");
			await Helper.WriteGitLogSideBand(ctx, $"git push https://git.example.invalid/{tenantId}:{storedToken}");
			//await Helper.WriteGitLogSideBandSeperator(ctx);
		}

		// Proceed with the existing logic
		tempPath = Path.Combine(tempDir, $"{tenantId}-push.pack");
		Directory.CreateDirectory(tempDir);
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
		unpackDir = Path.Combine(tempDir, $"{tenantId}-repo");
		Directory.CreateDirectory(unpackDir);

		// Initialize a bare repository
		var configProcess = new ProcessStartInfo("git", $"config --global init.defaultBranch main")
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false
		};
		Process.Start(configProcess)?.WaitForExit();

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

		// Re-add the original logic to parse refName and newSha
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

		// Continue with existing logic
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

		// Ensure HEAD points to main
		string headPath = Path.Combine(unpackDir, "HEAD");
		if (!File.Exists(headPath) || (await File.ReadAllTextAsync(headPath)).Trim() != "ref: refs/heads/main")
		{
			await File.WriteAllTextAsync(headPath, "ref: refs/heads/main\n");
		}

		// Checkout the repository to a temporary directory
		checkoutDir = Path.Combine(tempDir, $"{tenantId}-checkout");
		Directory.CreateDirectory(checkoutDir);

		var checkoutProcess = new Process
		{
			StartInfo = new ProcessStartInfo
			{
				FileName = "git",
				Arguments = $"--work-tree={checkoutDir} checkout -f main -- .",
				WorkingDirectory = unpackDir,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false
			}
		};

		checkoutProcess.Start();
		string checkoutStdout = await checkoutProcess.StandardOutput.ReadToEndAsync();
		string checkoutStderr = await checkoutProcess.StandardError.ReadToEndAsync();
		checkoutProcess.WaitForExit();

		Console.WriteLine($"[checkout stdout] {checkoutStdout}");
		Console.WriteLine($"[checkout stderr] {checkoutStderr}");

		// Upload all files recursively to S3, preserving folder structure, excluding config.json
		var files = Directory.GetFiles(checkoutDir, "*", SearchOption.AllDirectories);
		foreach (var filePath in files)
		{
			var relativePath = Path.GetRelativePath(checkoutDir, filePath).Replace("\\", "/"); // Normalize path for S3

			// Skip config.json as it's handled separately
			if (relativePath.Equals("config.json", StringComparison.OrdinalIgnoreCase))
				continue;

			var fileContent = await File.ReadAllBytesAsync(filePath);

			var putRequest = new PutObjectRequest
			{
				BucketName = mainBucketName,
				Key = $"{tenantFolder}/{relativePath}",
				InputStream = new MemoryStream(fileContent),
				ContentType = "application/octet-stream"
			};

			try
			{
				await s3Client.PutObjectAsync(putRequest);
				Console.WriteLine($"[S3] Uploaded '{relativePath}' for '{tenantId}'");
			}
			catch (AmazonS3Exception e)
			{
				Console.WriteLine($"[Error] Failed to upload '{relativePath}': {e.Message}");
				ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
				await ctx.Response.WriteAsync($"Error uploading '{relativePath}'.");
				return;
			}
		}

		// ---------------------------------------------------------------------------
		string configJson = await Helper.ExtractConfigJsonWithGit(unpackDir) ?? string.Empty;
		(bool IsValid, IList<ValidationFailure> Errors, IList<string> Passed) = ConfigValidator.ValidateConfigFile(configJson);
		if (!IsValid)
		{
			await Helper.WriteGitLogSideBandSeperator(ctx);
			await Helper.WriteGitLogSideBand(ctx, $"[Config] Invalid config.json for '{tenantId}'");
			await Helper.WriteGitLogSideBand(ctx, $"[Config] Errors:");
			foreach (var error in Errors)
			{
				await Helper.WriteGitLogSideBand(ctx, $"[Config] {error.ErrorMessage}");
			}
			await Helper.WriteGitLogSideBandSeperator(ctx);
			await Helper.WriteGitErrorSideBand(ctx, "Please correct these errors and push your config.json again");
			return;
		}
		else
		{
			await Helper.WriteGitLogSideBandSeperator(ctx);
			foreach (var p in Passed)
			{
				await Helper.WriteGitLogSideBand(ctx, $"[Config] {p}");
			}
			await Helper.WriteGitLogSideBandSeperator(ctx);
		}
		// ---------------------------------------------------------------------------

		// Write the config.json to the S3 bucket
		if (!string.IsNullOrEmpty(configJson))
		{
			var putRequest = new PutObjectRequest
			{
				BucketName = mainBucketName,
				Key = $"{tenantFolder}/config.json",
				ContentBody = configJson,
				ContentType = "application/json"
			};

			try
			{
				await s3Client.PutObjectAsync(putRequest);
				Console.WriteLine($"[S3] Uploaded config.json for '{tenantId}'");
			}
			catch (AmazonS3Exception e)
			{
				Console.WriteLine($"[Error] Failed to upload config.json: {e.Message}");
				ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
				await ctx.Response.WriteAsync("Error uploading config.json.");
				return;
			}
		}

		var response = new MemoryStream();

		// Write "unpack ok" as a pkt-line, then wrap it in side-band
		using (var inner = new MemoryStream())
		{
			await Helper.WritePacketLine(inner, "unpack ok\n");
			await Helper.WriteSidebandPacket(response, 1, inner.ToArray());
			// await WriteSidebandPacket(response, 1, "unpack ok\n");
		}

		using (var inner = new MemoryStream())
		{
			await Helper.WritePacketLine(inner, $"ok {refName}\n");
			await Helper.WriteSidebandPacket(response, 1, inner.ToArray());
		}

		using (var inner = new MemoryStream())
		{
			//await WritePacketLine(inner, "0000\n");
			await Helper.WriteFlushPacket(inner);
			await Helper.WriteSidebandPacket(response, 1, inner.ToArray());
		}

		await Helper.WriteFlushPacket(response);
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
	finally
	{
		//
		// delete the pack file
		try
		{
			File.Delete(tempPath);
		}
		catch { }

		// delete the entire unpackDir directory
		// and its contents
		try
		{
			//Helper.ClearReadOnlyAttributes(unpackDir);
			//Directory.Delete(unpackDir, true);
		}
		catch { }

		// unpackDir
		try
		{
			//Directory.Delete(checkoutDir, true);
		}
		catch { }
	}
});


app.MapPost("/{repo}/git-upload-pack", async (HttpContext ctx, string repo) =>
{
	ctx.Response.ContentType = "application/x-git-upload-pack-result";
	var gitRepo = new InMemoryGitRepo();
	var response = new MemoryStream();
	await Helper.WritePacketLine(response, "NAK\n");

	var pack = gitRepo.PackFile;
	var packet = new byte[pack.Length + 1];
	packet[0] = 1;
	Buffer.BlockCopy(pack, 0, packet, 1, pack.Length);

	await Helper.WriteRawSidebandPacket(response, packet);
	await Helper.WriteFlushPacket(response);
	await ctx.Response.Body.WriteAsync(response.ToArray());
});

app.MapGet("/ping", async (HttpContext context) =>
{
	var response = new
	{
		ping = "pong"
	};


	context.Response.ContentType = "application/json";
	await context.Response.WriteAsync(JsonConvert.SerializeObject(response));
});

app.Run();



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


