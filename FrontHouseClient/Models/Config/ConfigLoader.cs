using System.Net.Http.Json;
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
        string configKey,
        ILogger? logger = null)
    {
        try
        {
            // Create HttpClient
            using var client = new HttpClient();

            // Get API Key and Token from environment variables
            var apiKey = EnvHelper.Require("KEY");
            var apiToken = EnvHelper.Require("TOKEN");

            // Set headers
            client.DefaultRequestHeaders.Add("X-API-Key", apiKey);
            client.DefaultRequestHeaders.Add("X-API-Token", apiToken);

            // Fetch configuration from API
            var response = await client.GetAsync($"https://api.example.invalid/config/{configKey}");
            response.EnsureSuccessStatusCode();

            // Read and deserialize the response
            var jsonContent = await response.Content.ReadAsStringAsync();
            var config = JsonSerializer.Deserialize<ProxyConfig>(jsonContent, JsonOptions);
			var appConfig = JsonSerializer.Deserialize<AppConfig>(jsonContent, JsonOptions);

			if (config == null)
            {
                throw new ConfigurationException("Failed to deserialize configuration from API", new[] { new ValidationFailure("Config", "Deserialization returned null") });
            }

            if (appConfig == null)
            {
                throw new ConfigurationException("Failed to deserialize AppConfig from API", new[] { new ValidationFailure("AppConfig", "Deserialization returned null") });
            }

            // Validate configuration
            var validator = new AppConfigValidator();
            var validationResult = await validator.ValidateAsync(appConfig);

            if (!validationResult.IsValid)
            {
                throw new ConfigurationException(
                    "Configuration validation failed",
                    validationResult.Errors);
            }

            logger?.LogInformation("Configuration loaded and validated successfully from API");
            return config;
        }
        catch (ConfigurationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var error = new ValidationFailure("Config", $"Unexpected error: {ex.Message}");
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