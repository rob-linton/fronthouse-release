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
    public static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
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
            var apiBaseUrl = EnvHelper.Get("API_BASE_URL", "https://api.example.invalid");

            // Set headers
            client.DefaultRequestHeaders.Add("X-API-Key", apiKey);
            client.DefaultRequestHeaders.Add("X-API-Token", apiToken);

            // Fetch configuration from API
            var response = await client.GetAsync($"{apiBaseUrl}/config/{configKey}");
            response.EnsureSuccessStatusCode();

            // Read and deserialize the response
            var jsonContent = await response.Content.ReadAsStringAsync();
            var config = JsonSerializer.Deserialize<ProxyConfig>(jsonContent, JsonOptions);
			var appConfig = JsonSerializer.Deserialize<AppConfig>(jsonContent, JsonOptions);

			if (config == null)
            {
                throw new ConfigurationException("Failed to deserialize configuration from API", new[] { new ValidationFailure("Config", "Deserialization returned null") });
            }

            // Optional verification logging
            logger?.LogInformation($"Loaded config comment: {config.Comment}");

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
            Console.WriteLine($"❌ [ConfigLoader] Failed to load configuration: {ex.Message}");
            // Fail open: return a minimal config
            return new ProxyConfig();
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

    public static async Task DownloadOwaspCrsFilesAsync(
        string configKey,
        string localFolderPath,
        ILogger? logger = null)
    {
        try
        {
            using var client = new HttpClient();

            var apiKey = EnvHelper.Require("KEY");
            var apiToken = EnvHelper.Require("TOKEN");
            var apiBaseUrl = EnvHelper.Get("API_BASE_URL", "https://api.example.invalid");

            client.DefaultRequestHeaders.Add("X-API-Key", apiKey);
            client.DefaultRequestHeaders.Add("X-API-Token", apiToken);

            var filesResponse = await client.GetAsync($"{apiBaseUrl}/owasp-crs/{configKey}/files");
            filesResponse.EnsureSuccessStatusCode();

            var filesJson = await filesResponse.Content.ReadAsStringAsync();
            var files = JsonSerializer.Deserialize<List<string>>(filesJson, JsonOptions);

            if (files == null)
            {
                throw new ConfigurationException("Failed to deserialize OWASP CRS file list from API", new[] { new ValidationFailure("Files", "Deserialization returned null") });
            }

            foreach (var file in files)
            {
                var encodedFilePath = string.Join("/",
                    file.Split('/').Select(Uri.EscapeDataString));

                var fileUrl = $"{apiBaseUrl}/owasp-crs/{configKey}/files/{encodedFilePath}";
                var localFilePath = Path.Combine(localFolderPath, file);

                Directory.CreateDirectory(Path.GetDirectoryName(localFilePath)!);

                var fileResponse = await client.GetAsync(fileUrl);
                fileResponse.EnsureSuccessStatusCode();

                await using var fileStream = File.Create(localFilePath);
                await fileResponse.Content.CopyToAsync(fileStream);

                logger?.LogInformation($"Downloaded OWASP CRS file: {file}");
            }

            logger?.LogInformation("All OWASP CRS files downloaded successfully.");
        }
        catch (ConfigurationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var error = new ValidationFailure("OWASP CRS Files", $"Unexpected error: {ex.Message}");
            throw new ConfigurationException("Failed to download OWASP CRS files", new[] { error });
        }
    }
} 