using System;
using System.IO;
using System.Text.RegularExpressions;

namespace FrontHouse.Helpers
{
    public static class ValidationHelper
    {
        private static readonly Regex SafePathRegex = new Regex(@"^[a-zA-Z0-9\-_/\.]+$", RegexOptions.Compiled);
        private static readonly Regex SafeKeyRegex = new Regex(@"^[a-zA-Z0-9\-_]+$", RegexOptions.Compiled);
        
        public static bool IsValidPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            // Check for path traversal attempts
            if (path.Contains("..") || path.Contains("~") || Path.IsPathRooted(path))
                return false;

            // Check for null bytes
            if (path.Contains('\0'))
                return false;

            // Ensure path matches safe pattern
            return SafePathRegex.IsMatch(path);
        }

        public static bool IsValidKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key) || key.Length > 64)
                return false;

            return SafeKeyRegex.IsMatch(key);
        }

        public static bool IsValidJsonSize(long contentLength, long maxSizeBytes = 10 * 1024 * 1024) // Default 10MB
        {
            return contentLength > 0 && contentLength <= maxSizeBytes;
        }

        public static string SanitizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;

            // Remove any path traversal attempts
            path = path.Replace("..", string.Empty)
                      .Replace("~", string.Empty)
                      .Replace('\0', ' ');

            // Remove any absolute path indicators
            if (Path.IsPathRooted(path))
            {
                path = Path.GetFileName(path) ?? string.Empty;
            }

            // Normalize slashes
            path = path.Replace('\\', '/');

            // Remove double slashes
            while (path.Contains("//"))
            {
                path = path.Replace("//", "/");
            }

            // Remove leading/trailing slashes
            path = path.Trim('/');

            return path;
        }
    }
} 