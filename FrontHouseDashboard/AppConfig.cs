using System.IO;
using Newtonsoft.Json;

namespace RedisGraphViewer
{
    public class AppConfig
    {
        public string RedisConnection { get; set; }
        public string Prefix { get; set; } = "CLIENT";

        public static AppConfig Load(string path)
        {
            return JsonConvert.DeserializeObject<AppConfig>(File.ReadAllText(path));
        }

        public void Save(string path)
        {
            File.WriteAllText(path, JsonConvert.SerializeObject(this, Formatting.Indented));
        }
    }
}