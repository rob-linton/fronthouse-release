namespace FrontHouseClient.Models.Config;

public class ApiConfig
{
    public string Key { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
}

public class TlsConfig
{
    public string CertificateBase64 { get; set; } = string.Empty;
    public string CertificatePassword { get; set; } = string.Empty;
}

public class HealthCheckConfig
{
    public string Type { get; set; } = string.Empty;
    public int IntervalSeconds { get; set; }
    public string? Path { get; set; }
}

public class StickySessionConfig
{
    public bool Enabled { get; set; }
    public string Strategy { get; set; } = string.Empty;
    public string? CookieName { get; set; }
}

public class RetryPolicy
{
    public int MaxRetries { get; set; }
    public int RetryDelayMs { get; set; }
}

public class CircuitBreaker
{
    public int FailureThreshold { get; set; }
    public int OpenPeriodSeconds { get; set; }
}

public class GrpcConfig
{
    public int MaxMessageSize { get; set; }
    public bool EnableCompression { get; set; }
    public int KeepAliveInterval { get; set; }
}

public class TargetConfig
{
    public string Url { get; set; } = string.Empty;
    public int Weight { get; set; }
    public HealthCheckConfig? HealthCheck { get; set; }
}

public class RouteConfig
{
    public string PathRegex { get; set; } = string.Empty;
    public int? RateLimitPerMinute { get; set; }
    public string LoadBalancing { get; set; } = string.Empty;
    public StickySessionConfig? StickySession { get; set; }
    public RetryPolicy? RetryPolicy { get; set; }
    public CircuitBreaker? CircuitBreaker { get; set; }
    public GrpcConfig? GrpcConfig { get; set; }
    public List<TargetConfig> Targets { get; set; } = new();
}

public class SlackConfig
{
    public string Logs { get; set; } = string.Empty;
    public string Messages { get; set; } = string.Empty;
}

public class AppConfig
{
    public ApiConfig Api { get; set; } = new();
    public TlsConfig? Tls { get; set; }
    public List<RouteConfig> Routes { get; set; } = new();

    // Legacy SSL properties for backward compatibility
    public string? SslCertPath { get; set; }
    public string? SslCertPassword { get; set; }

    public string Mode { get; set; } = "training"; // Default to 'training'

    public string? ServerHeader { get; set; }

    public SlackConfig? Slack { get; set; } // <-- Added for Slack webhooks
} 