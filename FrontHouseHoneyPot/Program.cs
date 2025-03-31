using System.Net;
using System.Text;
using System.Collections.Concurrent;
using Amazon;
using Amazon.Kinesis;
using Amazon.Kinesis.Model;
using Amazon.Runtime;
using DotNetEnv;
using Newtonsoft.Json;
using Amazon.Runtime.Internal.Endpoints.StandardLibrary;
using System.Text.RegularExpressions;

public class HoneypotLogEntry
{
	public string Timestamp { get; set; } = string.Empty;
	public string Method { get; set; } = string.Empty;
	public string Url { get; set; } = string.Empty;
	public string SourceIp { get; set; } = string.Empty;
	public string UserAgent { get; set; } = string.Empty;
	public Dictionary<string, string> Headers { get; set; } = new();
	public Dictionary<string, string> QueryParams { get; set; } = new();
	public Dictionary<string, string> Cookies { get; set; } = new();
	public string Referrer { get; set; } = string.Empty;
	public string Protocol { get; set; } = string.Empty;
}

class Program
{
	static string? streamName;
	static AmazonKinesisClient? kinesisClient;

	class DeceptionProfile
	{
		public required string Server { get; set; }
		public required string XPoweredBy { get; set; }
		public required string[] CookieNames { get; set; }
		public required string HtmlFlavor { get; set; }
		public DateTime AssignedAt { get; set; }
	}

	static ConcurrentDictionary<string, DeceptionProfile> ipProfiles = new();
	static List<string> serverHeaders = new()
	{
		"Apache/2.4.41 (Ubuntu)", "nginx/1.18.0", "Microsoft-IIS/10.0",
		"LiteSpeed", "cloudflare", "Caddy", "Envoy", "Jetty(9.4.38)", "OpenResty/1.19.3.2"
	};
	static List<string> xPoweredByOptions = new()
	{
		"PHP/5.6.40", "ASP.NET", "Express", "Node.js", "Ruby on Rails"
	};
	static List<string[]> cookieSets = new()
	{
		new[] { "auth_token", "lang", "csrftoken" },
		new[] { "PHPSESSID", "locale", "secure_key" },
		new[] { "sessionid", "userpref", "csrf" }
	};
	static List<string> htmlFlavors = new() { "php", "dashboard", "json-api" };

	static readonly HashSet<string> InternalPaths = new(StringComparer.OrdinalIgnoreCase)
	{
		"/favicon.ico", "/robots.txt", "/js/main.js", "/css/style.css", "/charts.js"
	};

	static async Task Main(string[] args)
	{
		const string mutexName = "Global\\KinesisHoneypotWebServer";
		using var mutex = new System.Threading.Mutex(false, mutexName, out bool createdNew);
		if (!createdNew)
		{
			Console.WriteLine("Another instance is already running. Exiting...");
			return;
		}

		Env.Load();
		var port = int.Parse(Env.GetString("PORT", "5000"));
		var region = Env.GetString("AWS_REGION", "us-east-1");
		streamName = Env.GetString("KINESIS_STREAM_NAME", "default-stream");
		int headerRotationMinutes = int.Parse(Env.GetString("HEADER_ROTATION_MINUTES", "10"));

		var awsAccessKey = Env.GetString("AWS_ACCESS_KEY_ID", "");
		var awsSecretKey = Env.GetString("AWS_SECRET_ACCESS_KEY", "");
		var awsSessionToken = Env.GetString("AWS_SESSION_TOKEN", "");

		AWSCredentials credentials = (!string.IsNullOrEmpty(awsAccessKey) && !string.IsNullOrEmpty(awsSecretKey))
			? string.IsNullOrEmpty(awsSessionToken)
				? new BasicAWSCredentials(awsAccessKey, awsSecretKey)
				: new SessionAWSCredentials(awsAccessKey, awsSecretKey, awsSessionToken)
			: FallbackCredentialsFactory.GetCredentials();

		kinesisClient = new AmazonKinesisClient(credentials, RegionEndpoint.GetBySystemName(region));

		var builder = WebApplication.CreateBuilder(args);
		builder.WebHost.ConfigureKestrel(opts => opts.ListenAnyIP(port));

		var app = builder.Build();

		app.Run(async context =>
		{
			var request = context.Request;
			var connection = context.Connection;
			string ip = context.Request.Headers["X-Real-IP"].FirstOrDefault() ?? connection.RemoteIpAddress?.ToString() ?? "unknown";

			string url = $"{request.Path}{request.QueryString}".ToLower();

			var now = DateTime.UtcNow;
			var random = new Random(Guid.NewGuid().GetHashCode());

			await Task.Delay(random.Next(20, 300));

			string path = request.Path.ToString();
			if (!InternalPaths.Contains(path))
			{
				var logEntry = new HoneypotLogEntry
				{
					Timestamp = now.ToString("o"),
					Method = request.Method,
					Url = url,
					SourceIp = ip,
					UserAgent = request.Headers["User-Agent"].ToString(),
					Headers = request.Headers.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToString()),
					QueryParams = request.Query.ToDictionary(kvp => kvp.Key, kvp => kvp.Value.ToString()),
					Cookies = request.Cookies.ToDictionary(kvp => kvp.Key, kvp => kvp.Value),
					Referrer = request.Headers["Referer"].ToString(),
					Protocol = request.Protocol
				};

				string json = JsonConvert.SerializeObject(logEntry);
				await SendToKinesis(json, ip);
			}

			string ua = request.Headers["User-Agent"].ToString().ToLowerInvariant();
			if (ua.Contains("sqlmap") || ua.Contains("curl") || ua.Contains("nmap") || ua.Contains("nikto"))
			{
				context.Response.StatusCode = 429;
				await context.Response.WriteAsync("Too many requests");
				return;
			}

			if (!ipProfiles.TryGetValue(ip, out var profile) || (DateTime.UtcNow - profile.AssignedAt).TotalMinutes >= headerRotationMinutes)
			{
				profile = new DeceptionProfile
				{
					Server = serverHeaders[random.Next(serverHeaders.Count)],
					XPoweredBy = xPoweredByOptions[random.Next(xPoweredByOptions.Count)],
					CookieNames = cookieSets[random.Next(cookieSets.Count)],
					HtmlFlavor = htmlFlavors[random.Next(htmlFlavors.Count)],
					AssignedAt = now
				};
				ipProfiles[ip] = profile;
			}

			context.Response.Headers["Server"] = profile.Server;
			context.Response.Headers["X-Powered-By"] = profile.XPoweredBy;
			context.Response.Headers["Date"] = DateTime.UtcNow.ToString("r");
			foreach (var cookie in profile.CookieNames)
				context.Response.Headers.Append("Set-Cookie", $"{cookie}={Guid.NewGuid():N}; HttpOnly; Path=/");

			if (request.Path == "/favicon.ico")
			{
				context.Response.ContentType = "image/x-icon";
				await context.Response.Body.WriteAsync(new byte[] { 0x00 });
				return;
			}
			if (request.Path == "/robots.txt")
			{
				context.Response.ContentType = "text/plain";
				await context.Response.WriteAsync("User-agent: *\nDisallow: /admin\nDisallow: /login");
				return;
			}
			if (request.Path == "/admin")
			{
				context.Response.StatusCode = 401;
				context.Response.ContentType = "text/html";
				await context.Response.WriteAsync("<h1>401 Unauthorized</h1><p>Access denied</p>");
				return;
			}
			if (request.Path == "/login")
			{
				context.Response.ContentType = "text/html";
				await context.Response.WriteAsync(@"
                    <html><body><form method='POST'>
                    <input name='u' placeholder='Username' />
                    <input name='p' type='password' placeholder='Password' />
                    <button>Login</button></form></body></html>");
				return;
			}
			if (request.Path == "/.env")
			{
				context.Response.ContentType = "text/plain";
				await context.Response.WriteAsync("APP_KEY=base64:fakekey\nDB_PASSWORD=hunter2\n...");
				return;
			}

			context.Response.StatusCode = 200;
			switch (profile.HtmlFlavor)
			{
				case "php":
					context.Response.ContentType = "text/html";
					await context.Response.WriteAsync("<html><body><h1>Welcome to PHP Site</h1><p>Warning: session_start(): Cannot send session cookie</p><script src='/js/main.js'></script><link rel='stylesheet' href='/css/style.css'></body></html>");
					break;

				case "dashboard":
					context.Response.ContentType = "text/html";
					await context.Response.WriteAsync("<html><body><h1>Admin Dashboard</h1><div class='metrics'>Loading...</div><script src='/charts.js'></script></body></html>");
					break;

				case "json-api":
					context.Response.ContentType = "application/json";
					await context.Response.WriteAsync("{ \"status\": \"ok\", \"version\": \"1.0.3\" }");
					break;
			}
		});

		Console.WriteLine("🧱 Honeypot running on port " + Env.GetString("PORT", "5000"));
		await app.RunAsync();
	}

	static async Task SendToKinesis(string jsonPayload, string partitionKey)
	{
		try
		{
			var request = new PutRecordRequest
			{
				StreamName = streamName,
				PartitionKey = partitionKey,
				Data = new MemoryStream(Encoding.UTF8.GetBytes(jsonPayload))
			};
			var response = await kinesisClient!.PutRecordAsync(request);
			Console.WriteLine($"[Kinesis] Sent: Seq #{response.SequenceNumber}");
			Console.WriteLine(jsonPayload);
			Console.WriteLine("----------------------------------------------------------------------------------------");
		}
		catch (Exception ex)
		{
			Console.WriteLine($"[Kinesis] Error: {ex.Message}");
		}
	}
}
