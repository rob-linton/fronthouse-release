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

	[JsonIgnore] private int _rrIndex = -1;
	[JsonIgnore] private readonly object _lbLock = new();
	[JsonIgnore] public int FailureCount = 0;
	[JsonIgnore] public DateTime? CircuitOpenedAt = null;

	public string SelectTarget(HttpContext context)
	{
		var healthyTargets = Targets.Where(t => t.IsHealthy).ToList();
		if (!healthyTargets.Any())
			throw new InvalidOperationException("No healthy targets");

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
				return healthyTargets[hash % healthyTargets.Count].Url;
			}
		}

		return LoadBalancing switch
		{
			"WeightedRoundRobin" => WeightedRoundRobin(healthyTargets),
			_ => RoundRobin(healthyTargets)
		};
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
}
