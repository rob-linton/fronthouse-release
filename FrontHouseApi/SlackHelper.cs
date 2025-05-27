using System.Net.Http;
using System.Threading.Tasks;
using FrontHouse.Common;

namespace FrontHouse
{
    public static class SlackHelper
    {
        public static async Task<bool> SendSlackMessage(HttpClient http, string channelId, string message, string botToken)
        {
            return await SlackChannelHelper.PostToSlackChannel(http, channelId, message, botToken);
        }
    }
} 