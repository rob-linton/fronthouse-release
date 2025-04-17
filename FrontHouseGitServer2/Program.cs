using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

var app = WebApplication.Create();

app.MapGet("/{repo}.git/info/refs", async (HttpContext ctx, string repo) =>
{
	var service = ctx.Request.Query["service"];
	var allRefs = InMemoryGitRepoStore.Instance.GetAllRefs();

	if (service == "git-upload-pack")
	{
		ctx.Response.ContentType = "application/x-git-upload-pack-advertisement";
		var response = new MemoryStream();
		await WritePacketLine(response, "# service=git-upload-pack\n");
		await WriteFlushPacket(response);

		if (allRefs.TryGetValue("refs/heads/master", out var sha) &&
			sha != "0000000000000000000000000000000000000000")
		{
			await WritePacketLine(response, $"{sha} refs/heads/master\0multi_ack_detailed side-band-64k thin-pack\n");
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

		var sha = allRefs.TryGetValue("refs/heads/master", out var refSha)
			? refSha
			: "0000000000000000000000000000000000000000";

		await WritePacketLine(response, $"{sha} refs/heads/master\0report-status delete-refs side-band-64k\n");

		await WriteFlushPacket(response);
		await ctx.Response.Body.WriteAsync(response.ToArray());
	}
	else
	{
		ctx.Response.StatusCode = 403;
		await ctx.Response.WriteAsync("Unsupported service");
	}
});

app.MapPost("/{repo}.git/git-receive-pack", async (HttpContext ctx, string repo) =>
{
	ctx.Response.ContentType = "application/x-git-receive-pack-result";

	using var buffer = new MemoryStream();
	await ctx.Request.Body.CopyToAsync(buffer);
	buffer.Position = 0;

	string refName = null, newSha = null;

	if (buffer.Length >= 4)
	{
		var lenBytes = new byte[4];
		buffer.Read(lenBytes, 0, 4);
		var len = Convert.ToInt32(Encoding.ASCII.GetString(lenBytes), 16);

		if (len > 4)
		{
			var lineBytes = new byte[len - 4];
			buffer.Read(lineBytes, 0, lineBytes.Length);
			var line = Encoding.UTF8.GetString(lineBytes);
			var parts = line.Split(' ');
			if (parts.Length >= 3)
			{
				newSha = parts[1];
				refName = parts[2].Split('\0')[0];
			}
		}
	}

	if (refName != null && newSha != null)
	{
		InMemoryGitRepoStore.Instance.SetRef(refName, newSha);
	}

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
		await WritePacketLine(inner, "0000\n");
		await WriteSidebandPacket(response, 1, inner.ToArray());
	}

	await WriteFlushPacket(response);
	byte[] t = response.ToArray();
	await ctx.Response.Body.WriteAsync(t);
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
