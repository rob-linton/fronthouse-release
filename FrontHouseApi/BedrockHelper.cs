using System;
using System.IO;
using System.Threading.Tasks;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FrontHouse
{
    public static class BedrockHelper
    {
        public static async Task<string> GetLLMResponse(IAmazonBedrockRuntime bedrock, string prompt)
        {
            try
            {
                var bodyBytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new
                {
                    prompt = prompt,
                    max_tokens_to_sample = 512,
                    temperature = 0.2
                }));
                var request = new InvokeModelRequest
                {
                    ModelId = "anthropic.claude-v2",
                    ContentType = "application/json",
                    Accept = "application/json",
                    Body = new MemoryStream(bodyBytes)
                };
                var response = await bedrock.InvokeModelAsync(request);
                var responseBody = await new StreamReader(response.Body).ReadToEndAsync();
                var responseJson = JObject.Parse(responseBody);
                return responseJson["completion"]?.ToString() ?? responseBody;
            }
            catch (Exception ex)
            {
                return $"[LLM ERROR] {ex.Message}";
            }
        }
    }
} 