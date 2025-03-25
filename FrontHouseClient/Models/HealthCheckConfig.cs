public class HealthCheckConfig
{
	public HealthCheckConfig()
	{
		Type = "http";
		Path = "/health";
	}

	public string Type { get; set; }
	public string Path { get; set; }
	public int IntervalSeconds { get; set; } = 10;
}
