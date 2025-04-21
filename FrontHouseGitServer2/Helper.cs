using System.Diagnostics;
using System.Text;

namespace FrontHouseGitServer2
{
	public class Helper
	{
		public static async Task<string?> ExtractConfigJsonWithGit(string repoPath)
		{
			var process = new Process
			{
				StartInfo = new ProcessStartInfo
				{
					FileName = "git",
					Arguments = "show refs/heads/master:config.json",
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
	}
}
