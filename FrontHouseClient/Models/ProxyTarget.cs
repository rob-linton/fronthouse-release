using Newtonsoft.Json;

public class ProxyTarget
{
	public ProxyTarget() => Url = string.Empty;

	public string Url { get; set; }
	public int Weight { get; set; } = 1;
	public HealthCheckConfig HealthCheck { get; set; }

	[JsonIgnore]
	public bool IsHealthy { get; set; } = true;
}
