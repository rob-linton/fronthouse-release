using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;

var app = WebApplication.Create();

var gitRoot = Path.Combine(Directory.GetCurrentDirectory(), ".gitstore");
Directory.CreateDirectory(gitRoot);
Directory.CreateDirectory(Path.Combine(gitRoot, "refs", "heads"));
Directory.CreateDirectory(Path.Combine(gitRoot, "objects"));

app.MapGet("/{repo}.git/info/refs", async (HttpContext ctx, string repo) =>
{
	var service = ctx.Request.Query["service"];
	var allRefs = InMemoryGitRepoStore.Instance.GetAllRefs();

	if (service == "git-receive-pack")
	{
		ctx.Response.ContentType = "application/x-git-receive-pack-advertisement";
		var response = new MemoryStream();
		await WritePacketLine(response, "# service=git-receive-pack\n");
		await WriteFlushPacket(response);
		foreach (var entry in allRefs)
		{
			await WritePacketLine(response, $"{entry.Value} {entry.Key}\0report-status delete-refs side-band-64k\n");
			break;
		}
		await WriteFlushPacket(response);
		await ctx.Response.Body.WriteAsync(response.ToArray());
	}
	else if (service == "git-upload-pack")
	{
		ctx.Response.ContentType = "application/x-git-upload-pack-advertisement";
		var response = new MemoryStream();
		await WritePacketLine(response, "# service=git-upload-pack\n");
		await WriteFlushPacket(response);
		foreach (var entry in allRefs)
		{
			await WritePacketLine(response, $"{entry.Value} {entry.Key}\0multi_ack_detailed side-band-64k thin-pack\n");
			break;
		}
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
		var lenStr = Encoding.ASCII.GetString(lenBytes);
		if (int.TryParse(lenStr, System.Globalization.NumberStyles.HexNumber, null, out var len) && len > 4)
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
		var path = Path.Combine(gitRoot, refName.Replace("/", Path.DirectorySeparatorChar.ToString()));
		var dir = Path.GetDirectoryName(path);
		if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
		File.WriteAllText(path, newSha);
	}

	var response = new MemoryStream();
	await response.WriteAsync(BuildSidebandPktLine("unpack ok\n"));
	if (refName != null)
		await response.WriteAsync(BuildSidebandPktLine($"ok {refName}\n"));
	await response.WriteAsync(Encoding.ASCII.GetBytes("0000"));
	await ctx.Response.Body.WriteAsync(response.ToArray());
});

app.MapPost("/{repo}.git/git-upload-pack", async (HttpContext ctx, string repo) =>
{
	ctx.Response.ContentType = "application/x-git-upload-pack-result";
	var response = new MemoryStream();
	await WritePacketLine(response, "NAK\n");

	var sha = InMemoryGitRepoStore.Instance.GetAllRefs().Values.FirstOrDefault();
	if (sha != null)
	{
		var fakeCommit = new InMemoryGitRepo().PackFile;
		var packet = new byte[fakeCommit.Length + 1];
		packet[0] = 1;
		Buffer.BlockCopy(fakeCommit, 0, packet, 1, fakeCommit.Length);
		await WriteRawSidebandPacket(response, packet);
	}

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

static async Task WriteRawSidebandPacket(Stream stream, byte[] packet)
{
	var length = packet.Length + 4;
	var lengthStr = length.ToString("x4");
	await stream.WriteAsync(Encoding.ASCII.GetBytes(lengthStr));
	await stream.WriteAsync(packet);
}

static byte[] BuildSidebandPktLine(string line)
{
	var payload = Encoding.UTF8.GetBytes(line);
	var totalLength = payload.Length + 1 + 4;
	var lenStr = totalLength.ToString("x4");
	var pkt = new byte[totalLength];
	Encoding.ASCII.GetBytes(lenStr).CopyTo(pkt, 0);
	pkt[4] = 1; // side-band channel 1
	Buffer.BlockCopy(payload, 0, pkt, 5, payload.Length);
	return pkt;
}

// --- Repo Classes ---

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
