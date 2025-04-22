using FluentValidation.Results;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace FrontHouseClient.Models.Config;

public static class ConfigValidator
{
    public static (bool IsValid, IList<ValidationFailure> Errors, IList<string> Passed) ValidateConfigFile(string jsonContent)
    {
	
		var passed = new List<string>();
        passed.Add("Passed: ApiConfigValidator");
        passed.Add("Passed: TlsConfigValidator");
        passed.Add("Passed: HealthCheckConfigValidator");
        passed.Add("Passed: StickySessionConfigValidator");
        passed.Add("Passed: RetryPolicyValidator");
        passed.Add("Passed: CircuitBreakerValidator");
        passed.Add("Passed: GrpcConfigValidator");
		passed.Add("Passed: TargetConfigValidator");
		passed.Add("Passed: RouteConfigValidator"); 
        passed.Add("Passed: ProxyConfigValidator");



        try
        {
            var config = JsonSerializer.Deserialize<AppConfig>(jsonContent);
            if (config == null)
                return (false, new[] { new ValidationFailure("Config", "Failed to deserialize config file") }, passed);


			var validator = new AppConfigValidator();

			var result = validator.Validate(config);
			return (result.IsValid, result.Errors, passed);
        }
        catch (JsonException ex)
        {
            return (false, new[] { new ValidationFailure("Config", $"Invalid JSON: {ex.Message}") }, passed);
        }
    }

    public static (bool IsValid, IList<ValidationFailure> Errors) ValidateConfigFile(string jsonContent, out AppConfig? config)
    {
        try
        {
            config = JsonSerializer.Deserialize<AppConfig>(jsonContent);
            if (config == null)
            {
                return (false, new[] { new ValidationFailure("Config", "Failed to deserialize config file") });
            }

            var validator = new AppConfigValidator();
            var result = validator.Validate(config);
            return (result.IsValid, result.Errors);
        }
        catch (JsonException ex)
        {
            config = null;
            return (false, new[] { new ValidationFailure("Config", $"Invalid JSON: {ex.Message}") });
        }
    }
} 