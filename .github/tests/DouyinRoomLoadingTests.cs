using AllLive.Core;
using AllLive.Core.Helper;
using AllLive.Core.Interface;
using AllLive.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace AllLive.Tests
{
    public static class DouyinRoomLoadingTests
    {
        private const string WebRid = "791671541118";
        private const string InternalId = "7713082776723442495";

        public static async Task<string> RunAsync()
        {
            CheckPageFormatsAndChallenges();
            await CheckCookieWarmupAsync();
            await CheckAnonymousCookieAdapterAsync();
            await CheckTransportPolicyAsync();
            await CheckApiToHtmlAsync();
            await CheckCachedReflowAsync();
            await CheckHtmlIdReflowAsync();
            await CheckInvalidPageDoesNotPauseAsync();
            await CheckExplicitBlockStopsAsync(); // Leaves the global gate paused; run last.
            return "PASS: Douyin adapter semantic compilation, Pace/Next/RENDER_DATA pages, captcha discrimination, cookie sharing, bounded retries and API/HTML/reflow fallback.";
        }

        private static void CheckPageFormatsAndChallenges()
        {
            var state = State();
            foreach (var kind in new[] { "pace", "next" })
            {
                var html = Flight(state, kind);
                Assert(DouyinRoomPageParser.ParseState(html)?["roomStore"]?["roomInfo"]?["room"]?["id_str"]?.ToString() == InternalId,
                    "Flight data must be decoded as JSON strings, including escaped titles.");
                Assert(!DouyinRoomPageParser.IsChallenge(html), "A normal captcha SDK reference is not a challenge.");
            }
            var render = "<script type='application/json' nonce='n' id='RENDER_DATA'>"
                + Uri.EscapeDataString(new JObject { ["state"] = state }.ToString(Formatting.None)) + "</script>";
            Assert(DouyinRoomPageParser.ParseState(render) != null, "Legacy data must accept varied attribute order and quotes.");
            Assert(DouyinRoomPageParser.IsChallenge("<title>验证码中间页</title>"), "Explicit challenge title must be blocked.");
            Assert(DouyinRoomPageParser.IsChallenge("<script>window.verify_data = {};</script>"), "Challenge data must be blocked.");
            Assert(!DouyinRoomPageParser.IsChallenge("<script src='captcha-sdk.js'></script>"), "A library filename must not pause every room.");
            Assert(DouyinRoomPageParser.ParseState("<script>self.__pace_f.push([1,\"broken\"])</script>") == null,
                "Malformed chunks must not invent room data.");
            Assert(DouyinRoomPageParser.ExtractRoomId(RoomIdAttribute()) == InternalId, "Decode HTML-escaped room IDs.");
            Assert(DouyinRoomPageParser.ExtractRoomId("<div data-room-info='{&quot;roomId&quot;:&quot;1234&quot;}'></div>") == null,
                "A web-rid must never be sent as an internal reflow room ID.");
        }

        private static async Task CheckCookieWarmupAsync()
        {
            var cache = new DouyinCookieCache();
            var calls = 0;
            var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<CancellationToken, Task<string>> fetch = token => { calls++; return release.Task; };
            var first = cache.ResolveAsync("", fetch, CancellationToken.None);
            var second = cache.ResolveAsync("", fetch, CancellationToken.None);
            using (var cancel = new CancellationTokenSource())
            {
                var waiting = cache.ResolveAsync("", fetch, cancel.Token);
                cancel.Cancel();
                await Cancelled(waiting);
            }
            release.SetResult("ttwid=anonymous-test");
            await Task.WhenAll(first, second);
            Assert(calls == 1, "Concurrent requests must share one cookie warmup.");
            Assert(await cache.ResolveAsync("manual=test", fetch, CancellationToken.None) == "manual=test", "Manual cookies must be used directly.");
            Assert(await cache.ResolveAsync("", fetch, CancellationToken.None) == "ttwid=anonymous-test", "Clearing a manual cookie must not reuse it as anonymous state.");
            Assert(calls == 1, "A fresh cookie must be reused without HEAD requests for missing optional fields.");
        }

        private static async Task CheckAnonymousCookieAdapterAsync()
        {
            var warmups = 0;
            CoreConfig.Cookie = "";
            try
            {
                HttpUtil.Respond = (url, headers, parameters, token) =>
                {
                    if (new Uri(url).AbsolutePath == "/")
                    {
                        warmups++;
                        Assert(!headers.ContainsKey("Cookie"), "Anonymous warmup must not carry a previous manual cookie.");
                        var response = Response("homepage");
                        response.Headers.TryAddWithoutValidation("Set-Cookie", "ttwid=anonymous; Path=/; HttpOnly");
                        return Task.FromResult(response);
                    }
                    Assert(headers["Cookie"] == "ttwid=anonymous", "The fetched anonymous cookie must reach the room API.");
                    return Task.FromResult(Response(ApiData()));
                };
                var site = new Douyin();
                await Task.WhenAll(site.GetLiveStatus(WebRid), site.GetLiveStatus(WebRid));
                Assert(warmups == 1, "The real adapter must reuse warmup cookies across room requests.");
            }
            finally { CoreConfig.Cookie = "ttwid=test"; }
        }

        private static async Task CheckTransportPolicyAsync()
        {
            var calls = 0;
            var value = await DouyinRoomRequestPolicy.LoadAsync(() =>
            {
                if (++calls == 1) throw new HttpRequestException("test-network", new Exception("https://example.test/?token=secret"));
                return Task.FromResult(42);
            }, CancellationToken.None);
            Assert(value == 42 && calls == 2, "Retry one transient transport failure.");
            calls = 0;
            try
            {
                await DouyinRoomRequestPolicy.LoadAsync<int>(() => { calls++; throw new HttpRequestException("persistent"); }, CancellationToken.None);
                throw new InvalidOperationException("Expected failure.");
            }
            catch (HttpRequestException) { Assert(calls == 2, "Persistent transport failures must have a fixed retry bound."); }
            using (var cancel = new CancellationTokenSource())
            {
                calls = 0;
                var operation = DouyinRoomRequestPolicy.LoadAsync<int>(() => { calls++; throw new HttpRequestException("cancel"); }, cancel.Token);
                cancel.Cancel();
                await Cancelled(operation);
                Assert(calls == 1, "Cancellation must stop the delayed retry.");
            }
            var detail = DouyinRoomRequestPolicy.DescribeError(new HttpRequestException("token=secret", new Exception("private")));
            Assert(detail.Contains("HttpRequestException(0x") && detail.Contains(" -> Exception(0x") && !detail.Contains("secret"),
                "Diagnostics must retain the inner error type/code without leaking exception URLs.");
        }

        private static async Task CheckApiToHtmlAsync()
        {
            var calls = 0;
            HttpUtil.Respond = (url, headers, parameters, token) =>
            {
                calls++;
                if (url.Contains("/web/enter/")) throw new HttpRequestException("API unavailable");
                return Task.FromResult(Response(Flight(State(), "pace")));
            };
            var room = await new Douyin().GetRoomDetail(WebRid);
            Assert(room.Status && room.Data != null && room.RoomID == WebRid && calls == 2, "A modern normal page must recover the API failure without a global pause.");
            Assert(!DouyinRequestGate.IsPaused, "Successful HTML with captcha SDKs must not pause requests.");
        }

        private static async Task CheckCachedReflowAsync()
        {
            var site = new Douyin();
            HttpUtil.Respond = (url, headers, parameters, token) => Task.FromResult(Response(ApiData()));
            Assert(await site.GetLiveStatus(WebRid), "Prime the internal-ID mapping from a status response.");
            var paths = new List<string>();
            HttpUtil.Respond = (url, headers, parameters, token) =>
            {
                paths.Add(new Uri(url).AbsolutePath);
                if (url.Contains("/web/enter/")) throw new HttpRequestException("API unavailable");
                if (url.Contains("/reflow/info/"))
                {
                    Assert(parameters["room_id"] == InternalId, "Reflow must use the cached internal room ID.");
                    return Task.FromResult(Response(ReflowData()));
                }
                throw new InvalidOperationException("Unexpected HTML request.");
            };
            var result = await site.GetRoomDetail(WebRid);
            Assert(result.Status && result.Data != null && paths.Count == 2, "Cached reflow must recover playback before querying HTML.");
            // A cached ended broadcast cannot declare the current channel offline.
            HttpUtil.Respond = (url, headers, parameters, token) =>
            {
                if (url.Contains("/web/enter/")) throw new HttpRequestException("API unavailable");
                return Task.FromResult(Response(url.Contains("/reflow/info/") ? ReflowData(4) : Flight(State(), "next")));
            };
            Assert((await site.GetRoomDetail(WebRid)).Status, "An ended cached ID must fall back to the current page.");
        }

        private static async Task CheckHtmlIdReflowAsync()
        {
            var calls = 0;
            HttpUtil.Respond = (url, headers, parameters, token) =>
            {
                calls++;
                if (url.Contains("/web/enter/")) return Task.FromResult(Response(""));
                return Task.FromResult(Response(url.Contains("/reflow/info/") ? ReflowData() : RoomIdAttribute()));
            };
            var result = await new Douyin().GetRoomDetail(WebRid);
            Assert(result.Status && result.Data != null && calls == 3, "A page exposing only the internal ID must recover full data via reflow.");
        }

        private static async Task CheckInvalidPageDoesNotPauseAsync()
        {
            HttpUtil.Respond = (url, headers, parameters, token) => Task.FromResult(Response(url.Contains("/web/enter/") ? "" : "<script src='captcha.js'></script>"));
            try { await new Douyin().GetRoomDetail(WebRid); throw new Exception("Expected a page error."); }
            catch (InvalidOperationException) { Assert(!DouyinRequestGate.IsPaused, "A missing parser result must not be classified as a challenge."); }
        }

        private static async Task CheckExplicitBlockStopsAsync()
        {
            var calls = 0;
            HttpUtil.Respond = (url, headers, parameters, token) => { calls++; return Task.FromResult(Response("", 444)); };
            try { await new Douyin().GetRoomDetail(WebRid); throw new Exception("Expected block."); }
            catch (DouyinRoomDataBlockedException) { Assert(calls == 1 && DouyinRequestGate.IsPaused, "A real 444 must pause and stop; no automatic four-attempt loop."); }
        }

        private static JObject Room(int status = 2) => new JObject
        {
            ["id_str"] = InternalId, ["status"] = status, ["title"] = "test \"title\" \\ path",
            ["cover"] = new JObject { ["url_list"] = new JArray("https://example.test/cover") },
            ["owner"] = new JObject { ["web_rid"] = WebRid, ["nickname"] = "test", ["avatar_thumb"] = new JObject { ["url_list"] = new JArray("https://example.test/avatar") } },
            ["stream_url"] = new JObject { ["flv_pull_url"] = new JObject { ["FULL_HD1"] = "https://example.test/live.flv" } }
        };
        private static JObject State() => new JObject { ["roomStore"] = new JObject { ["roomInfo"] = new JObject { ["room"] = Room() } } };
        private static string Flight(JObject state, string kind) => "<script src='captcha-sdk.js'></script><script nonce='test'>self.__" + kind + "_f.push("
            + new JArray(1, "d:" + new JArray("$", "$L12", null, new JObject { ["state"] = state }).ToString(Formatting.None) + "\n").ToString(Formatting.None) + ");</script>";
        private static string RoomIdAttribute() => "<div data-room-info='{&quot;roomId&quot;:&quot;" + InternalId + "&quot;}'></div>";
        private static string ApiData() => new JObject { ["data"] = new JObject { ["data"] = new JArray(Room()) } }.ToString(Formatting.None);
        private static string ReflowData(int status = 2) => new JObject { ["data"] = new JObject { ["room"] = Room(status) } }.ToString(Formatting.None);
        private static HttpResponseMessage Response(string body, int status = 200) => new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
        private static async Task Cancelled(Task task)
        {
            try { await task; throw new InvalidOperationException("Expected cancellation."); }
            catch (OperationCanceledException) { }
        }
        private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException("Assertion failed: " + message); }
    }
}

// Test I/O boundaries: the room adapter, parser, signer and selection logic above are production sources.
namespace AllLive.Core.Helper
{
    public static class CoreConfig { internal static string Cookie = "ttwid=test"; public static string GetDouyinCookie() => Cookie; }
    public static class HttpUtil
    {
        internal static Func<string, IDictionary<string, string>, IDictionary<string, string>, CancellationToken, Task<HttpResponseMessage>> Respond;
        public static async Task<HttpResponseMessage> Get(string url, IDictionary<string, string> headers = null,
            IDictionary<string, string> queryParameters = null, bool ensureSuccess = true, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await Respond(url, headers, queryParameters, cancellationToken);
            if (ensureSuccess) response.EnsureSuccessStatusCode();
            return response;
        }
        public static async Task<string> GetString(string url, IDictionary<string, string> headers = null,
            IDictionary<string, string> queryParameters = null, bool ensureSuccess = true, CancellationToken cancellationToken = default(CancellationToken))
        {
            using (var response = await Get(url, headers, queryParameters, ensureSuccess, cancellationToken))
                return await response.Content.ReadAsStringAsync();
        }
    }
}
namespace AllLive.Core.Danmaku
{
    public class DouyinDanmakuArgs { public string WebRid; public string RoomId; public string UserId; public string Cookie; }
    public class DouyinDanmaku : ILiveDanmaku
    {
        public event EventHandler<LiveMessage> NewMessage;
        public event EventHandler<string> OnClose;
        public int HeartbeatTime => 10000;
        public void Heartbeat() { }
        public Task Start(object args) => Task.CompletedTask;
        public Task Stop() => Task.CompletedTask;
    }
}
