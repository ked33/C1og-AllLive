using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace AllLive.Core
{
    internal static class DouyinRoomPageParser
    {
        internal static JToken ParseState(string html)
        {
            if (string.IsNullOrEmpty(html)) return null;
            foreach (Match script in Regex.Matches(html, @"<script\b([^>]*)>(.*?)</script\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                var attributes = script.Groups[1].Value;
                var body = script.Groups[2].Value;
                if (Regex.IsMatch(attributes, @"\bid\s*=\s*['""]RENDER_DATA['""]", RegexOptions.IgnoreCase))
                {
                    var state = FindState(ParseJson(Uri.UnescapeDataString(WebUtility.HtmlDecode(body))));
                    if (state != null) return state;
                }
                // Next/Pace flight chunks contain a JSON string, not JavaScript to execute.
                // Decode that string before reading its individual JSON records.
                var push = Regex.Match(body, @"^\s*self\.__(?:next|pace)_f\.push\((.*)\)\s*;?\s*$", RegexOptions.Singleline);
                if (!push.Success) continue;
                var chunk = ParseJson(push.Groups[1].Value) as JArray;
                if (chunk == null || chunk.Count < 2 || chunk[1].Type != JTokenType.String) continue;
                foreach (var record in ((string)chunk[1]).Split('\n'))
                {
                    var separator = record.IndexOf(':');
                    if (separator < 0) continue;
                    var state = FindState(ParseJson(record.Substring(separator + 1)));
                    if (state != null) return state;
                }
            }
            return null;
        }

        private static JToken FindState(JToken root)
        {
            if (IsRoomState(root)) return root;
            var container = root as JContainer;
            if (container == null) return null;
            return container.Descendants().OfType<JProperty>()
                .Where(p => p.Name == "state").Select(p => p.Value).FirstOrDefault(IsRoomState);
        }

        private static bool IsRoomState(JToken state)
        {
            var store = (state as JObject)?["roomStore"] as JObject;
            var info = store?["roomInfo"] as JObject;
            var room = info?["room"] as JObject;
            return room != null && room["status"] != null && (room["id_str"] != null || room["id"] != null);
        }

        private static JToken ParseJson(string text)
        {
            try { return JToken.Parse(text); }
            catch (JsonException) { return null; }
        }

        internal static bool IsChallenge(string html)
        {
            if (string.IsNullOrEmpty(html)) return false;
            // A normal room page loads captcha SDKs. The word "captcha" alone proves nothing.
            // The caller first attempts valid room-state parsing, then checks challenge markers.
            return html.IndexOf("验证码中间页", StringComparison.OrdinalIgnoreCase) >= 0
                || Regex.IsMatch(html, @"(?:\bvar\s+|\bwindow\.)verify_data\s*=", RegexOptions.IgnoreCase)
                || Regex.IsMatch(html, @"['""]verify_data['""]\s*:", RegexOptions.IgnoreCase);
        }

        internal static string ExtractRoomId(string html)
        {
            if (string.IsNullOrEmpty(html)) return null;
            // Current pages also expose data-room-info as HTML-escaped JSON.
            var attribute = Regex.Match(html, @"\bdata-room-info\s*=\s*['""](.*?)['""]", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (attribute.Success)
            {
                var info = ParseJson(WebUtility.HtmlDecode(attribute.Groups[1].Value)) as JObject;
                var id = (string)info?["roomId"];
                if (IsInternalRoomId(id)) return id;
            }
            var decoded = WebUtility.HtmlDecode(html).Replace("\\\"", "\"");
            var match = Regex.Match(decoded, @"""(?:roomId|room_id)""\s*:\s*""(\d{17,20})""");
            return match.Success ? match.Groups[1].Value : null;
        }

        internal static bool IsInternalRoomId(string id) => id != null && Regex.IsMatch(id, @"^\d{17,20}$");
    }
}
