using AllLive.Core.Helper;
using AllLive.Core.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace AllLive.Core
{
    // Pure selection over the room response: no extra network requests on the first-frame path.
    internal static class DouyinStreamSelector
    {
        private sealed class QualityStream
        {
            public string Key;
            public string Name;
            public int Level;
            public int Width;
            public int Height;
            public double Bitrate;
            public double Fps;
            public string Codec;
            public string RequestCodec;
            public string AliasOf;
            public List<string> Urls = new List<string>();
            public long Pixels => (long)Width * Height;
        }

        public static List<LivePlayQuality> GetQualities(JObject streamUrl, string roomId)
        {
            if (streamUrl == null) return new List<LivePlayQuality>();
            var primary = streamUrl["live_core_sdk_data"]?["pull_data"] as JObject;
            var pulls = new List<JObject>();
            if (primary != null) pulls.Add(primary);
            var pullDatas = streamUrl["pull_datas"] as JObject;
            if (pullDatas != null) pulls.AddRange(pullDatas.Properties().Select(p => p.Value).OfType<JObject>());

            // Keep options and streams from the same response branch together. A malformed/empty
            // branch must not prevent use of another valid branch or the legacy maps.
            JObject selectedPull = null;
            JObject streams = null;
            foreach (var pull in pulls)
            {
                var data = ParseObject(pull["stream_data"])?["data"] as JObject;
                if (data == null || !data.Properties().Any(p => IsVideoKey(p.Name) && HasUrl((p.Value as JObject)?["main"]))) continue;
                selectedPull = pull;
                streams = data;
                break;
            }

            var definitions = selectedPull?["options"]?["qualities"] as JArray
                ?? primary?["options"]?["qualities"] as JArray;
            var groups = new List<QualityStream>();
            if (definitions != null)
            {
                foreach (var definition in definitions.OfType<JObject>())
                {
                    var key = CanonicalKey((string)definition["sdk_key"]);
                    if (string.IsNullOrEmpty(key)) key = KeyFromName((string)definition["name"]);
                    if (!IsVideoKey(key) || groups.Any(g => g.Key == key)) continue;
                    groups.Add(new QualityStream
                    {
                        Key = key,
                        Name = (string)definition["name"] ?? DefaultName(key),
                        Level = (int)Math.Min(ReadNumber(definition, "level"), 1000) * 10
                    });
                }
            }

            // Some API responses omit options. Recover only recognized video qualities;
            // audio-only keys such as ao must never become the default video stream.
            var availableKeys = new List<string>();
            if (streams != null) availableKeys.AddRange(streams.Properties().Select(p => p.Name));
            foreach (var mapName in new[] { "flv_pull_url", "hls_pull_url_map" })
            {
                var map = streamUrl[mapName] as JObject;
                if (map != null) availableKeys.AddRange(map.Properties().Select(p => p.Name));
            }
            foreach (var rawKey in availableKeys)
            {
                var key = CanonicalKey(rawKey);
                if (!IsVideoKey(key) || groups.Any(g => g.Key == key)) continue;
                groups.Add(new QualityStream { Key = key, Name = DefaultName(key), Level = DefaultLevel(key) });
            }

            foreach (var group in groups)
            {
                if (group.Level <= 0) group.Level = DefaultLevel(group.Key);
                var stream = streams?.Properties()
                    .FirstOrDefault(p => CanonicalKey(p.Name) == group.Key)?.Value as JObject;
                var main = stream?["main"] as JObject;
                var parameters = ParseObject(main?["sdk_params"]);
                group.RequestCodec = (string)parameters?.GetValue("VCodec", StringComparison.OrdinalIgnoreCase);
                group.Codec = NormalizeCodec(group.RequestCodec);
                group.Width = ReadDimension(parameters, "vwidth");
                group.Height = ReadDimension(parameters, "vheight");
                if (group.Pixels == 0)
                {
                    var resolution = Regex.Match((string)parameters?["resolution"] ?? "", @"^(\d+)\s*[xX*]\s*(\d+)$");
                    int width, height;
                    if (resolution.Success && int.TryParse(resolution.Groups[1].Value, out width)
                        && int.TryParse(resolution.Groups[2].Value, out height)
                        && width > 0 && height > 0 && width <= 32768 && height <= 32768)
                    {
                        group.Width = width;
                        group.Height = height;
                    }
                }
                group.Bitrate = ReadNumber(parameters, "vbitrate");
                group.Fps = ReadNumber(parameters, "fps");
                if (group.Fps == 0) group.Fps = ReadNumber(parameters, "vfps");
                AddUrl(group, (string)main?["flv"]);
                AddUrl(group, (string)main?["hls"]);

                // Exact-quality map fallback only. Do not add lower qualities as "lines",
                // or prefer a legacy FLV of unknown quality over a valid SDK HLS stream.
                if (group.Urls.Count == 0)
                {
                    foreach (var mapName in new[] { "flv_pull_url", "hls_pull_url_map" })
                    {
                        var map = streamUrl[mapName] as JObject;
                        if (map == null) continue;
                        foreach (var property in map.Properties().Where(p => CanonicalKey(p.Name) == group.Key))
                            AddUrl(group, (string)property.Value);
                    }
                }
            }
            groups = groups.Where(g => g.Urls.Count > 0).ToList();

            // origin is sometimes an alias for hd (including responses without metadata).
            // Compare the actual selected resource, retaining quality/signing query parameters.
            foreach (var origin in groups.Where(g => g.Key == "origin"))
            {
                var alias = groups.Where(g => g.Key != "origin" && SameStream(origin, g))
                    .OrderByDescending(g => g.Level).FirstOrDefault();
                if (alias == null) continue;
                origin.Level = alias.Level;
                origin.AliasOf = alias.Key;
                if (origin.Pixels == 0) { origin.Width = alias.Width; origin.Height = alias.Height; }
                if (origin.Bitrate == 0) origin.Bitrate = alias.Bitrate;
                if (origin.Fps == 0) origin.Fps = alias.Fps;
                if (string.IsNullOrEmpty(origin.Codec)) origin.Codec = alias.Codec;
            }
            groups = groups.OrderByDescending(g => g.Level).ToList();

            // Sort comparable, known metadata in their existing slots. Missing metadata is
            // not evidence of low quality. Bitrate alone is not comparable across codecs.
            foreach (var codec in groups.Select(g => g.Codec).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList())
                ReorderKnown(groups, g => g.Codec == codec && g.Bitrate > 0,
                    known => known.OrderByDescending(g => g.Bitrate));
            ReorderKnown(groups, g => g.Pixels > 0,
                known => known.OrderByDescending(g => g.Pixels).ThenByDescending(g => g.Fps));

            var result = new List<LivePlayQuality>();
            foreach (var group in groups)
            {
                var name = group.Name;
                if (group.Pixels > 0) name += $" ({group.Width}×{group.Height})";
                result.Add(new LivePlayQuality { Id = group.Key, Quality = name, Sort = groups.Count - result.Count, Data = group.Urls });
                CoreDebug.Log(() => $"[Douyin] 清晰度候选 roomId={roomId} quality={name} sdkKey={group.Key} resolution={group.Width}x{group.Height} bitrate={group.Bitrate} fps={group.Fps} codec={group.Codec} aliasOf={group.AliasOf} urls={string.Join(";", group.Urls.Select(DescribeUrl))}");
            }
            CoreDebug.Log(() => $"[Douyin] 画质排序 roomId={roomId} order={string.Join(",", result.Select(q => q.Id))} default={result.FirstOrDefault()?.Quality}");
            return result;
        }

        private static void ReorderKnown(List<QualityStream> groups, Func<QualityStream, bool> predicate,
            Func<IEnumerable<QualityStream>, IOrderedEnumerable<QualityStream>> order)
        {
            var indexes = Enumerable.Range(0, groups.Count).Where(i => predicate(groups[i])).ToList();
            var sorted = order(indexes.Select(i => groups[i])).ToList();
            for (var i = 0; i < indexes.Count; i++) groups[indexes[i]] = sorted[i];
        }

        private static bool SameStream(QualityStream first, QualityStream second)
        {
            if (!string.IsNullOrEmpty(first.Codec) && !string.IsNullOrEmpty(second.Codec) && first.Codec != second.Codec) return false;
            if (first.Pixels > 0 && second.Pixels > 0 && first.Pixels != second.Pixels) return false;
            return StreamIdentity(first.Urls[0]) == StreamIdentity(second.Urls[0]);
        }

        private static string StreamIdentity(string url)
        {
            var uri = new Uri(url);
            // codec is appended by AddUrl; all other query parameters remain significant.
            var query = string.Join("&", uri.Query.TrimStart('?').Split('&')
                .Where(p => !p.StartsWith("codec=", StringComparison.OrdinalIgnoreCase)));
            return uri.GetLeftPart(UriPartial.Path) + "?" + query;
        }

        private static JObject ParseObject(JToken value)
        {
            if (value is JObject obj) return obj;
            if (value == null || value.Type != JTokenType.String) return null;
            try { return JObject.Parse((string)value); }
            catch (Newtonsoft.Json.JsonException) { return null; }
        }

        private static double ReadNumber(JObject obj, string key)
        {
            double number;
            var value = obj?.GetValue(key, StringComparison.OrdinalIgnoreCase);
            return double.TryParse(value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                && number > 0 && !double.IsInfinity(number) ? number : 0;
        }

        private static int ReadDimension(JObject obj, string key)
        {
            var value = ReadNumber(obj, key);
            return value <= 32768 ? (int)value : 0;
        }

        private static bool HasUrl(JToken main)
        {
            return main is JObject && (IsHttpUrl((string)main["flv"]) || IsHttpUrl((string)main["hls"]));
        }

        private static bool IsHttpUrl(string url)
        {
            Uri uri;
            return Uri.TryCreate(url, UriKind.Absolute, out uri) && (uri.Scheme == "http" || uri.Scheme == "https");
        }

        private static void AddUrl(QualityStream group, string url)
        {
            if (!IsHttpUrl(url)) return;
            if (!string.IsNullOrEmpty(group.RequestCodec) && !Regex.IsMatch(url, @"[?&]codec=", RegexOptions.IgnoreCase))
            {
                url += (url.Contains("?") ? "&" : "?") + "codec=" + Uri.EscapeDataString(group.RequestCodec);
            }
            if (!group.Urls.Contains(url)) group.Urls.Add(url);
        }

        private static string NormalizeCodec(string codec)
        {
            switch ((codec ?? "").Trim().ToLowerInvariant())
            {
                case "h264": case "avc": return "avc";
                case "h265": case "hevc": case "bytevc1": return "hevc";
                case "av1": return "av1";
                default: return "";
            }
        }

        private static string CanonicalKey(string key)
        {
            switch ((key ?? "").Trim().ToLowerInvariant())
            {
                case "od": case "origin": return "origin";
                case "full_hd1": case "uhd": return "uhd";
                case "hd1": case "hd": return "hd";
                case "md": return "md";
                case "sd1": case "ld": return "ld";
                case "sd2": case "sd": return "sd";
                default: return "";
            }
        }

        private static bool IsVideoKey(string key) => !string.IsNullOrEmpty(CanonicalKey(key));

        private static string KeyFromName(string name)
        {
            switch (name)
            {
                case "原画": return "origin";
                case "蓝光": return "uhd";
                case "超清": return "hd";
                case "高清": return "md";
                case "标清": return "ld";
                case "流畅": return "sd";
                default: return "";
            }
        }

        private static string DefaultName(string key)
        {
            switch (key)
            {
                case "origin": return "原画";
                case "uhd": return "蓝光";
                case "hd": return "超清";
                case "md": return "高清";
                case "ld": return "标清";
                default: return "流畅";
            }
        }

        private static int DefaultLevel(string key)
        {
            switch (key)
            {
                case "origin": return 50;
                case "uhd": return 40;
                case "hd": return 30;
                case "md": return 20;
                case "ld": return 10;
                default: return 5;
            }
        }

        internal static string DescribeUrl(string url)
        {
            Uri uri;
            return Uri.TryCreate(url, UriKind.Absolute, out uri) ? uri.Host + uri.AbsolutePath : "<invalid>";
        }
    }
}
