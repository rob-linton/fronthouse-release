using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Amazon.S3;
using Amazon.S3.Model;

namespace FrontHouse.Common
{
    public static class SlackChannelHelper
    {
        public static async Task<(string? id, string? name)> GetChannelForTenant(IAmazonS3 s3, string bucket, string key, string kind)
        {
            try
            {
                var obj = await s3.GetObjectAsync(bucket, $"{key}/channel-{kind}.txt");
                using var reader = new StreamReader(obj.ResponseStream);
                var content = await reader.ReadToEndAsync();
                try
                {
                    var json = JsonDocument.Parse(content).RootElement;
                    var id = json.GetProperty("id").GetString();
                    var name = json.GetProperty("name").GetString();
                    return (id, name);
                }
                catch
                {
                    // fallback for legacy plain id
                    return (content, null);
                }
            }
            catch { return (null, null); }
        }

        public static async Task<bool> PostToSlackChannel(HttpClient httpClient, string channelId, string text, string botToken)
        {
            if (string.IsNullOrWhiteSpace(channelId))
                return false;
            var payload = new { channel = channelId, text };
            var request = new HttpRequestMessage(HttpMethod.Post, "https://slack.com/api/chat.postMessage");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", botToken);
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            var response = await httpClient.SendAsync(request);

            var responseContent = await response.Content.ReadAsStringAsync();
            try
            {
                using var doc = JsonDocument.Parse(responseContent);
                var root = doc.RootElement;
                bool ok = root.GetProperty("ok").GetBoolean();
                if (!ok)
                {
                    var error = root.TryGetProperty("error", out var errProp) ? errProp.GetString() : "unknown";
                    Console.WriteLine($"Slack API error: {error}");
                }
                return ok;
            }
            catch
            {
                Console.WriteLine("Failed to parse Slack API response: " + responseContent);
                return false;
            }
        }
    }
} 