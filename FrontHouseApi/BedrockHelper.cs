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
                var titanPayload = new
                {
                    inputText = prompt,
                    textGenerationConfig = new
                    {
                        maxTokenCount = 8192,
                        stopSequences = new string[] {},
                        temperature = 0,
                        topP = 1
                    }
                };
                var bodyBytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(titanPayload));
                var request = new InvokeModelRequest
                {
                    ModelId = "amazon.titan-text-express-v1",
                    ContentType = "application/json",
                    Accept = "application/json",
                    Body = new MemoryStream(bodyBytes)
                };
                var response = await bedrock.InvokeModelAsync(request);
                var responseBody = await new StreamReader(response.Body).ReadToEndAsync();
                // Titan returns {"results":[{"outputText":"..."}]} so extract outputText
                try
                {
                    var titanJson = JObject.Parse(responseBody);
                    var outputText = titanJson["results"]?[0]?["outputText"]?.ToString();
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