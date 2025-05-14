using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FrontHouseGitServer2
{
	public class Helper
	{
		public static async Task WriteGitErrorSideBand(HttpContext ctx, string errorMessage)
		{
			errorMessage = "\n----------------------------------------------------------------------------------\nERROR --> " + errorMessage + "\n----------------------------------------------------------------------------------\n";

			try
			{
				ctx.Response.StatusCode = StatusCodes.Status200OK;
				ctx.Response.ContentType = "application/x-git-receive-pack-result";
			}
			catch { }

			// Step 1: Write error message (side-band channel 3)
			var payload = Encoding.UTF8.GetBytes($"{errorMessage}\n");
			await WriteSidebandPacket(ctx.Response.Body, 3, payload);
		}

		public static async Task WriteGitLogSideBand(HttpContext ctx, string message)
		{
			message = "--> " + message;

			try
			{
				ctx.Response.StatusCode = StatusCodes.Status200OK;
				ctx.Response.ContentType = "application/x-git-receive-pack-result";
			}
			catch { }

			// Step 1: Write log message (side-band channel 2)
			var payload = Encoding.UTF8.GetBytes($"{message}\n");
			await WriteSidebandPacket(ctx.Response.Body, 2, payload);
		}

		public static async Task WriteGitLogSideBandSeperator(HttpContext ctx)
		{
			string message = "----------------------------------------------------------------------------------";

			try
			{
				ctx.Response.StatusCode = StatusCodes.Status200OK;
				ctx.Response.ContentType = "application/x-git-receive-pack-result";
			}
			catch { }

			// Step 1: Write log message (side-band channel 2)
			var payload = Encoding.UTF8.GetBytes($"{message}\n");
			await WriteSidebandPacket(ctx.Response.Body, 2, payload);
		}


		// --- Helpers ---
		public static async Task WritePacketLine(Stream stream, string line)
		{
			var content = Encoding.UTF8.GetBytes(line);
			var length = content.Length + 4;
			var lengthStr = length.ToString("x4");
			await stream.WriteAsync(Encoding.ASCII.GetBytes(lengthStr));
			await stream.WriteAsync(content);
		}

		
		public static async Task WriteFlushPacket(Stream stream)
		{
			await stream.WriteAsync(Encoding.ASCII.GetBytes("0000"));
		}

		public static async Task WriteSideBandFlushPacket(Stream stream, byte band = 2)
		{
			// 0005 + 1-byte stream code = valid 5-byte flush
			byte[] flushPkt = new byte[] {
		(byte)'0', (byte)'0', (byte)'0', (byte)'5',
		band
	};
			await stream.WriteAsync(flushPkt, 0, flushPkt.Length);
		}


		/*
		public static async Task WriteSidebandPacket(Stream stream, byte band, byte[] contentBytes)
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
		*/

		public static async Task WriteSidebandPacket(Stream stream, byte band, byte[] contentBytes)
		{
			if (contentBytes.Length > 65519)
				throw new ArgumentException("Content too large for side-band-64k (max 65519 bytes)");

			int totalLength = contentBytes.Length + 1 + 4; // 1 = stream code, 4 = header
			string lengthStr = totalLength.ToString("x4");

			await stream.WriteAsync(Encoding.ASCII.GetBytes(lengthStr), 0, 4);       // pkt-line header
			await stream.WriteAsync(new byte[] { band }, 0, 1);                      // stream code
			await stream.WriteAsync(contentBytes, 0, contentBytes.Length);          // payload
		}


		public static async Task WriteRawSidebandPacket(Stream stream, byte[] packet)
		{
			var length = packet.Length + 4;
			var lengthStr = length.ToString("x4");
			await stream.WriteAsync(Encoding.ASCII.GetBytes(lengthStr));
			await stream.WriteAsync(packet);
		}



		public static async Task<string?> ExtractConfigJsonWithGit(string repoPath)
		{
			var process = new Process
			{
				StartInfo = new ProcessStartInfo
				{
					FileName = "git",
					Arguments = "show refs/heads/main:config.json",
					WorkingDirectory = repoPath,
					RedirectStandardOutput = true,
					RedirectStandardError = true,
					UseShellExecute = false
				}
			};

			process.Start();

			string output = await process.StandardOutput.ReadToEndAsync();
			string error = await process.StandardError.ReadToEndAsync();

			process.WaitForExit();

			if (process.ExitCode == 0)
			{
				Console.WriteLine("[Git] config.json extracted successfully.");
				return output;
			}
			else
			{
				Console.WriteLine($"[Git] Failed to extract config.json. Error:\n{error}");
				return null;
			}
		}

		public static MemoryStream ExtractPackFromBuffer(Stream buffer)
		{
			buffer.Position = 0;

			using var temp = new MemoryStream();
			buffer.CopyTo(temp);
			byte[] data = temp.ToArray();

			// Find the start of the "PACK" header (ASCII bytes)
			byte[] packHeader = Encoding.ASCII.GetBytes("PACK");
			int packIndex = -1;

			for (int i = 0; i <= data.Length - packHeader.Length; i++)
			{
				bool match = true;
				for (int j = 0; j < packHeader.Length; j++)
				{
					if (data[i + j] != packHeader[j])
					{
						match = false;
						break;
					}
				}

				if (match)
				{
					packIndex = i;
					break;
				}
			}

			if (packIndex == -1)
				throw new InvalidDataException("PACK header not found in buffer.");

			// Copy from PACK onwards into a new MemoryStream
			var packOnly = new MemoryStream();
			packOnly.Write(data, packIndex, data.Length - packIndex);
			packOnly.Position = 0;

			return packOnly;
		}

		public static string GenerateToken(int length = 32)
		{
			const string chars = "abcdefghijklmnopqrstuvwxyz0123456789";
			Span<byte> randomBytes = stackalloc byte[length];
			RandomNumberGenerator.Fill(randomBytes);

			var token = new StringBuilder(length);
			foreach (var b in randomBytes)
			{
				token.Append(chars[b % chars.Length]);
			}
			return token.ToString();
		}

		public static void ClearReadOnlyAttributes(string directoryPath)
		{
			foreach (var file in Directory.GetFiles(directoryPath, "*", SearchOption.AllDirectories))
			{
				File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
			}

			foreach (var dir in Directory.GetDirectories(directoryPath, "*", SearchOption.AllDirectories))
			{
				File.SetAttributes(dir, File.GetAttributes(dir) & ~FileAttributes.ReadOnly);
			}
		}

	}
}
