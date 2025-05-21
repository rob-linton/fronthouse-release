using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace FrontHouse
{
    public static class SlackHelper
    {
        public static async Task SendSlackMessage(HttpClient http, string webhookUrl, string message)
        {
            var payload = new { text = message };
            await http.PostAsync(webhookUrl, new StringContent(JsonConvert.SerializeObject(payload), System.Text.Encoding.UTF8, "application/json"));
        }
    }
} 