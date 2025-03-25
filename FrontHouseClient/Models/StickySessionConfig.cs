public class StickySessionConfig
{
	public StickySessionConfig()
	{
		Strategy = "Cookie";
		CookieName = "STICKY";
	}

	public bool Enabled { get; set; }
	public string Strategy { get; set; }
	public string CookieName { get; set; }
}
