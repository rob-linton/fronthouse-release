using System.Text.RegularExpressions;
using Newtonsoft.Json;
public class ProxyRoute
{
	public ProxyRoute()
	{
		PathRegex = string.Empty;
		LoadBalancing = "RoundRobin";
		StickySession = new StickySessionConfig();
		RetryPolicy = new RetryPolicy();
		CircuitBreaker = new CircuitBreakerConfig();
		ClientCertificate = new ClientCertificateConfig();
		Targets = new List<ProxyTarget>();
		PreserveRequestPath = false;
		PreserveQueryString = true;
	}
	public int? RateLimitPerMinute { get; set; }
	public string PathRegex { get; set; }
	[JsonIgnore] public Regex CompiledRegex => new Regex(PathRegex, RegexOptions.Compiled);
	public string LoadBalancing { get; set; }
	public StickySessionConfig StickySession { get; set; }
	public RetryPolicy RetryPolicy { get; set; }
	public CircuitBreakerConfig CircuitBreaker { get; set; }
	public ClientCertificateConfig ClientCertificate { get; set; }
	public List<ProxyTarget> Targets { get; set; }
	public bool PreserveRequestPath { get; set; }
	public bool PreserveQueryString { get; set; }

	[JsonIgnore] private int _rrIndex = -1;
	[JsonIgnore] private readonly object _lbLock = new();
	[JsonIgnore] public int FailureCount = 0;
	[JsonIgnore] public DateTime? CircuitOpenedAt = null;
	[JsonIgnore] public DateTime? LastFailureAt = null;

	public GrpcRouteConfig? GrpcConfig { get; set; }

	public string SelectTarget(HttpContext context)
	{
		var healthyTargets = Targets.Where(t => t.IsHealthy).ToList();
		if (!healthyTargets.Any())
			throw new InvalidOperationException("No healthy targets");

		// Get base target URL using sticky session or load balancing
		string baseUrl;
		if (StickySession?.Enabled == true)
		{
			var key = StickySession.Strategy switch
			{
				"IpHash" => context.Connection.RemoteIpAddress?.MapToIPv4().ToString(),
				"Cookie" => context.Request.Cookies.TryGetValue(StickySession.CookieName, out var val) ? val : null,
				_ => null
			};

			if (key != null)
			{
				var hash = Math.Abs(key.GetHashCode());
				baseUrl = healthyTargets[hash % healthyTargets.Count].Url;
			}
			else
			{
				baseUrl = LoadBalancing switch
				{
					"WeightedRoundRobin" => WeightedRoundRobin(healthyTargets),
					_ => RoundRobin(healthyTargets)
				};
			}
		}
		else
		{
			baseUrl = LoadBalancing switch
			{
				"WeightedRoundRobin" => WeightedRoundRobin(healthyTargets),
				_ => RoundRobin(healthyTargets)
			};
		}

		// Build the final URL based on preservation settings
		var builder = new UriBuilder(baseUrl);
		
		if (PreserveRequestPath)
		{
			builder.Path = builder.Path.TrimEnd('/') + context.Request.Path;
		}
		
		if (PreserveQueryString && !string.IsNullOrEmpty(context.Request.QueryString.Value))
		{
			builder.Query = context.Request.QueryString.Value.TrimStart('?');
		}

		return builder.Uri.ToString();
	}

	private string RoundRobin(List<ProxyTarget> targets)
	{
		var idx = Interlocked.Increment(ref _rrIndex);
		return targets[idx % targets.Count].Url;
	}

	private string WeightedRoundRobin(List<ProxyTarget> targets)
	{
		lock (_lbLock)
		{
			var flatList = targets.SelectMany(t => Enumerable.Repeat(t, t.Weight)).ToList();
			var i = Interlocked.Increment(ref _rrIndex);
			return flatList[i % flatList.Count].Url;
		}
	}

	public void RecordFailure()
	{
		var now = DateTime.UtcNow;
		
		// If this is the first failure or if we're within the failure window
		if (LastFailureAt == null || 
			(now - LastFailureAt.Value).TotalSeconds <= CircuitBreaker?.FailureWindowSeconds)
		{
			FailureCount++;
		}
		else
		{
			// Reset count if outside window
			FailureCount = 1;
		}

		LastFailureAt = now;

		// Check if we should open the circuit
		if (FailureCount >= (CircuitBreaker?.FailureThreshold ?? int.MaxValue))
		{
			CircuitOpenedAt = now;
		}
	}

	public void RecordSuccess()
	{
		// Reset failure tracking on any success
		FailureCount = 0;
		LastFailureAt = null;
	}
}

public class GrpcRouteConfig
{
	public GrpcRouteConfig()
	{
		MaxMessageSize = 4 * 1024 * 1024; // 4MB default
		EnableCompression = true;
		KeepAliveInterval = 60; // seconds
	}

	public int MaxMessageSize { get; set; }
	public bool EnableCompression { get; set; }
	public int KeepAliveInterval { get; set; }
}
