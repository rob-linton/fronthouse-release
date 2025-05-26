using System.Security.Cryptography;
using System.Text;

public class SlackSignatureVerifierMiddleware
{
	private readonly RequestDelegate _next;
	private readonly string _signingSecret;

	public SlackSignatureVerifierMiddleware(RequestDelegate next, IConfiguration config)
	{
		_next = next;
		_signingSecret = config["SLACK_SIGNING_SECRET"] ?? throw new InvalidOperationException("Slack signing secret not configured");
	}

	public async Task Invoke(HttpContext context)
	{
		if (context.Request.Path.StartsWithSegments("/slack"))
		{
			var timestamp = context.Request.Headers["X-Slack-Request-Timestamp"].FirstOrDefault();
			var signature = context.Request.Headers["X-Slack-Signature"].FirstOrDefault();

			if (string.IsNullOrEmpty(timestamp) || string.IsNullOrEmpty(signature))
			{
				context.Response.StatusCode = 400;
				await context.Response.WriteAsync("Missing Slack headers");
				return;
			}

			if (!long.TryParse(timestamp, out var ts) || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ts) > 60 * 5)
			{
				context.Response.StatusCode = 400;
				await context.Response.WriteAsync("Invalid Slack timestamp");
				return;
			}

			context.Request.EnableBuffering();
			using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
			var body = await reader.ReadToEndAsync();
			context.Request.Body.Position = 0;

			var basestring = $"v0:{timestamp}:{body}";
			using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_signingSecret));
			var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(basestring));
			var expectedSig = "v0=" + BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();

			if (!CryptographicOperations.FixedTimeEquals(
					Encoding.UTF8.GetBytes(expectedSig),
					Encoding.UTF8.GetBytes(signature)))
			{
				context.Response.StatusCode = 403;
				await context.Response.WriteAsync("Slack signature verification failed");
				return;
			}
		}

		await _next(context);
	}
}
