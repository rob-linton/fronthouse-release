using Newtonsoft.Json.Linq;
using System.Collections.Generic;

namespace FrontHouse
{
    public static class OwaspLogHelper
    {
        public static string ExtractRuleId(JObject logJson)
        {
            return logJson["transaction"]?["messages"]?.First?["details"]?["ruleId"]?.ToString() ?? "unknown";
        }

        public static string ExtractUriPath(JObject logJson)
        {
            var uri = logJson["transaction"]?["request"]?["uri"]?.ToString() ?? "/";
            return uri.Split('?')[0].Trim('/');
        }

        public static string FormatLogSummary(JObject log, string key)
        {
            var tx = log["transaction"];
            var ip = tx?["client_ip"]?.ToString();
            var clientPort = tx?["client_port"]?.ToString();
            var hostIp = tx?["host_ip"]?.ToString();
            var hostPort = tx?["host_port"]?.ToString();
            var time = tx?["time_stamp"]?.ToString();
            var uniqueId = tx?["unique_id"]?.ToString();
            var method = tx?["request"]?["method"]?.ToString();
            var path = tx?["request"]?["uri"]?.ToString();
            var httpVersion = tx?["request"]?["http_version"]?.ToString();
            var respCode = tx?["response"]?["http_code"]?.ToString();
            var messages = tx?["messages"] as JArray;
            var producer = tx?["producer"];
            var modsec = producer?["modsecurity"]?.ToString();
            var connector = producer?["connector"]?.ToString();
            var engine = producer?["secrules_engine"]?.ToString();
            var components = producer?["components"] as JArray;

            string FormatTags(JArray? arr)
            {
                if (arr == null) return "(none)";
                return string.Join(", ", arr.Select(t => t.ToString()));
            }
            string FormatComponents(JArray? arr)
            {
                if (arr == null) return "(none)";
                return string.Join(", ", arr.Select(t => t.ToString()));
            }
            string FormatMessage(JObject msg)
            {
                var lines = new List<string>();
                foreach (var prop in msg.Properties())
                {
                    if (prop.Value is JObject obj)
                    {
                        lines.Add($"> *{prop.Name}:* ");
                        foreach (var sub in obj.Properties())
                        {
                            if (sub.Value is JArray arr)
                                lines.Add($">   *{sub.Name}:* {FormatTags(arr)}");
                            else
                                lines.Add($">   *{sub.Name}:* {sub.Value}");
                        }
                    }
                    else if (prop.Value is JArray arr)
                    {
                        lines.Add($"> *{prop.Name}:* {FormatTags(arr)}");
                    }
                    else
                    {
                        lines.Add($"> *{prop.Name}:* {prop.Value} ");
                    }
                }
                return string.Join("\n", lines);
            }
            string FormatSingleMessage(JArray? msgs)
            {
                if (msgs == null || msgs.Count == 0) return "(none)";
                if (msgs[0] is JObject msgObj)
                    return FormatMessage(msgObj);
                return "(none)";
            }

            return
$@"*🚨 OWASP Log Alert for {key} 🚨*
*Time:* {time}
*Unique ID:* {uniqueId}
*Client:* {ip}:{clientPort}
*Host:* {hostIp}:{hostPort}
*Method/Path:* {method} {path} (HTTP/{httpVersion})
*Response Code:* {respCode}

*Message:*
{FormatSingleMessage(messages)}

*ModSecurity Info:*
- ModSecurity: {modsec}
- Connector: {connector}
- Engine: {engine}
- Components: {FormatComponents(components)}
";
        }

        public static string BuildLLMPrompt(JObject log, string rawJson)
        {
            return @"You are a security analyst. The following input is a ModSecurity/OWASP log in JSON format. 
Analyze it and return your response beautifully formatted for slack with the following 6 sections:
- Summary: a concise summary of the event that was triggered
- Risk: a risk assessment (e.g., low/medium/high/critical) and why
- Location: State the file name and the line number of the rule (contained in file:/etc/modsecurity.d/owasp-crs/rules/*.conf key in the JSON) and the lineNumber: key in the JSON)
- Rule: The rule ID that triggered the event
- Recommendation: A recommendation on how to fix the issue
- Additional Info: Any other relevant information. Use the owasp-crs ruleset as your reference

Input JSON:
" + rawJson;
        }
    }
} 