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
                var mistralPayload = new
                {
                    prompt = $"<s>[INST] {prompt} [/INST]",
                    max_tokens = 200,
                    temperature = 0.5,
                    top_p = 0.9,
                    top_k = 50
                };
                var bodyString = JsonConvert.SerializeObject(mistralPayload);
                var bodyBytes = System.Text.Encoding.UTF8.GetBytes(bodyString);
                var request = new InvokeModelRequest
                {
                    ModelId = "mistral.mistral-large-2402-v1:0",
                    ContentType = "application/json",
                    Accept = "application/json",
                    Body = new MemoryStream(bodyBytes)
                };
                var response = await bedrock.InvokeModelAsync(request);
                using var responseReader = new StreamReader(response.Body);
                var responseBody = await responseReader.ReadToEndAsync();
                // Mistral returns {"outputs":[{"text":"..."}]} or similar, so try to extract text
                try
                {
                    var mistralJson = JObject.Parse(responseBody);
                    var outputText = mistralJson["outputs"]?[0]?["text"]?.ToString();
                    return outputText ?? responseBody;
                }
                catch
                {
                    return responseBody;
                }
            }
            catch (Exception ex)
            {
                return $"[LLM ERROR] {ex.Message}";
            }
        }
    }
} 