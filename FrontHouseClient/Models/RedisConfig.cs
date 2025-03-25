public class RedisConfig
{
	public RedisConfig()
	{
		ConnectionString = string.Empty;
		RateLimitPrefix = "ratelimit:";
	}

	public string ConnectionString { get; set; }
	public string RateLimitPrefix { get; set; } = "ratelimit:";
}
