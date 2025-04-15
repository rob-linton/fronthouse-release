using System.Text.Json;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;

namespace FrontHouseClient.Models.Config;

public class ValidationResult
{
    public bool IsValid { get; }
    public IList<ValidationFailure> Errors { get; }

    public ValidationResult(bool isValid, IList<ValidationFailure> errors)
    {
        IsValid = isValid;
        Errors = errors;
    }
}

public class ConfigurationException : Exception
{
    public IList<ValidationFailure> Errors { get; }

    public ConfigurationException(string message, IList<ValidationFailure> errors) 
        : base(FormatMessage(message, errors))
    {
        Errors = errors;
    }

    private static string FormatMessage(string message, IList<ValidationFailure> errors)
    {
        if (errors.Count == 0) return message;
        
        var errorMessages = string.Join("\n  ", errors.Select(e => $"- {e.PropertyName}: {e.ErrorMessage}"));
        return $"{message}\n\nValidation Errors:\n  {errorMessages}";
    }
}

public static class ConfigLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    public static async Task<ProxyConfig> LoadConfigAsync(
        string configPath,
        ILogger? logger = null)
    {
        try
        {
            // Check if file exists
            if (!File.Exists(configPath))
            {
                var error = new ValidationFailure("ConfigFile", $"Configuration file not found at: {configPath}");
                throw new ConfigurationException("Failed to load configuration", new[] { error });
            }

            // Read and parse JSON
            var jsonContent = await File.ReadAllTextAsync(configPath);
            ProxyConfig? config;
            
            try
            {
                config = JsonSerializer.Deserialize<ProxyConfig>(jsonContent, JsonOptions);
            }
            catch (JsonException ex)
            {
                var error = new ValidationFailure("ConfigFile", $"Invalid JSON: {ex.Message}");
                throw new ConfigurationException("Failed to parse configuration", new[] { error });
            }

            if (config == null)
            {
                var error = new ValidationFailure("ConfigFile", "Configuration file is empty or invalid");
                throw new ConfigurationException("Failed to parse configuration", new[] { error });
            }

            // Validate configuration
            var validator = new ProxyConfigValidator();
            var validationResult = await validator.ValidateAsync(config);

            if (!validationResult.IsValid)
            {
                throw new ConfigurationException(
                    "Configuration validation failed",
                    validationResult.Errors);
            }

            logger?.LogInformation("Configuration loaded and validated successfully from {ConfigPath}", configPath);
            return config;
        }
        catch (ConfigurationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var error = new ValidationFailure("ConfigFile", $"Unexpected error: {ex.Message}");
            throw new ConfigurationException("Failed to load configuration", new[] { error });
        }
    }

    public static ProxyConfig LoadConfig(string configPath, ILogger? logger = null)
    {
        return LoadConfigAsync(configPath, logger).GetAwaiter().GetResult();
    }

    public static async Task<ValidationResult> ValidateConfigAsync(
        string configPath,
        ILogger? logger = null)
    {
        try
        {
            await LoadConfigAsync(configPath, logger);
            return new ValidationResult(true, Array.Empty<ValidationFailure>());
        }
        catch (ConfigurationException ex)
        {
            return new ValidationResult(false, ex.Errors);
        }
    }

    public static ValidationResult ValidateConfig(
        string configPath,
        ILogger? logger = null)
    {
        return ValidateConfigAsync(configPath, logger).GetAwaiter().GetResult();
    }
} 