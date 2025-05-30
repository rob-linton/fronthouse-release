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

		if (command.StartsWith("fh-dev-"))
		{
			command = "fh-" + command.Substring("fh-dev-".Length);
		}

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
			"fh-connections" => await HandleConnections(payload, parts),
			"fh-metrics" => await HandleMetrics(payload, parts),
			"fh-credibility" => await HandleCredibility(payload, parts),
			"fh-blocked-ips" => await HandleBlockedIps(payload, parts),
			"fh-suspicious" => await HandleSuspicious(payload, parts),
			"fh-ip-stats" => await HandleIpStats(payload, parts),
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
		client.DefaultRequestHeaders.Add("X-API-Key", key);
		client.DefaultRequestHeaders.Add("X-API-Token", token);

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
		client.DefaultRequestHeaders.Add("X-API-Key", key);
		client.DefaultRequestHeaders.Add("X-API-Token", token);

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
		client.DefaultRequestHeaders.Add("X-API-Key", key);
		client.DefaultRequestHeaders.Add("X-API-Token", token);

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

	private async Task<IActionResult> HandleConnections(SlackCommandPayload payload, string[] args)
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
			var resp = await client.GetAsync($"{_apiBaseUrl}/connections/active/{key}");
			if (!resp.IsSuccessStatusCode)
				return Ok("Failed to fetch active connections.");

			var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
			var totalActive = json.TryGetProperty("totalActive", out var ta) ? ta.GetInt32() : 0;
			
			var blocks = new List<object>
			{
				new { type = "section", text = new { type = "mrkdwn", text = $":electric_plug: *Active Connections for `{key}`*" } },
				new { type = "section", text = new { type = "mrkdwn", text = $"*Total Active:* {totalActive}" } },
				new { type = "divider" }
			};

			if (json.TryGetProperty("connections", out var connections) && connections.ValueKind == JsonValueKind.Array)
			{
				foreach (var conn in connections.EnumerateArray().Take(10))
				{
					var ip = conn.GetProperty("ip").GetString();
					var credibility = conn.GetProperty("credibility").GetDouble();
					var totalReqs = conn.GetProperty("totalRequests").GetInt32();
					var blocked = conn.GetProperty("blockedRequests").GetInt32();
					var userAgent = conn.TryGetProperty("userAgent", out var ua) ? ua.GetString() : "Unknown";
					
					var credIcon = credibility >= 80 ? ":white_check_mark:" : credibility >= 50 ? ":warning:" : ":x:";
					
					blocks.Add(new
					{
						type = "section",
						text = new
						{
							type = "mrkdwn",
							text = $"{credIcon} *{ip}* - Credibility: {credibility:F1}%\n" +
								   $"Requests: {totalReqs} (Blocked: {blocked})\n" +
								   $"_User Agent: {userAgent?.Substring(0, Math.Min(userAgent.Length, 50))}..._"
						}
					});
				}
				
				if (totalActive > 10)
					blocks.Add(new { type = "context", elements = new[] { new { type = "mrkdwn", text = $"_Showing 10 of {totalActive} active connections_" } } });
			}

			await PostSlackResponse(payload.ResponseUrl, new { response_type = "ephemeral", blocks });
			return Ok();
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to fetch active connections");
			return Ok("Failed to fetch active connections.");
		}
	}

	private async Task<IActionResult> HandleMetrics(SlackCommandPayload payload, string[] args)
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
			var resp = await client.GetAsync($"{_apiBaseUrl}/connections/summary/{key}");
			if (!resp.IsSuccessStatusCode)
				return Ok("Failed to fetch metrics summary.");

			var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
			
			var active = json.GetProperty("active");
			var closed = json.GetProperty("closed");
			var total = json.GetProperty("total");
			
			var blocks = new List<object>
			{
				new { type = "section", text = new { type = "mrkdwn", text = $":chart_with_upwards_trend: *Connection Metrics for `{key}`*" } },
				new { type = "divider" },
				new
				{
					type = "section",
					fields = new[]
					{
						new { type = "mrkdwn", text = $"*Active Connections:*\n{active.GetProperty("total").GetInt32()}" },
						new { type = "mrkdwn", text = $"*Avg Credibility:*\n{active.GetProperty("avgCredibility").GetDouble():F1}%" },
						new { type = "mrkdwn", text = $"*Active Allowed:*\n{active.GetProperty("allowed").GetInt32()}" },
						new { type = "mrkdwn", text = $"*Active Blocked:*\n{active.GetProperty("blocked").GetInt32()}" }
					}
				},
				new { type = "divider" },
				new
				{
					type = "section",
					fields = new[]
					{
						new { type = "mrkdwn", text = $"*Total Requests:*\n{total.GetProperty("requests").GetInt32():N0}" },
						new { type = "mrkdwn", text = $"*Total Allowed:*\n{total.GetProperty("allowed").GetInt32():N0}" },
						new { type = "mrkdwn", text = $"*Total Blocked:*\n{total.GetProperty("blocked").GetInt32():N0}" },
						new { type = "mrkdwn", text = $"*Block Rate:*\n{(total.GetProperty("requests").GetInt32() > 0 ? (double)total.GetProperty("blocked").GetInt32() / total.GetProperty("requests").GetInt32() * 100 : 0):F1}%" }
					}
				}
			};

			await PostSlackResponse(payload.ResponseUrl, new { response_type = "ephemeral", blocks });
			return Ok();
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to fetch metrics");
			return Ok("Failed to fetch metrics.");
		}
	}

	private async Task<IActionResult> HandleCredibility(SlackCommandPayload payload, string[] args)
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
			var resp = await client.GetAsync($"{_apiBaseUrl}/connections/credibility/{key}");
			if (!resp.IsSuccessStatusCode)
				return Ok("Failed to fetch credibility scores.");

			var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
			var scores = json.GetProperty("credibilityScores");
			
			var blocks = new List<object>
			{
				new { type = "section", text = new { type = "mrkdwn", text = $":shield: *IP Credibility Scores for `{key}`*" } },
				new { type = "divider" }
			};

			// Show worst offenders first (lowest credibility)
			foreach (var score in scores.EnumerateArray().Take(15))
			{
				var ip = score.GetProperty("ip").GetString();
				var cred = score.GetProperty("credibility").GetDouble();
				var total = score.GetProperty("totalRequests").GetInt32();
				var blocked = score.GetProperty("blockedRequests").GetInt32();
				var classification = score.GetProperty("classification").GetString();
				var status = score.GetProperty("status").GetString();
				
				var icon = classification switch
				{
					"trusted" => ":white_check_mark:",
					"suspicious" => ":warning:",
					"untrusted" => ":x:",
					_ => ":question:"
				};
				
				var statusIcon = status switch
				{
					"active" => ":zap:",
					"closed" => ":black_circle:",
					"mixed" => ":yellow_circle:",
					_ => ""
				};
				
				blocks.Add(new
				{
					type = "section",
					text = new
					{
						type = "mrkdwn",
						text = $"{icon} {statusIcon} *{ip}* - {cred:F1}% ({classification})\n" +
							   $"_Requests: {total} | Blocked: {blocked}_"
					}
				});
			}

			await PostSlackResponse(payload.ResponseUrl, new { response_type = "ephemeral", blocks });
			return Ok();
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to fetch credibility scores");
			return Ok("Failed to fetch credibility scores.");
		}
	}

	private async Task<IActionResult> HandleBlockedIps(SlackCommandPayload payload, string[] args)
	{
		if (payload.UserId == null)
			return Ok("Missing user id.");
		if (payload.ResponseUrl == null)
			return Ok("Missing response url.");
		
		var key = await ResolveTenantKeyOrExplain(payload.UserId, args, async msg =>
			await PostSlackResponse(payload.ResponseUrl, new { text = msg }));
		if (key == null) return Ok();

		// Check if threshold is specified
		var threshold = "30";
		if (args.Length > 1 && double.TryParse(args[^1], out _))
			threshold = args[^1];

		var token = await GetTokenForSlackUser(payload.UserId, key);
		if (token == null) return Ok("Access denied.");

		var client = _httpClientFactory.CreateClient();
		client.DefaultRequestHeaders.Add("X-API-Key", key);
		client.DefaultRequestHeaders.Add("X-API-Token", token);

		try
		{
			var resp = await client.GetAsync($"{_apiBaseUrl}/connections/blocked/{key}?threshold={threshold}");
			if (!resp.IsSuccessStatusCode)
				return Ok("Failed to fetch blocked IPs.");

			var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
			var blockedIPs = json.GetProperty("blockedIPs");
			var total = json.GetProperty("total").GetInt32();
			var thresholdValue = json.GetProperty("threshold").GetDouble();
			
			var blocks = new List<object>
			{
				new { type = "section", text = new { type = "mrkdwn", text = $":no_entry: *Blocked IPs for `{key}`* (>{thresholdValue}% block rate)" } },
				new { type = "context", elements = new[] { new { type = "mrkdwn", text = $"_Found {total} IPs with high block rates_" } } },
				new { type = "divider" }
			};

			if (total == 0)
			{
				blocks.Add(new { type = "section", text = new { type = "mrkdwn", text = ":white_check_mark: No IPs found with block rate above threshold." } });
			}
			else
			{
				foreach (var blockedIP in blockedIPs.EnumerateArray().Take(10))
				{
					var ip = blockedIP.GetProperty("ip").GetString();
					var blockRate = blockedIP.GetProperty("blockRate").GetDouble();
					var totalReqs = blockedIP.GetProperty("totalRequests").GetInt32();
					var blockedReqs = blockedIP.GetProperty("blockedRequests").GetInt32();
					var blacklistHits = blockedIP.GetProperty("blacklistHits").GetInt32();
					var rateLimitHits = blockedIP.GetProperty("rateLimitHits").GetInt32();
					var modSecBlocks = blockedIP.GetProperty("modSecurityBlocks").GetInt32();
					
					var reasons = new List<string>();
					if (blacklistHits > 0) reasons.Add($"Blacklist: {blacklistHits}");
					if (rateLimitHits > 0) reasons.Add($"Rate limit: {rateLimitHits}");
					if (modSecBlocks > 0) reasons.Add($"ModSecurity: {modSecBlocks}");
					
					blocks.Add(new
					{
						type = "section",
						text = new
						{
							type = "mrkdwn",
							text = $":x: *{ip}* - Block rate: {blockRate:F1}%\n" +
								   $"Requests: {totalReqs} | Blocked: {blockedReqs}\n" +
								   (reasons.Any() ? $"_Reasons: {string.Join(", ", reasons)}_" : "")
						}
					});
				}
				
				if (total > 10)
					blocks.Add(new { type = "context", elements = new[] { new { type = "mrkdwn", text = $"_Showing 10 of {total} blocked IPs_" } } });
			}

			await PostSlackResponse(payload.ResponseUrl, new { response_type = "ephemeral", blocks });
			return Ok();
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to fetch blocked IPs");
			return Ok("Failed to fetch blocked IPs.");
		}
	}

	private async Task<IActionResult> HandleSuspicious(SlackCommandPayload payload, string[] args)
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
			var resp = await client.GetAsync($"{_apiBaseUrl}/connections/suspicious/{key}");
			if (!resp.IsSuccessStatusCode)
				return Ok("Failed to fetch suspicious connections.");

			var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
			var suspicious = json.GetProperty("suspiciousConnections");
			var total = json.GetProperty("total").GetInt32();
			
			var blocks = new List<object>
			{
				new { type = "section", text = new { type = "mrkdwn", text = $":warning: *Suspicious Connections for `{key}`*" } },
				new { type = "context", elements = new[] { new { type = "mrkdwn", text = $"_Found {total} suspicious connections_" } } },
				new { type = "divider" }
			};

			if (total == 0)
			{
				blocks.Add(new { type = "section", text = new { type = "mrkdwn", text = ":white_check_mark: No suspicious connections detected." } });
			}
			else
			{
				foreach (var conn in suspicious.EnumerateArray().Take(10))
				{
					var ip = conn.GetProperty("ip").GetString();
					var credibility = conn.GetProperty("credibility").GetDouble();
					var reasons = conn.GetProperty("reasons");
					var totalReqs = conn.GetProperty("totalRequests").GetInt32();
					var active = conn.TryGetProperty("active", out var a) && a.GetBoolean();
					
					var statusIcon = active ? ":red_circle:" : ":black_circle:";
					var reasonsList = new List<string>();
					foreach (var reason in reasons.EnumerateArray())
						reasonsList.Add($"• {reason.GetString()}");
					
					blocks.Add(new
					{
						type = "section",
						text = new
						{
							type = "mrkdwn",
							text = $"{statusIcon} *{ip}* - Credibility: {credibility:F1}%\n" +
								   $"Requests: {totalReqs}\n" +
								   $"_Suspicious because:_\n{string.Join("\n", reasonsList)}"
						}
					});
				}
				
				if (total > 10)
					blocks.Add(new { type = "context", elements = new[] { new { type = "mrkdwn", text = $"_Showing 10 of {total} suspicious connections_" } } });
			}

			await PostSlackResponse(payload.ResponseUrl, new { response_type = "ephemeral", blocks });
			return Ok();
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to fetch suspicious connections");
			return Ok("Failed to fetch suspicious connections.");
		}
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
			new { type = "section", text = new { type = "mrkdwn", text = "*:chart_with_upwards_trend: Connection Analytics*\n`/fh-connections [key]` – Active connections\n`/fh-metrics [key]` – Connection metrics\n`/fh-credibility [key]` – IP credibility scores\n`/fh-blocked-ips [key] [threshold]` – Blocked IPs\n`/fh-suspicious [key]` – Suspicious connections\n`/fh-ip-stats [key]` – All IP statistics" } },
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

	private async Task<IActionResult> HandleIpStats(SlackCommandPayload payload, string[] args)
	{
		bool debugLoggingEnabled = false;
		if (args.Length > 0 && args.Last().Equals("-debug", StringComparison.OrdinalIgnoreCase))
		{
			debugLoggingEnabled = true;
			args = args.Take(args.Length - 1).ToArray();
			if (debugLoggingEnabled) _logger.LogInformation("Debug logging enabled for HandleIpStats by user {UserId}", payload.UserId);
		}

		if (payload.UserId == null)
		{
			if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Missing UserId.");
			return Ok("Missing user id.");
		}
		if (payload.ResponseUrl == null)
		{
			if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Missing ResponseUrl.");
			return Ok("Missing response url.");
		}
		
		if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Attempting to resolve tenant key. User: {UserId}, Args: {Args}", payload.UserId, string.Join(" ", args));
		var key = await ResolveTenantKeyOrExplain(payload.UserId, args, async msg =>
			await PostSlackResponse(payload.ResponseUrl, new { text = msg }));
		
		if (key == null)
		{
			if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Tenant key resolution failed or returned null. User: {UserId}", payload.UserId);
			return Ok();
		}
		if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Tenant key resolved to '{Key}'. User: {UserId}", key, payload.UserId);

		var token = await GetTokenForSlackUser(payload.UserId, key);
		if (token == null)
		{
			if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Access denied (token is null) for User: {UserId}, Key: {Key}", payload.UserId, key);
			return Ok("Access denied.");
		}
		if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Token retrieved for User: {UserId}, Key: {Key}", payload.UserId, key);

		var client = _httpClientFactory.CreateClient();
		client.DefaultRequestHeaders.Add("X-API-Key", key);
		client.DefaultRequestHeaders.Add("X-API-Token", token);

		var apiUrl = $"{_apiBaseUrl}/connections/all-ips/{key}";
		if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Making API call to {ApiUrl}. User: {UserId}, Key: {Key}", apiUrl, payload.UserId, key);

		try
		{
			var resp = await client.GetAsync(apiUrl);
			if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: API response status code: {StatusCode}. User: {UserId}, Key: {Key}", resp.StatusCode, payload.UserId, key);

			if (!resp.IsSuccessStatusCode)
			{
				if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: API call failed. Status: {StatusCode}. User: {UserId}, Key: {Key}", resp.StatusCode, payload.UserId, key);
				return Ok("Failed to fetch IP statistics.");
			}

			var responseBody = await resp.Content.ReadAsStringAsync();
			if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: API response body: {ResponseBody}. User: {UserId}, Key: {Key}", responseBody, payload.UserId, key);

			var json = JsonDocument.Parse(responseBody).RootElement;
			var summary = json.GetProperty("summary");
			var ips = json.GetProperty("ips");
			if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Parsed JSON. Summary exists: {HasSummary}, IPs exists: {HasIps}. User: {UserId}, Key: {Key}", summary.ValueKind != JsonValueKind.Undefined, ips.ValueKind != JsonValueKind.Undefined, payload.UserId, key);
			
			var blocks = new List<object>
			{
				new { type = "section", text = new { type = "mrkdwn", text = $":globe_with_meridians: *All IP Statistics for `{key}`*" } },
				new { type = "divider" },
				new
				{
					type = "section",
					fields = new[]
					{
						new { type = "mrkdwn", text = $"*Total IPs:*\n{summary.GetProperty("totalIps").GetInt32()}" },
						new { type = "mrkdwn", text = $"*Blocked IPs:*\n{summary.GetProperty("blockedIps").GetInt32()}" },
						new { type = "mrkdwn", text = $"*Active IPs:*\n{summary.GetProperty("activeIps").GetInt32()}" },
						new { type = "mrkdwn", text = $"*Avg Credibility:*\n{summary.GetProperty("averageCredibility").GetDouble():F1}%" },
						new { type = "mrkdwn", text = $"*Total Requests:*\n{summary.GetProperty("totalRequests").GetInt64():N0}" },
						new { type = "mrkdwn", text = $"*Total Blocked:*\n{summary.GetProperty("totalBlocked").GetInt64():N0}" }
					}
				},
				new { type = "divider" },
				new { type = "section", text = new { type = "mrkdwn", text = "*:chart_with_downwards_trend: Top IPs by Request Volume:*" } }
			};
			if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Initial blocks created. Count: {BlockCount}. User: {UserId}, Key: {Key}", blocks.Count, payload.UserId, key);

			// Show top 15 IPs by request volume
			var topIps = ips.EnumerateArray().Take(15).ToList();
			if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Processing {TopIpCount} top IPs. User: {UserId}, Key: {Key}", topIps.Count, payload.UserId, key);
			foreach (var ipData in topIps)
			{
				var ip = ipData.GetProperty("ip").GetString();
				var totalReqs = ipData.GetProperty("totalRequests").GetInt64();
				var blockedReqs = ipData.GetProperty("blockedRequests").GetInt64();
				var badReqs = ipData.GetProperty("badRequests").GetInt64();
				var credibility = ipData.GetProperty("credibility").GetDouble();
				var blockRate = ipData.GetProperty("blockRate").GetDouble();
				var isBlocked = ipData.GetProperty("isBlocked").GetBoolean();
				var activeConns = ipData.GetProperty("activeConnections").GetInt32();
				
				var credIcon = credibility >= 80 ? ":white_check_mark:" : credibility >= 50 ? ":warning:" : ":x:";
				var blockedIcon = isBlocked ? ":no_entry:" : "";
				var activeIcon = activeConns > 0 ? ":zap:" : "";
				
				var text = $"{credIcon} {blockedIcon} {activeIcon} *{ip}*\n" +
						   $"Total: {totalReqs:N0} | Blocked: {blockedReqs:N0} | Bad: {badReqs:N0}\n" +
						   $"Credibility: {credibility:F1}% | Block Rate: {blockRate:F1}%";
				
				blocks.Add(new
				{
					type = "section",
					text = new { type = "mrkdwn", text = text }
				});
				if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Added block for IP {IPAddress}. Total blocks: {BlockCount}. User: {UserId}, Key: {Key}", ip, blocks.Count, payload.UserId, key);
			}
			
			if (summary.GetProperty("totalIps").GetInt32() > 15)
			{
				blocks.Add(new { type = "context", elements = new[] { new { type = "mrkdwn", text = $"_Showing 15 of {summary.GetProperty("totalIps").GetInt32()} IPs_" } } });
				if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Added 'showing N of M' context block. User: {UserId}, Key: {Key}", payload.UserId, key);
			}

			if (debugLoggingEnabled)
			{
				var blocksJson = JsonSerializer.Serialize(blocks);
				_logger.LogInformation("HandleIpStats: Posting to Slack. ResponseUrl: {ResponseUrl}, Blocks: {BlocksJson}. User: {UserId}, Key: {Key}", payload.ResponseUrl, blocksJson, payload.UserId, key);
			}
			await PostSlackResponse(payload.ResponseUrl, new { response_type = "ephemeral", blocks });
			if (debugLoggingEnabled) _logger.LogInformation("HandleIpStats: Successfully posted to Slack. User: {UserId}, Key: {Key}", payload.UserId, key);
			return Ok();
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "HandleIpStats: Failed to fetch IP statistics for User: {UserId}, Key: {Key}", payload.UserId, key);
			return Ok("Failed to fetch IP statistics.");
		}
	}

}