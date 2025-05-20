using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Newtonsoft.Json;

namespace FrontHouse
{
    public static class SlackHelper
    {
        public static async Task SendSlackMessage(HttpContext context, string webhookUrl, string message)
        {
            var http = context.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient();
            var payload = new { text = message };
            await http.PostAsync(webhookUrl, new StringContent(JsonConvert.SerializeObject(payload), System.Text.Encoding.UTF8, "application/json"));
        }
    }
} 