using System.IO;
using System.Threading.Tasks;
using Amazon.S3;
using Newtonsoft.Json.Linq;

namespace FrontHouse
{
    public static class S3ConfigHelper
    {
        public static async Task<JObject?> LoadConfigJson(IAmazonS3 s3, string bucketName, string key)
        {
            try
            {
                var configResp = await s3.GetObjectAsync(new Amazon.S3.Model.GetObjectRequest
                {
                    BucketName = bucketName,
                    Key = $"{key}/config.json"
                });
                using var configReader = new StreamReader(configResp.ResponseStream);
                var configJson = await configReader.ReadToEndAsync();
                return JObject.Parse(configJson);
            }
            catch
            {
                return null;
            }
        }

        public static string? GetSlackWebhook(JObject config, string type)
        {
            // type: "log" or "messages"
            return config["Slack"]?[type]?.ToString();
        }
    }
} 