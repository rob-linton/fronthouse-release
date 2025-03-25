public class CircuitBreakerConfig
{
	public int FailureThreshold { get; set; } = 5;
	public int OpenPeriodSeconds { get; set; } = 30;
}
