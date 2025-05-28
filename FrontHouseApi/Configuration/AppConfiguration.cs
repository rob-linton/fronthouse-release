using System;
using System.Collections.Generic;

namespace FrontHouse.Configuration
{
    public static class AppConfiguration
    {
        private static readonly Dictionary<string, string?> _cachedValues = new();
        private static bool _isValidated = false;

        public static string BucketName => GetRequired("GIT_MAIN_BUCKET_NAME");
        public static string AwsAccessKeyId => GetRequired("GIT_AWS_ACCESS_KEY_ID");
        public static string AwsSecretAccessKey => GetRequired("GIT_AWS_SECRET_ACCESS_KEY");
        public static string AwsRegion => GetRequired("GIT_AWS_REGION");
        public static string? SlackBotToken => GetOptional("SLACK_BOT_TOKEN");
        public static string AdminToken => GetRequired("ADMIN_TOKEN");
        public static string RedisConnection => GetRequired("REDIS_CONNECTION");

        public static void ValidateConfiguration()
        {
            if (_isValidated) return;

            var errors = new List<string>();

            // Required environment variables
            var required = new[]
            {
                "GIT_MAIN_BUCKET_NAME",
                "GIT_AWS_ACCESS_KEY_ID",
                "GIT_AWS_SECRET_ACCESS_KEY",
                "GIT_AWS_REGION",
                "ADMIN_TOKEN",
                "REDIS_CONNECTION"
            };

            foreach (var key in required)
            {
                var value = Environment.GetEnvironmentVariable(key);
                if (string.IsNullOrWhiteSpace(value))
                {
                    errors.Add($"Missing required environment variable: {key}");
                }
                else
                {
                    _cachedValues[key] = value;
                }
            }

            // Optional environment variables
            var optional = new[] { "SLACK_BOT_TOKEN" };
            foreach (var key in optional)
            {
                _cachedValues[key] = Environment.GetEnvironmentVariable(key);
            }

            if (errors.Count > 0)
            {
                throw new InvalidOperationException(
                    "Configuration validation failed:\n" + string.Join("\n", errors));
            }

            _isValidated = true;
        }

        private static string GetRequired(string key)
        {
            if (!_isValidated)
            {
                ValidateConfiguration();
            }

            if (_cachedValues.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }

            throw new InvalidOperationException($"Required environment variable '{key}' is not set");
        }

        private static string? GetOptional(string key)
        {
            if (!_isValidated)
            {
                ValidateConfiguration();
            }

            return _cachedValues.TryGetValue(key, out var value) ? value : null;
        }
    }
} 