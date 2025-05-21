using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace FrontHouse
{
    public static class OwaspLogHelper
    {
        public static string ExtractRuleId(JObject logJson)
        {
            // Try original format
            var ruleId = logJson["transaction"]?["messages"]?.First?["details"]?["ruleId"]?.ToString();
            if (!string.IsNullOrEmpty(ruleId))
                return ruleId;

            // Try new format: parse from audit_data.messages[0]
            var msg = logJson["audit_data"]?["messages"]?.First?.ToString();
            if (!string.IsNullOrEmpty(msg))
            {
                var match = Regex.Match(msg, @"\[id\s+""(?<id>[^""]+)""\]");
                if (match.Success)
                    return match.Groups["id"].Value;
            }
            return "unknown";
        }

        public static string ExtractUriPath(JObject logJson)
        {
            // Try original format
            var uri = logJson["transaction"]?["request"]?["uri"]?.ToString();
            if (!string.IsNullOrEmpty(uri))
                return uri.Split('?')[0].Trim('/');

            // Try new format: parse from request.request_line
            var reqLine = logJson["request"]?["request_line"]?.ToString();
            if (!string.IsNullOrEmpty(reqLine))
            {
                var match = Regex.Match(reqLine, @"\s([^\s\?]+)");
                if (match.Success)
                    return match.Groups[1].Value.Trim('/');
            }
            return "/";
        }

        public static string ExtractFilename(JObject logJson)
        {
            // Try original format
            var file = logJson["transaction"]?["messages"]?.First?["details"]?["file"]?.ToString();
            if (!string.IsNullOrEmpty(file))
                return file;

            // Try new format: parse from audit_data.messages[0]
            var msg = logJson["audit_data"]?["messages"]?.First?.ToString();
            if (!string.IsNullOrEmpty(msg))
            {
                var match = Regex.Match(msg, @"\[file\s+""(?<file>[^""]+)""\]");
                if (match.Success)
                    return match.Groups["file"].Value;
            }
            return "unknown";
        }

        public static string ExtractLineNumber(JObject logJson)
        {
            // Try original format
            var line = logJson["transaction"]?["messages"]?.First?["details"]?["lineNumber"]?.ToString();
            if (!string.IsNullOrEmpty(line))
                return line;

            // Try new format: parse from audit_data.messages[0]
            var msg = logJson["audit_data"]?["messages"]?.First?.ToString();
            if (!string.IsNullOrEmpty(msg))
            {
                var match = Regex.Match(msg, @"\[line\s+""(?<line>\d+)""\]");
                if (match.Success)
                    return match.Groups["line"].Value;
            }
            return "unknown";
        }

        public static string FormatLogSummary(JObject log, string key)
        {
            // Detect format
            bool isNewFormat = log["audit_data"] != null;

            if (!isNewFormat)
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
            else
            {
                // New format
                var tx = log["transaction"];
                var req = log["request"];
                var resp = log["response"];
                var audit = log["audit_data"];

                var ip = tx?["remote_address"]?.ToString();
                var clientPort = tx?["remote_port"]?.ToString();
                var hostIp = tx?["local_address"]?.ToString();
                var hostPort = tx?["local_port"]?.ToString();
                var time = tx?["time"]?.ToString();
                var uniqueId = tx?["transaction_id"]?.ToString();
                var reqLine = req?["request_line"]?.ToString();
                string? method = null, path = null, httpVersion = null;
                if (!string.IsNullOrEmpty(reqLine))
                {
                    var match = Regex.Match(reqLine, @"^(\S+)\s+(\S+)\s+HTTP\/([0-9.]+)");
                    if (match.Success)
                    {
                        method = match.Groups[1].Value;
                        path = match.Groups[2].Value;
                        httpVersion = match.Groups[3].Value;
                    }
                }
                var respCode = resp?["status"]?.ToString();
                JArray messages;
                if (audit != null && audit["messages"] is JArray arr)
                {
                    messages = arr;
                }
                else if (audit != null && audit["messages"] != null)
                {
                    messages = audit["messages"]!.ToObject<JArray>() ?? new JArray();
                }
                else
                {
                    messages = new JArray();
                }
                var producerArr = audit != null ? audit["producer"] as JArray : null;
                var modsec = (producerArr != null && producerArr.Count > 0) ? producerArr[0]?.ToString() : "(none)";
                var crs = (producerArr != null && producerArr.Count > 1) ? producerArr[1]?.ToString() : "(none)";
                var engine = audit != null ? audit["engine_mode"]?.ToString() : "(none)";

                string FormatMessages(JArray? arr)
                {
                    if (arr == null || arr.Count == 0) return "(none)";
                    return string.Join("\n", arr.Select(m => $"> {m}"));
                }

                return
$@"*🚨 OWASP Log Alert for {key} 🚨*
*Time:* {time}
*Unique ID:* {uniqueId}
*Client:* {ip}:{clientPort}
*Host:* {hostIp}:{hostPort}
*Method/Path:* {method} {path} (HTTP/{httpVersion})
*Response Code:* {respCode}

*Messages:*
{FormatMessages(messages)}

*ModSecurity Info:*
- ModSecurity: {modsec}
- CRS: {crs}
- Engine: {engine}
";
            }
        }

        public static string BuildLLMPrompt(JObject log, string rawJson)
        {
            return @"You are a security analyst. The following input is a ModSecurity/OWASP log in JSON format. 
Analyze it and return your response using the owasp-crs ruleset as a guide.


Input JSON:
" + rawJson;
        }
    }
} 