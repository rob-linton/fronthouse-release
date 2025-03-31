using Newtonsoft.Json;

public class ProxyTarget
{
	public ProxyTarget()
	{
		Url = string.Empty;
		Weight = 1;
	}

	public string Url { get; set; }
	public int Weight { get; set; }

	public HealthCheckConfig? HealthCheck { get; set; }

	[JsonIgnore] public bool IsHealthy { get; set; } = true;
}

