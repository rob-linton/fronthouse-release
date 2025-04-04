public class CircuitBreakerConfig
{
	public int FailureThreshold { get; set; } = 10;
	public int OpenPeriodSeconds { get; set; } = 30;
	public int FailureWindowSeconds { get; set; } = 60;
}
