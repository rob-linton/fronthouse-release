using FluentValidation;
using System.Text.RegularExpressions;

namespace FrontHouseClient.Models.Config;

public class ApiConfigValidator : AbstractValidator<ApiConfig>
{
    public ApiConfigValidator()
    {
        RuleFor(x => x.Key)
            .NotEmpty().WithMessage("API Key is required")
            .MinimumLength(8).WithMessage("API Key must be at least 8 characters long");

        RuleFor(x => x.Token)
            .NotEmpty().WithMessage("API Token is required")
            .MinimumLength(8).WithMessage("API Token must be at least 8 characters long");
    }
}

public class TlsConfigValidator : AbstractValidator<TlsConfig>
{
    public TlsConfigValidator()
    {
        RuleFor(x => x.CertificateBase64)
            .NotEmpty().WithMessage("Certificate data is required")
            .Must(BeValidBase64).WithMessage("Certificate data must be valid base64");

        RuleFor(x => x.CertificatePassword)
            .NotEmpty().WithMessage("Certificate password is required");
    }

    private static bool BeValidBase64(string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return false;
        try
        {
            Convert.FromBase64String(base64);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

public class HealthCheckConfigValidator : AbstractValidator<HealthCheckConfig>
{
    public HealthCheckConfigValidator()
    {
        RuleFor(x => x.Type)
            .NotEmpty()
            .Must(type => type is "http" or "tcp" or "grpc")
            .WithMessage("Health check type must be 'http', 'tcp', or 'grpc'");

        RuleFor(x => x.IntervalSeconds)
            .GreaterThan(0)
            .LessThanOrEqualTo(300)
            .WithMessage("Health check interval must be between 1 and 300 seconds");

        RuleFor(x => x.Path)
            .NotEmpty()
            .When(x => x.Type == "http" || x.Type == "grpc")
            .WithMessage("Path is required for HTTP and gRPC health checks");
    }
}

public class StickySessionConfigValidator : AbstractValidator<StickySessionConfig>
{
    public StickySessionConfigValidator()
    {
        RuleFor(x => x.Enabled)
            .NotNull()
            .WithMessage("Sticky session enabled flag must be specified");
        
        RuleFor(x => x.Strategy)
            .NotEmpty()
            .Must(strategy => strategy is "Cookie" or "Header")
            .WithMessage("Sticky session strategy must be 'Cookie' or 'Header'");

        RuleFor(x => x.CookieName)
            .NotEmpty()
            .When(x => x.Strategy == "Cookie")
            .Matches("^[a-zA-Z0-9_-]+$")
            .WithMessage("Cookie name must contain only alphanumeric characters, underscores, and hyphens");
    }
}

public class RetryPolicyValidator : AbstractValidator<RetryPolicy>
{
    public RetryPolicyValidator()
    {
        RuleFor(x => x.MaxRetries)
            .GreaterThanOrEqualTo(0)
            .LessThanOrEqualTo(5)
            .WithMessage("Max retries must be between 0 and 5");

        RuleFor(x => x.RetryDelayMs)
            .GreaterThanOrEqualTo(0)
            .LessThanOrEqualTo(5000)
            .WithMessage("Retry delay must be between 0 and 5000 milliseconds");
    }
}

public class CircuitBreakerValidator : AbstractValidator<CircuitBreaker>
{
    public CircuitBreakerValidator()
    {
        RuleFor(x => x.FailureThreshold)
            .GreaterThan(0)
            .LessThanOrEqualTo(100)
            .WithMessage("Failure threshold must be between 1 and 100");

        RuleFor(x => x.OpenPeriodSeconds)
            .GreaterThan(0)
            .LessThanOrEqualTo(300)
            .WithMessage("Open period must be between 1 and 300 seconds");
    }
}

public class GrpcConfigValidator : AbstractValidator<GrpcConfig>
{
    public GrpcConfigValidator()
    {
        RuleFor(x => x.MaxMessageSize)
            .GreaterThan(0)
            .LessThanOrEqualTo(int.MaxValue)
            .WithMessage("Max message size must be greater than 0");

        RuleFor(x => x.KeepAliveInterval)
            .GreaterThanOrEqualTo(0)
            .LessThanOrEqualTo(300)
            .WithMessage("Keep alive interval must be between 0 and 300 seconds");

        RuleFor(x => x.EnableCompression)
            .NotNull()
            .WithMessage("Enable compression flag must be specified");
    }
}

public class TargetConfigValidator : AbstractValidator<TargetConfig>
{
    public TargetConfigValidator()
    {
        RuleFor(x => x.Url)
            .NotEmpty()
            .Must(BeValidUrl)
            .WithMessage("Target URL must be a valid HTTP/HTTPS URL");

        RuleFor(x => x.Weight)
            .GreaterThan(0)
            .LessThanOrEqualTo(100)
            .WithMessage("Weight must be between 1 and 100");

        When(x => x.HealthCheck != null, () =>
        {
            RuleFor(x => x.HealthCheck!)
                .SetValidator(new HealthCheckConfigValidator()!)
                .When(x => x.HealthCheck != null);
        });
    }

    private static bool BeValidUrl(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}

public class RouteConfigValidator : AbstractValidator<RouteConfig>
{
    public RouteConfigValidator()
    {
        RuleFor(x => x.PathRegex)
            .NotEmpty()
            .Must(BeValidRegex)
            .WithMessage("Path regex must be a valid regular expression");

        RuleFor(x => x.RateLimitPerMinute)
            .GreaterThanOrEqualTo(0)
            .When(x => x.RateLimitPerMinute.HasValue)
            .WithMessage("Rate limit must be greater than or equal to 0");

        RuleFor(x => x.LoadBalancing)
            .NotEmpty()
            .Must(lb => lb is "RoundRobin" or "WeightedRoundRobin" or "LeastConnections")
            .WithMessage("Load balancing must be 'RoundRobin', 'WeightedRoundRobin', or 'LeastConnections'");

        When(x => x.StickySession != null, () =>
        {
            RuleFor(x => x.StickySession!)
                .SetValidator(new StickySessionConfigValidator()!)
                .When(x => x.StickySession != null);
        });

        When(x => x.RetryPolicy != null, () =>
        {
            RuleFor(x => x.RetryPolicy!)
                .SetValidator(new RetryPolicyValidator()!)
                .When(x => x.RetryPolicy != null);
        });

        When(x => x.CircuitBreaker != null, () =>
        {
            RuleFor(x => x.CircuitBreaker!)
                .SetValidator(new CircuitBreakerValidator()!)
                .When(x => x.CircuitBreaker != null);
        });

        When(x => x.GrpcConfig != null, () =>
        {
            RuleFor(x => x.GrpcConfig!)
                .SetValidator(new GrpcConfigValidator()!)
                .When(x => x.GrpcConfig != null);
        });

        RuleFor(x => x.Targets)
            .NotEmpty()
            .WithMessage("At least one target must be specified");

        RuleForEach(x => x.Targets)
            .SetValidator(new TargetConfigValidator());

        RuleFor(x => x)
            .Must(HaveValidGrpcConfiguration)
            .WithMessage("gRPC routes must have GrpcConfig specified and use HTTPS targets");

	}

    private static bool BeValidRegex(string pattern)
    {
        try
        {
            _ = new Regex(pattern);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool HaveValidGrpcConfiguration(RouteConfig route)
    {
        if (!route.PathRegex.Contains("grpc", StringComparison.OrdinalIgnoreCase))
            return true;

        if (route.GrpcConfig == null)
            return false;

        return route.Targets.All(t => t.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
    }
}

public class ProxyConfigValidator : AbstractValidator<ProxyConfig>
{
    public ProxyConfigValidator()
    {
        //RuleFor(x => x.Api)
		//	.NotNull()
		//	.SetValidator(new ApiConfigValidator());

        //When(x => x.Tls != null, () =>
        //{
        //    RuleFor(x => x.Tls!)
        //        .SetValidator(new TlsConfigValidator()!)
        //        .When(x => x.Tls != null);
        //});

        /*
        // Legacy SSL validation
        When(x => x.SslCertPath != null, () =>
        {
            RuleFor(x => x.SslCertPath)
                .Must(path => File.Exists(path))
                .WithMessage("SSL certificate file not found at specified path");

            RuleFor(x => x.SslCertPassword)
                .NotEmpty()
                .WithMessage("SSL certificate password is required when using certificate file");
        });
        */

        // Ensure only one SSL configuration method is used
        //RuleFor(x => x)
        //    .Must(config => !(config.Tls != null && config.SslCertPath != null))
        //    .WithMessage("Cannot specify both TLS configuration and legacy SSL certificate path");

        RuleFor(x => x.Routes)
            .NotEmpty()
            .WithMessage("At least one route must be specified");

        //RuleForEach(x => x.Routes)
        //    .SetValidator(new RouteConfigValidator());

        RuleFor(x => x)
            .Must(HaveUniqueRoutePatterns)
            .WithMessage("Route patterns must be unique");
    }

    private static bool HaveUniqueRoutePatterns(ProxyConfig config)
    {
        var patterns = config.Routes.Select(r => r.PathRegex);
        return patterns.Count() == patterns.Distinct().Count();
    }
} 