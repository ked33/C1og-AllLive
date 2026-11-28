using AllLive.Core;
using AllLive.Core.Helper;
using AllLive.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AllLive.Tests
{
    public static class DouyinStreamSelectorTests
    {
        public static string Run()
        {
            CheckReportedRoomWithoutMetadata();
            CheckResolutionOutranksLabelAndBitrate();
            CheckRealOriginRemainsFirst();
            CheckBitrateAndCodecComparability();
            CheckMissingMetadataIsNotLowQuality();
            CheckExactLegacyQualityFallback();
            CheckHlsDoesNotFallBackToUnverifiedFlv();
            CheckAlternatePullDataAndOptions();
            CheckEmptyAndAudioOnlyResponses();
            CheckResolutionTextAndCodecQuery();
            CheckQualityQueryIsNotAnAlias();
            CheckInputAndLogs();
            return "PASS: 12 Douyin quality selection scenarios (720p origin alias, metadata, codec, exact-quality fallback, HLS, malformed data and log privacy).";
        }

        private static void CheckReportedRoomWithoutMetadata()
        {
            var room = Room(Stream("hd"), Stream("uhd"), Stream("ld"), Origin("hd"));
            Data(room)["ao"] = Stream("audio", 3840, 2160, 99999999);
            var qualities = Select(room);
            Assert(qualities[0].Id == "uhd", "The reported 720p origin/hd alias must not outrank UHD without metadata.");
            Assert(qualities.All(q => q.Id != "ao"), "Audio-only entries must not be offered as video qualities.");
            foreach (var quality in qualities)
            {
                var path = quality.Id == "origin" ? "hd" : quality.Id;
                var urls = Urls(quality);
                Assert(urls.Count == 2 && urls[0].Contains(path + ".flv") && urls[1].Contains(path + ".m3u8"),
                    "Each quality must contain only its own FLV and HLS, with FLV first.");
            }
        }

        private static void CheckResolutionOutranksLabelAndBitrate()
        {
            var room = Room(Stream("hd", 1280, 720, 6000000), Stream("uhd", 1920, 1080, 8000000),
                Stream("ld", 640, 360, 1000000), Origin("opaque-origin", 1280, 720, 12000000));
            var qualities = Select(room);
            Assert(qualities[0].Id == "uhd", "1080p must outrank a distinct 720p origin even with a higher advertised bitrate.");
            Assert(qualities[0].Quality.Contains("1920×1080"), "The displayed quality should include available dimensions.");
        }

        private static void CheckRealOriginRemainsFirst()
        {
            var room = Room(Stream("hd", 1280, 720, 6000000), Stream("uhd", 1920, 1080, 12000000),
                Stream("ld", 640, 360, 1000000), Origin("original-4k", 3840, 2160, 8000000));
            Assert(Select(room)[0].Id == "origin", "A real 4K origin must remain the default despite lower bitrate.");
        }

        private static void CheckBitrateAndCodecComparability()
        {
            var room = Room(Stream("hd", bitrate: 4000000), Stream("uhd", bitrate: 8000000),
                Stream("ld", bitrate: 1000000), Origin("original", bitrate: 6000000));
            Assert(Select(room)[0].Id == "uhd", "Comparable SDK bitrates must correct a misleading origin label.");
            Params(Data(room)["origin"])["VCodec"] = "bytevc1";
            Assert(Select(room)[0].Id == "origin", "HEVC must not be demoted solely for a lower bitrate than AVC.");
            Assert(Urls(Select(room)[0])[0].EndsWith("codec=bytevc1"), "Preserve the upstream codec value in the playback request.");
        }

        private static void CheckMissingMetadataIsNotLowQuality()
        {
            var room = Room(Stream("hd", 1280, 720, 4000000), Stream("uhd", 1920, 1080, 8000000),
                Stream("ld", 640, 360, 1000000), Origin("original-unknown"));
            Assert(Select(room)[0].Id == "origin", "Missing origin metadata alone must not force a lower quality.");
        }

        private static void CheckExactLegacyQualityFallback()
        {
            var room = Room(Stream("hd"), Stream("uhd"), Stream("ld"), Origin("original"));
            Pull(room)["stream_data"] = "{malformed";
            room["flv_pull_url"] = new JObject
            {
                ["SD1"] = Url("ld", "flv"), ["HD1"] = Url("hd", "flv"), ["FULL_HD1"] = Url("uhd", "flv")
            };
            room["hls_pull_url_map"] = new JObject { ["FULL_HD1"] = Url("uhd", "m3u8") };
            var qualities = Select(room);
            Assert(qualities[0].Id == "uhd" && qualities.Count == 3, "Legacy maps must work without SDK data and omit unavailable origin.");
            Assert(Urls(qualities.Single(q => q.Id == "ld")).Single().Contains("ld.flv"),
                "sdk_key=ld must select SD1, regardless of map insertion order or numeric level gaps.");
            Assert(Urls(qualities.Single(q => q.Id == "uhd")).All(u => u.Contains("uhd.")),
                "Legacy map fallbacks must never mix different quality keys.");
        }

        private static void CheckHlsDoesNotFallBackToUnverifiedFlv()
        {
            var room = Room(Stream("hd"), Stream("uhd"), Stream("ld"), Origin("original-4k", 3840, 2160));
            Data(room)["origin"]["main"]["flv"] = "";
            room["flv_pull_url"] = new JObject { ["ORIGIN"] = Url("unverified-720p", "flv") };
            var best = Select(room)[0];
            Assert(best.Id == "origin" && Urls(best).Count == 1 && Urls(best)[0].Contains("original-4k.m3u8"),
                "A valid SDK HLS quality must not be replaced by an unverified legacy FLV.");
        }

        private static void CheckAlternatePullDataAndOptions()
        {
            var room = Room(Stream("hd"), Stream("uhd"), Stream("ld"), Origin("hd"));
            var alternative = (JObject)Pull(room).DeepClone();
            alternative["stream_data"] = alternative["stream_data"].ToString(Formatting.None);
            alternative["options"]["qualities"][2]["name"] = "备用蓝光";
            Pull(room)["stream_data"] = "{broken";
            room["pull_datas"] = new JObject
            {
                ["broken"] = new JObject { ["stream_data"] = "[]" }, ["valid"] = alternative
            };
            var best = Select(room)[0];
            Assert(best.Id == "uhd" && best.Quality == "备用蓝光", "Use the valid pull branch and its own quality definitions.");
        }

        private static void CheckEmptyAndAudioOnlyResponses()
        {
            Assert(DouyinStreamSelector.GetQualities(null, "test").Count == 0, "Null data must produce no qualities.");
            Assert(Select(new JObject()).Count == 0, "Empty data must produce no qualities.");
            var room = Room(Stream("hd"), Stream("uhd"), Stream("ld"), Origin("original"));
            Pull(room)["stream_data"] = new JObject { ["data"] = new JObject { ["ao"] = Stream("audio"), ["hd"] = false } };
            Assert(Select(room).Count == 0, "Audio-only or malformed entries must not become video lines.");
        }

        private static void CheckResolutionTextAndCodecQuery()
        {
            var room = Room(Stream("hd"), Stream("uhd"), Stream("ld"), Origin("original"));
            var high = Params(Data(room)["uhd"]);
            high["resolution"] = "1920x1080";
            high["vbitrate"] = "8000000";
            Params(Data(room)["origin"])["resolution"] = "1280x720";
            Params(Data(room)["origin"])["vbitrate"] = "6000000";
            Data(room)["uhd"]["main"]["sdk_params"] = high.ToString(Formatting.None);
            Data(room)["uhd"]["main"]["flv"] = Url("uhd", "flv") + "&codec=h264";
            var best = Select(room)[0];
            Assert(best.Id == "uhd" && best.Quality.Contains("1920×1080"), "Parse JSON-string SDK parameters and resolution text.");
            Assert(Urls(best)[0].Split(new[] { "codec=" }, StringSplitOptions.None).Length == 2, "Do not append duplicate codec parameters.");
        }

        private static void CheckQualityQueryIsNotAnAlias()
        {
            var room = Room(Stream("hd"), Stream("uhd"), Stream("ld"), Origin("original"));
            Data(room)["origin"]["main"]["flv"] = "https://cdn.example/live.flv?ratio=0";
            Data(room)["hd"]["main"]["flv"] = "https://cdn.example/live.flv?ratio=720";
            Assert(Select(room)[0].Id == "origin", "Different quality query parameters must not be collapsed into an origin alias.");
        }

        private static void CheckInputAndLogs()
        {
            var room = Room(Stream("hd"), Stream("uhd"), Stream("ld"), Origin("hd"));
            var original = room.DeepClone();
            var logs = new List<string>();
            var previousLogger = CoreDebug.Logger;
            var previousEnabled = CoreDebug.IsEnabled;
            try
            {
                CoreDebug.Logger = logs.Add;
                CoreDebug.IsEnabled = () => true;
                Select(room);
                Select(room);
                Assert(JToken.DeepEquals(room, original), "Quality selection must not mutate the cached API response.");
                Assert(logs.Any(l => l.Contains("aliasOf=hd")), "Logs must explain an origin alias.");
                Assert(logs.Any(l => l.Contains("default=蓝光")), "Logs must show the final selected quality.");
                Assert(logs.All(l => !l.Contains("test-secret") && !l.Contains("token=")), "Diagnostic URLs must not expose query credentials.");
            }
            finally { CoreDebug.Logger = previousLogger; CoreDebug.IsEnabled = previousEnabled; }
        }

        private static JObject Room(JObject hd, JObject uhd, JObject ld, JObject origin)
        {
            return new JObject
            {
                ["live_core_sdk_data"] = new JObject
                {
                    ["pull_data"] = new JObject
                    {
                        ["options"] = new JObject
                        {
                            ["qualities"] = new JArray(Definition("ld", "标清", 1), Definition("hd", "超清", 3),
                                Definition("uhd", "蓝光", 4), Definition("origin", "原画", 5))
                        },
                        ["stream_data"] = new JObject { ["data"] = new JObject { ["hd"] = hd, ["uhd"] = uhd, ["ld"] = ld, ["origin"] = origin } }
                    }
                }
            };
        }

        private static JObject Definition(string key, string name, int level) => new JObject { ["sdk_key"] = key, ["name"] = name, ["level"] = level };
        private static JObject Origin(string path, int width = 0, int height = 0, int bitrate = 0) => Stream(path, width, height, bitrate);
        private static JObject Stream(string path, int width = 0, int height = 0, int bitrate = 0)
        {
            return new JObject
            {
                ["main"] = new JObject
                {
                    ["flv"] = Url(path, "flv"), ["hls"] = Url(path, "m3u8"),
                    ["sdk_params"] = new JObject { ["VCodec"] = "h264", ["vwidth"] = width, ["vheight"] = height, ["vbitrate"] = bitrate, ["fps"] = 60 }
                }
            };
        }

        private static string Url(string path, string extension) => "https://cdn.example/" + path + "." + extension + "?token=test-secret";
        private static JObject Pull(JObject room) => (JObject)room["live_core_sdk_data"]["pull_data"];
        private static JObject Data(JObject room) => (JObject)Pull(room)["stream_data"]["data"];
        private static JObject Params(JToken stream) => (JObject)stream["main"]["sdk_params"];
        private static List<LivePlayQuality> Select(JObject room) => DouyinStreamSelector.GetQualities(room, "test");
        private static List<string> Urls(LivePlayQuality quality) => (List<string>)quality.Data;
        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Assertion failed: " + message);
        }
    }
}
