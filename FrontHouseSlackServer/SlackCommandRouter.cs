using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Net;
using System.Security.Cryptography;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.AspNetCore.Mvc;
using FrontHouse.Common;

[ApiController]
[Route("slack")]
public class SlackCommandRouter : ControllerBase
{
	private readonly IAmazonS3 _s3;
	private readonly IHttpClientFactory _httpClientFactory;
	private readonly IConfiguration _config;
	private readonly ILogger<SlackCommandRouter> _logger;
	private readonly string? _bucket;
	private readonly string _apiBaseUrl;

	public SlackCommandRouter(IAmazonS3 s3, IHttpClientFactory httpClientFactory, IConfiguration config, ILogger<SlackCommandRouter> logger)
	{
		_s3 = s3;
		_httpClientFactory = httpClientFactory;
		_config = config;
		_logger = logger;
		_bucket = Environment.GetEnvironmentVariable("GIT_MAIN_BUCKET_NAME");
		_apiBaseUrl = Environment.GetEnvironmentVariable("API_BASE_URL") ?? "https://api.example.invalid";
		if (_bucket is null)
			throw new InvalidOperationException("GIT_MAIN_BUCKET_NAME is not configured");
	}

	[HttpPost("command")]
	public async Task<IActionResult> HandleSlashCommand([FromForm] SlackCommandPayload payload)
	{
		if (payload.Command == null)
			return Ok("Missing command.");
		if (payload.Text == null)
			payload.Text = string.Empty;
		var parts = payload.Text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
		var command = payload.Command.TrimStart('/');

		return command switch
		{
			"fh-link" => await HandleLink(payload),
			"fh-unlink" => await HandleUnlink(payload),
			"fh-mytenants" => payload.UserId == null ? Ok("Missing user id.") : await HandleListTenants(payload.UserId),
			"fh-ping" => await HandlePing(payload, parts),
			"fh-block" => await HandleBlock(payload, parts),
			"fh-unblock" => await HandleUnblock(payload, parts),
			"fh-status" => await HandleStatus(payload, parts),
			"fh-setchannel" => await HandleSetChannel(payload),
			"fh-showchannels" => payload.UserId == null ? Ok("Missing user id.") : await HandleShowChannels(payload.UserId, parts),
			"fh-tenantusers" => payload.UserId == null ? Ok("Missing user id.") : await HandleTenantUsers(payload.UserId, parts),
			"fh-help" => await HandleHelp(payload),
			_ => Ok("Unknown command.")
		};
	}

	private async Task<IActionResult> HandleLink(SlackCommandPayload payload)
	{
		if (payload.Text == null)
			return Ok("Usage: /fh-link <waf_key> <token>");
		var parts = payload.Text.Split(' ', 2);
		if (parts.Length != 2)
			return Ok("Usage: /fh-link <waf_key> <token>");

		var key = parts[0];
		var token = parts[1];

		try
		{
			var tokenObj = await _s3.GetObjectAsync(_bucket, $"{key}/token.txt");
			using var reader = new StreamReader(tokenObj.ResponseStream);
			var stored = await reader.ReadToEndAsync();
			if (stored.Trim() != token.Trim())
				return Ok("Invalid token.");

			await _s3.PutObjectAsync(new PutObjectRequest
			{
				BucketName = _bucket,
				Key = $"{key}/slack/{payload.UserId}",
				ContentBody = ""
			});

			return Ok($"Linked to `{key}`.");
		}
		catch
		{
			return Ok("Link failed. Check key and token.");
		}
	}

	private async Task<IActionResult> HandleUnlink(SlackCommandPayload payload)
	{
		if (payload.Text == null)
			return Ok("Usage: /fh-unlink <waf_key>");
		var key = payload.Text.Trim();
		if (string.IsNullOrWhiteSpace(key))
			return Ok("Usage: /fh-unlink <waf_key>");
		if (payload.UserId == null)
			return Ok("Missing user id.");
		var path = $"{key}/slack/{payload.UserId}";
		try
		{
			await _s3.DeleteObjectAsync(_bucket, path);
			return Ok($"Unlinked from `{key}`.");
		}
		catch
		{
			return Ok("Unlink failed.");
		}
	}
	private async Task<IActionResult> HandleListTenants(string userId)
	{
		var keys = await GetLinkedWafKeys(userId);
		if (keys.Count == 0)
			return Ok("You're not linked to any tenants.");
		return Ok($"You're linked to: {string.Join(", ", keys.Select(k => $"`{k}`"))}");
	}
	private async Task<IActionResult> HandlePing(SlackCommandPayload payload, string[] args)
	{
		if (payload.UserId == null)
			return Ok("Missing user id.");
		if (payload.ResponseUrl == null)
			return Ok("Missing response url.");
		var key = await ResolveTenantKeyOrExplain(payload.UserId, args, async msg =>
			await PostSlackResponse(payload.ResponseUrl, new { text = msg }));
		if (key == null) return Ok();

		var token = await GetTokenForSlackUser(payload.UserId, key);
		if (token == null) return Ok("Access denied.");

		var client = _httpClientFactory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Key", key);
		client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");

		var resp = await client.GetAsync($"{_apiBaseUrl}/ping");
		var body = await resp.Content.ReadAsStringAsync();
		return Ok(body);
	}

	private async Task<IActionResult> HandleBlock(SlackCommandPayload payload, string[] args)
	{
		if (payload.UserId == null)
			return Ok("Missing user id.");
		if (payload.ResponseUrl == null)
			return Ok("Missing response url.");
		if (args.Length < 1) return Ok("Usage: /fh-block <key>? <ip>");
		var key = await ResolveTenantKeyOrExplain(payload.UserId, args, async msg =>
			await PostSlackResponse(payload.ResponseUrl, new { text = msg }));
		if (key == null) return Ok();

		var ip = args.Last();
		var token = await GetTokenForSlackUser(payload.UserId, key);
		var client = _httpClientFactory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Key", key);
		client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");

		var content = new StringContent(JsonSerializer.Serialize(new { ip }), Encoding.UTF8, "application/json");
		var resp = await client.PostAsync($"{_apiBaseUrl}/block", content);
		var body = await resp.Content.ReadAsStringAsync();
		return Ok(body);
	}
	private async Task<IActionResult> HandleUnblock(SlackCommandPayload payload, string[] args)
	{
		if (payload.UserId == null)
			return Ok("Missing user id.");
		if (payload.ResponseUrl == null)
			return Ok("Missing response url.");
		if (args.Length < 1) return Ok("Usage: /fh-unblock <key>? <ip>");
		var key = await ResolveTenantKeyOrExplain(payload.UserId, args, async msg =>
			await PostSlackResponse(payload.ResponseUrl, new { text = msg }));
		if (key == null) return Ok();

		var ip = args.Last();
		var token = await GetTokenForSlackUser(payload.UserId, key);
		var client = _httpClientFactory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Key", key);
		client.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");

		var resp = await client.DeleteAsync($"{_apiBaseUrl}/block/{ip}");
		var body = await resp.Content.ReadAsStringAsync();
		return Ok(body);
	}
	private async Task<IActionResult> HandleSetChannel(SlackCommandPayload payload)
	{
		if (payload.Text == null)
			return Ok("Usage: /fh-setchannel <key> messages|logs");
		var parts = payload.Text.Split(' ', 2);
		if (parts.Length != 2)
			return Ok("Usage: /fh-setchannel <key> messages|logs");
		if (payload.ChannelId == null)
			return Ok("Missing channel id.");
		if (payload.ChannelName == null)
			return Ok("Missing channel name.");
		var key = parts[0];
		var kind = parts[1].ToLower();
		var channelId = payload.ChannelId;
		var channelName = payload.ChannelName;

		if (kind != "messages" && kind != "logs")
			return Ok("Second argument must be `messages` or `logs`.");

		var channelInfo = JsonSerializer.Serialize(new { id = channelId, name = channelName });

		await _s3.PutObjectAsync(new PutObjectRequest
		{
			BucketName = _bucket,
			Key = $"{key}/channel-{kind}.txt",
			ContentBody = channelInfo
		});

		await PostToSlackChannel(channelId, $"This channel is now linked as the `{kind}` channel for WAF tenant `{key}`.");
		return Ok(
			$"✅ Linked `{kind}` channel for `{key}`.\n\n" +
			$"*⚠️ IMPORTANT:*\n" +
			$"To complete setup, you must invite the FrontHouse bot to this channel:\n" +
			$"`/invite @FrontHouse`\n\n" +
			$"The bot must be a member of this channel to post alerts here."
		);
	}
	private async Task<IActionResult> HandleShowChannels(string userId, string[] args)
	{
		var key = args.FirstOrDefault();
		if (key == null) return Ok("Usage: /fh-showchannels <key>");

		var (messagesId, messagesName) = await GetChannelForTenant(key, "messages");
		var (logsId, logsName) = await GetChannelForTenant(key, "logs");

		var messagesDisplay = messagesName ?? messagesId ?? "(not set)";
		var logsDisplay = logsName ?? logsId ?? "(not set)";

		return Ok($"Channels for `{key}`:\n- Messages: `{messagesDisplay}`\n- Logs: `{logsDisplay}`");
	}
	private async Task<IActionResult> HandleTenantUsers(string userId, string[] args)
	{
		var key = args.FirstOrDefault();

		if (string.IsNullOrWhiteSpace(key))
		{
			var keys = await GetLinkedWafKeys(userId);
			if (keys.Count == 1)
			{
				key = keys[0];
			}
			else
			{
				return Ok("Usage: /fh-tenantusers <key>");
			}
		}

		var isLinked = await IsValidWafKey(key, userId);
		if (!isLinked)
			return Ok("You are not linked to this tenant.");

		var result = await _s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _bucket, Prefix = $"{key}/slack/" });
		var users = result.S3Objects.Select(o => o.Key.Split('/').Last()).ToList();
		return Ok(users.Count == 0
			? $"No users linked to `{key}`."
			: $"Users linked to `{key}`:\n" + string.Join("\n", users.Select(u => $"- <@{u}>")));
	}
	private async Task<IActionResult> HandleHelp(SlackCommandPayload payload)
	{
		if (payload.UserId == null)
			return Ok("Missing user id.");
		if (payload.ResponseUrl == null)
			return Ok("Missing response url.");
		var keys = await GetLinkedWafKeys(payload.UserId);
		var tenantSummary = keys.Count switch
		{
			0 => "_You're not linked to any WAF tenants._",
			1 => $"_You're linked to one tenant: `{keys[0]}`_",
			_ => $"_You're linked to {keys.Count} tenants: {string.Join(", ", keys.Select(k => $"`{k}`"))}_"
		};

		var blocks = new List<object>
		{
			new { type = "section", text = new { type = "mrkdwn", text = ":shield: *FrontHouse WAF Slack Help*" } },
			new { type = "divider" },
			new { type = "section", text = new { type = "mrkdwn", text = "*:key: Tenant Access*\n`/fh-link <key> <token>` – Link yourself\n`/fh-unlink <key>` – Unlink\n`/fh-mytenants` – List tenants" } },
			new { type = "section", text = new { type = "mrkdwn", text = "*:computer: WAF Ops*\n`/fh-ping [key]` – Ping\n`/fh-status [key]` – Status\n`/fh-block [key] <ip>` – Block IP\n`/fh-unblock [key] <ip>` – Unblock IP" } },
			new { type = "section", text = new { type = "mrkdwn", text = "*:loudspeaker: Channels*\n`/fh-setchannel <key> messages|logs` – Link this channel\n`/fh-showchannels <key>` – Show linked channels" } },
			new { type = "section", text = new { type = "mrkdwn", text = "*:busts_in_silhouette: Users*\n`/fh-tenantusers <key>` – List users linked to a tenant" } },
			new { type = "divider" },
			new { type = "context", elements = new object[] {
				new { type = "mrkdwn", text = tenantSummary },
				new { type = "mrkdwn", text = "_You may omit `[key]` if you're linked to one._" }
			}}
		};

		await PostSlackResponse(payload.ResponseUrl, new
		{
			response_type = "ephemeral",
			blocks
		});

		return Ok();
	}
	private async Task<string?> GetTokenForSlackUser(string userId, string key)
	{
		if (userId == null)
			return null;
		try
		{
			await _s3.GetObjectMetadataAsync(_bucket, $"{key}/slack/{userId}");
			var tokenObj = await _s3.GetObjectAsync(_bucket, $"{key}/token.txt");
			using var reader = new StreamReader(tokenObj.ResponseStream);
			return await reader.ReadToEndAsync();
		}
		catch { return null; }
	}

	private async Task<List<string>> GetLinkedWafKeys(string userId)
	{
		if (userId == null)
			return new List<string>();
		var list = await _s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _bucket });
		return list.S3Objects
			.Select(o => Regex.Match(o.Key, $"^(?<key>[^/]+)/slack/{userId}$"))
			.Where(m => m.Success)
			.Select(m => m.Groups["key"].Value)
			.Distinct()
			.ToList();
	}

	private async Task<bool> IsValidWafKey(string key, string userId)
	{
		if (userId == null)
			return false;
		try
		{
			await _s3.GetObjectMetadataAsync(_bucket, $"{key}/slack/{userId}");
			return true;
		}
		catch { return false; }
	}

	private async Task<string?> ResolveTenantKeyOrExplain(string userId, string[] args, Func<string, Task> fallback)
	{
		if (userId == null)
		{
			await fallback("Missing user id.");
			return null;
		}
		if (args.Length > 0 && await IsValidWafKey(args[0], userId))
			return args[0];

		var keys = await GetLinkedWafKeys(userId);
		if (keys.Count == 1) return keys[0];

		var msg = keys.Count == 0
			? "You're not linked to any tenants. Use `/fh-link <key> <token>`."
			: $"You're linked to multiple tenants: {string.Join(", ", keys.Select(k => $"`{k}`"))}. Please specify one.";

		await fallback(msg);
		return null;
	}

	private async Task PostSlackResponse(string url, object payload)
	{
		if (url == null)
			return;
		var json = JsonSerializer.Serialize(payload);
		var content = new StringContent(json, Encoding.UTF8, "application/json");
		await _httpClientFactory.CreateClient().PostAsync(url, content);
	}

	private async Task PostToSlackChannel(string channelId, string text)
	{
		if (channelId == null)
			return;
		var payload = new { channel = channelId, text };
		var request = new HttpRequestMessage(HttpMethod.Post, "https://slack.com/api/chat.postMessage");
		request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _config["SLACK_BOT_TOKEN"]);
		request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
		await _httpClientFactory.CreateClient().SendAsync(request);
	}

	private async Task<(string? id, string? name)> GetChannelForTenant(string key, string kind)
	{
		try
		{
			var obj = await _s3.GetObjectAsync(_bucket, $"{key}/channel-{kind}.txt");
			using var reader = new StreamReader(obj.ResponseStream);
			var content = await reader.ReadToEndAsync();
			try
			{
				var json = JsonDocument.Parse(content).RootElement;
				var id = json.GetProperty("id").GetString();
				var name = json.GetProperty("name").GetString();
				return (id, name);
			}
			catch
			{
				// fallback for legacy plain id
				return (content, null);
			}
		}
		catch { return (null, null); }
	}
	private async Task<IActionResult> HandleStatus(SlackCommandPayload payload, string[] args)
	{
		if (payload.UserId == null)
			return Ok("Missing user id.");
		if (payload.ResponseUrl == null)
			return Ok("Missing response url.");
		var key = await ResolveTenantKeyOrExplain(payload.UserId, args, async msg =>
			await PostSlackResponse(payload.ResponseUrl, new { text = msg }));
		if (key == null) return Ok();

		var token = await GetTokenForSlackUser(payload.UserId, key);
		if (token == null) return Ok("Access denied.");

		var client = _httpClientFactory.CreateClient();

		client.DefaultRequestHeaders.Add("X-API-Key", key);
		client.DefaultRequestHeaders.Add("X-API-Token", token);

		try
		{
			var resp = await client.GetAsync($"{_apiBaseUrl}/status");
			if (!resp.IsSuccessStatusCode)
				return Ok("Status fetch failed.");

			var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
			var blockedCount = json.GetProperty("blocked").GetArrayLength();
			var lastPing = json.TryGetProperty("lastPing", out var lp) ? lp.GetString() : "Unknown";

			var lines = new List<string>
		{
			$"*Status for* `{key}`:",
			$"- Blocked IPs: {blockedCount}",
			$"- Last Ping: {lastPing}"
		};

			if (json.TryGetProperty("recentEvents", out var events) && events.ValueKind == JsonValueKind.Array)
			{
				lines.Add("- Recent Events:");
				foreach (var e in events.EnumerateArray().Take(5))
					lines.Add($"  • {e.GetString()}");
			}

			return Ok(string.Join("\n", lines));
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to fetch WAF status");
			return Ok("Status failed.");
		}
	}

	private async Task<bool> PostToTenantChannel(string key, string kind, string text)
	{
		if (_bucket == null || string.IsNullOrWhiteSpace(_config["SLACK_BOT_TOKEN"]))
			return false;
		(string? channelId, string? _) = await SlackChannelHelper.GetChannelForTenant(_s3, _bucket, key, kind);
		if (string.IsNullOrWhiteSpace(channelId))
			return false; // Channel not set

		await SlackChannelHelper.PostToSlackChannel(_httpClientFactory.CreateClient(), channelId, text, _config["SLACK_BOT_TOKEN"]!);
		return true;
	}

}