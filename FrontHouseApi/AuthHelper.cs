using Microsoft.AspNetCore.Http;
using Amazon.S3;
using Amazon.S3.Model;
using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using StackExchange.Redis;
using Microsoft.Extensions.DependencyInjection;

namespace FrontHouse
{
	public static class AuthHelper
	{
		public class AuthResult
		{
			public bool IsValid { get; set; }
			public string? Token { get; set; }
			public string? Key { get; set; }
			public string? ErrorMessage { get; set; }
		}

		public static async Task<AuthResult> ValidateApiRequest(HttpContext context, IAmazonS3 s3Client)
		{
			var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

			if (!context.Request.Headers.TryGetValue("X-API-Token", out var token) ||
				!context.Request.Headers.TryGetValue("X-API-Key", out var apiKey))
			{
				return new AuthResult { IsValid = false, ErrorMessage = "API token or key is missing." };
			}

			// Try to get cached token from Redis first
			var redis = context.RequestServices.GetRequiredService<IConnectionMultiplexer>();
			var db = redis.GetDatabase();
			var cacheKey = $"auth:token:{apiKey}";
			
			try
			{
				var cachedToken = await db.StringGetAsync(cacheKey);
				if (!cachedToken.IsNullOrEmpty)
				{
					if (cachedToken == token.ToString())
					{
						return new AuthResult
						{
							IsValid = true,
							Token = token,
							Key = apiKey
						};
					}
					else
					{
						return new AuthResult { IsValid = false, ErrorMessage = "Invalid API token for the given key." };
					}
				}
			}
			catch
			{
				// If Redis fails, continue with S3 lookup
			}

			// If not in cache, fetch from S3
			var bucketName = Environment.GetEnvironmentVariable("GIT_MAIN_BUCKET_NAME") ?? "front-house-api";
			var folder = apiKey.ToString(); // top-level folder in the bucket
			var objectKey = $"{folder}/token.txt";

			try
			{
				var response = await s3Client.GetObjectAsync(new GetObjectRequest
				{
					BucketName = bucketName,
					Key = objectKey
				});

				using var reader = new StreamReader(response.ResponseStream);
				var storedToken = (await reader.ReadToEndAsync()).Trim();

				// Cache the token in Redis with 5-minute TTL
				try
				{
					await db.StringSetAsync(cacheKey, storedToken, TimeSpan.FromMinutes(5));
				}
				catch
				{
					// If Redis caching fails, continue without caching
				}

				if (storedToken != token.ToString())
				{
					return new AuthResult { IsValid = false, ErrorMessage = "Invalid API token for the given key." };
				}
			}
			catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
			{
				return new AuthResult { IsValid = false, ErrorMessage = "API key not found." };
			}
			catch (Exception ex)
			{
				return new AuthResult { IsValid = false, ErrorMessage = $"Failed to validate token: {ex.Message}" };
			}

			return new AuthResult
			{
				IsValid = true,
				Token = token,
				Key = apiKey
			};
		}

		public static bool IsAdmin(HttpContext context)
		{
			var adminToken = Environment.GetEnvironmentVariable("ADMIN_TOKEN");
			
			if (string.IsNullOrWhiteSpace(adminToken))
			{
				throw new InvalidOperationException("ADMIN_TOKEN environment variable is not configured. This is required for admin operations.");
			}

			if (context.Request.Headers.TryGetValue("X-Admin-Token", out var suppliedToken) &&
				suppliedToken == adminToken)
			{
				return true;
			}

			return false;
		}
	}
}
