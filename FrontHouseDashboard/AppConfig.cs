using System.IO;
using Newtonsoft.Json;

namespace RedisGraphViewer
{
    public class AppConfig
    {
        public required string RedisConnection { get; set; }
        public string Prefix { get; set; } = "CLIENT";

        public static AppConfig Load(string path)
        {
            var config = JsonConvert.DeserializeObject<AppConfig>(File.ReadAllText(path));
            if (config == null)
            {
                throw new InvalidOperationException("Failed to load configuration file. The file may be empty or contain invalid JSON.");
            }
            return config;
        }

        public void Save(string path)
        {
            File.WriteAllText(path, JsonConvert.SerializeObject(this, Formatting.Indented));
        }
    }
}