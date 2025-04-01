public class GraphPoint
{
	public double Credibility { get; set; }
	public double Total { get; set; }
	public double Blocked { get; set; }
	public int TotalMinutes { get; set; }
	public bool IsBlocked { get; set; }
	public DateTime Timestamp { get; set; } = DateTime.UtcNow;
	public string? IpAddress { get; set; }
}

