using Newtonsoft.Json.Linq;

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

        public static string FormatLogSummary(JObject log)
        {
            var ip = log["transaction"]?["client_ip"]?.ToString();
            var time = log["transaction"]?["time_stamp"]?.ToString();
            var method = log["transaction"]?["request"]?["method"]?.ToString();
            var path = log["transaction"]?["request"]?["uri"]?.ToString();
            var rule = log["transaction"]?["messages"]?.First?["message"]?.ToString();
            var ruleId = log["transaction"]?["messages"]?.First?["details"]?["ruleId"]?.ToString();
            var severity = log["transaction"]?["messages"]?.First?["details"]?["severity"]?.ToString();
            return
$@"*OWASP Log Alert*
*Time:* {time}
*Client IP:* {ip}
*Method/Path:* {method} {path}
*Rule:* {rule} (ID: {ruleId}, Severity: {severity})";
        }

        public static string BuildLLMPrompt(JObject log, string rawJson)
        {
            return "You are a security analyst. Summarize the following ModSecurity/OWASP log and provide actionable advice for remediation. Log:\n" + rawJson;
        }
    }
} 