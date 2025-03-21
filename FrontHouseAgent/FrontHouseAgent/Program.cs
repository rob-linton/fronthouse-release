using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Amazon;
using Amazon.Kinesis;
using Amazon.Kinesis.Model;
using Amazon.Runtime;
using DotNetEnv; // Import DotNetEnv for .env support

class Program
{
	// AWS Kinesis setup
	private static string? streamName;
	private static AmazonKinesisClient? kinesisClient;

	// Dictionary to track last read positions for each file
	static Dictionary<string, long> filePositions = new Dictionary<string, long>();

	static void Main()
	{
		Console.WriteLine($"FrontHouse Agent v1.0");

		const string mutexName = "Global\\LogMonitorKinesisAppMutex"; // Use 'Global\\' for system-wide mutex (Windows only)

		using (var mutex = new System.Threading.Mutex(false, mutexName, out bool createdNew))
		{
			if (!createdNew)
			{
				Console.WriteLine("Another instance is already running. Exiting...");
				return;
			}

			// Rest of your code inside the mutex block
			RunApplication();
		}
	}

	static void RunApplication()
	{
		// Load environment variables from .env file
		Env.Load();

		string logDirectory = Env.GetString("LOG_DIRECTORY", @"C:\default\path\to\logs"); // Fallback default path
		string fileExtension = Env.GetString("FILE_EXTENSION", "*.log");
		string awsRegion = Env.GetString("AWS_REGION", "us-east-1");
		streamName = Env.GetString("KINESIS_STREAM_NAME", "default-stream");

		// Load AWS credentials from .env
		string awsAccessKey = Env.GetString("AWS_ACCESS_KEY_ID", "");
		string awsSecretKey = Env.GetString("AWS_SECRET_ACCESS_KEY", "");
		string awsSessionToken = Env.GetString("AWS_SESSION_TOKEN", "");

		AWSCredentials credentials;
		if (!string.IsNullOrEmpty(awsAccessKey) && !string.IsNullOrEmpty(awsSecretKey))
		{
			credentials = new BasicAWSCredentials(awsAccessKey, awsSecretKey);
			if (!string.IsNullOrEmpty(awsSessionToken))
			{
				credentials = new SessionAWSCredentials(awsAccessKey, awsSecretKey, awsSessionToken);
			}
			kinesisClient = new AmazonKinesisClient(credentials, RegionEndpoint.GetBySystemName(awsRegion));
		}
		else
		{
			// If no credentials are found, use default AWS credentials provider (IAM, environment, etc.)
			kinesisClient = new AmazonKinesisClient(RegionEndpoint.GetBySystemName(awsRegion));
		}

		using (FileSystemWatcher watcher = new FileSystemWatcher())
		{
			watcher.Path = logDirectory;
			watcher.Filter = fileExtension;
			watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName;
			watcher.IncludeSubdirectories = false;
			watcher.EnableRaisingEvents = true;

			watcher.Changed += (sender, e) => ReadNewLines(e.FullPath);
			watcher.Created += (sender, e) => ReadNewLines(e.FullPath);

			// Initialize positions for existing files
			foreach (string file in Directory.GetFiles(logDirectory, fileExtension))
			{
				filePositions[file] = new FileInfo(file).Length;
			}

			Console.WriteLine($"Monitoring {logDirectory} for {fileExtension} file changes. Press Enter to exit.");
			Console.ReadLine();
		}
	}

	

	static async void ReadNewLines(string filePath)
	{
		try
		{
			// If file is newly created, start reading from the end
			if (!filePositions.ContainsKey(filePath))
				filePositions[filePath] = new FileInfo(filePath).Length;

			using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
			using (StreamReader reader = new StreamReader(fs, Encoding.UTF8))
			{
				fs.Seek(filePositions[filePath], SeekOrigin.Begin);
				string newLine;
				while ((newLine = reader.ReadLine()) != null)
				{
					Console.WriteLine($"[{Path.GetFileName(filePath)}] {newLine}");
					await SendToKinesis(filePath, newLine);
				}
				filePositions[filePath] = fs.Position; // Update last read position
			}
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Error reading {filePath}: {ex.Message}");
		}
	}

	static async Task SendToKinesis(string fileName, string logLine)
	{
		try
		{
			var request = new PutRecordRequest
			{
				StreamName = streamName,
				PartitionKey = Path.GetFileName(fileName), // Use file name as partition key
				Data = new MemoryStream(Encoding.UTF8.GetBytes(logLine))
			};

			var response = await kinesisClient!.PutRecordAsync(request);
			Console.WriteLine($"Sent to Kinesis | File: {fileName} | Sequence: {response.SequenceNumber}");
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Error sending to Kinesis: {ex.Message}");
		}
	}
}
