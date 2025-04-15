using FluentValidation.Results;
using System.Text.Json;

namespace FrontHouseClient.Models.Config;

public static class ConfigValidator
{
    public static (bool IsValid, IList<ValidationFailure> Errors) ValidateConfigFile(string jsonContent)
    {
        try
        {
            var config = JsonSerializer.Deserialize<ProxyConfig>(jsonContent);
            if (config == null)
                return (false, new[] { new ValidationFailure("Config", "Failed to deserialize config file") });

            var validator = new ProxyConfigValidator();
            var result = validator.Validate(config);
            return (result.IsValid, result.Errors);
        }
        catch (JsonException ex)
        {
            return (false, new[] { new ValidationFailure("Config", $"Invalid JSON: {ex.Message}") });
        }
    }

    public static (bool IsValid, IList<ValidationFailure> Errors) ValidateConfigFile(string jsonContent, out ProxyConfig? config)
    {
        try
        {
            config = JsonSerializer.Deserialize<ProxyConfig>(jsonContent);
            if (config == null)
            {
                return (false, new[] { new ValidationFailure("Config", "Failed to deserialize config file") });
            }

            var validator = new ProxyConfigValidator();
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