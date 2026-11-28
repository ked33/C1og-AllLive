using AllLive.Core.Danmaku;
using AllLive.Core.Helper;
using AllLive.Core.Interface;
using AllLive.Core.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Xml.Linq;

namespace AllLive.Core
{
    public class DouyinRoomDataBlockedException : Exception
    {
        public const string UserMessage = "抖音验证码/风控拦截，请稍后重试或在设置中填写抖音Cookie";

        public DouyinRoomDataBlockedException(string detail)
            : base($"{UserMessage}。{detail}")
        {
        }

        public DouyinRoomDataBlockedException(string detail, Exception innerException)
            : base($"{UserMessage}。{detail}", innerException)
        {
        }
    }

    public class Douyin : ILiveSite
    {
        public string Name => "抖音直播";
        public ILiveDanmaku GetDanmaku() => new DouyinDanmaku();

        private const string USER_AGENT = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.0.0 Safari/537.36 Edg/125.0.0.0";
        private const string ACCEPT = "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,image/apng,*/*;q=0.8,application/signed-exchange;v=b3;q=0.7";
        private const string ACCEPT_LANGUAGE = "zh-CN,zh;q=0.9,en;q=0.8";
        private const string REFERER = "https://live.douyin.com";
        private const string AUTHORITY = "live.douyin.com";
        private readonly DouyinCookieCache cookieCache = new DouyinCookieCache();

        private readonly object headersSync = new object();
        private readonly Dictionary<string, string> headers = new Dictionary<string, string>
        {
            { "User-Agent", USER_AGENT },
            { "Referer", REFERER },
            { "Authority", AUTHORITY },
            { "Accept", ACCEPT },
            { "Accept-Language", ACCEPT_LANGUAGE }
        };

        // web_rid ↔ 19 位 room_id 的会话内映射：reflow/info（免签名）第二通道需要 19 位 room_id。
        private readonly ConcurrentDictionary<string, string> _webRidRoomIds = new ConcurrentDictionary<string, string>();

        private async Task<Dictionary<string, string>> GetRequestHeaders(CancellationToken cancellationToken = default(CancellationToken))
        {
            var requestHeaders = SnapshotRequestHeaders();
            var cookie = await ResolveCookieAsync(cancellationToken: cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            requestHeaders["Cookie"] = cookie;
            lock (headersSync)
            {
                headers["Cookie"] = cookie;
            }
            return requestHeaders;
        }

        private Dictionary<string, string> SnapshotRequestHeaders()
        {
            lock (headersSync)
            {
                return new Dictionary<string, string>(headers);
            }
        }

        public async Task<List<LiveCategory>> GetCategores(CancellationToken cancellationToken = default(CancellationToken))
        {
            List<LiveCategory> categories = new List<LiveCategory>();
            var resp = await HttpUtil.GetString("https://live.douyin.com/", await GetRequestHeaders(cancellationToken: cancellationToken), cancellationToken: cancellationToken);

            var renderData = ExtractCategoryRenderData(resp);
            if (string.IsNullOrEmpty(renderData))
            {
                throw new Exception("无法读取分类数据");
            }
            JObject renderDataJson;
            try
            {
                renderDataJson = JObject.Parse(renderData);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                CoreDebug.Log(() => $"[Douyin] 分类数据解析失败: {ex.GetType().FullName}: {ex.Message}");
                throw;
            }
            var categoryData = renderDataJson["categoryData"] as JArray;
            if (categoryData == null)
            {
                throw new Exception("无法读取分类数据");
            }
            foreach (var item in categoryData)
            {
                List<LiveSubCategory> subs = new List<LiveSubCategory>();
                var id = $"{item["partition"]["id_str"]},{item["partition"]["type"]}";
                var subPartitions = item["sub_partition"] as JArray ?? new JArray();
                foreach (var subItem in subPartitions)
                {
                    var subCategory = new LiveSubCategory()
                    {
                        ID = $"{subItem["partition"]["id_str"]},{subItem["partition"]["type"]}",
                        Name = subItem["partition"]["title"].ToString(),
                        ParentID = id,
                        Pic = "",
                    };
                    subs.Add(subCategory);
                }
                var category = new LiveCategory()
                {
                    Children = subs,
                    ID = id,
                    Name = item["partition"]["title"].ToString(),
                };
                subs.Insert(0, new LiveSubCategory() { ID = category.ID, Name = category.Name, ParentID = category.ID, Pic = "" });
                categories.Add(category);
            }
            return categories;
        }

        private static string ExtractCategoryRenderData(string html)
        {
            if (string.IsNullOrEmpty(html))
            {
                return null;
            }
            const string token = "{\\\"pathname\\\":\\\"/\\\",\\\"categoryData\\\"";
            var start = html.IndexOf(token, StringComparison.Ordinal);
            if (start < 0)
            {
                return null;
            }
            int depth = 0;
            int end = -1;
            for (int i = start; i < html.Length; i++)
            {
                var c = html[i];
                if (c == '{')
                {
                    depth++;
                }
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        end = i;
                        break;
                    }
                }
            }
            if (end < 0)
            {
                return null;
            }
            var raw = html.Substring(start, end - start + 1);
            try
            {
                return Regex.Unescape(raw);
            }
            catch
            {
                return raw.Replace("\\\"", "\"").Replace("\\\\", "\\");
            }
        }

        public async Task<LiveCategoryResult> GetCategoryRooms(LiveSubCategory category, int page = 1, CancellationToken cancellationToken = default(CancellationToken))
        {
            var ids = category.ID.Split(',');
            var partitionId = ids[0];
            var partitionType = ids[1];
            var reqParams = new Dictionary<string, string> {
                    {"aid","6383"},
                    {"app_name","douyin_web" },
                    {"live_id", "1"},
                    {"device_platform","web" },
                    { "language", "zh-CN"},
                    { "enter_from", "link_share"},
                    { "cookie_enabled", "true"},
                    { "screen_width", "1980"},
                    { "screen_height", "1080"},
                    { "browser_language", "zh-CN"},
                    { "browser_platform", "Win32"},
                    { "browser_name", "Edge"},
                    { "browser_version", "125.0.0.0"},
                    {"browser_online", "true"},
                    { "count","15" },
                    { "offset", ((page - 1) * 15).ToString()},
                    {"partition",partitionId},
                    {"partition_type",partitionType},
                    {"req_from","2" }
                };
            var url = $"https://live.douyin.com/webcast/web/partition/detail/room/v2/?{Utils.BuildQueryString(reqParams)}";

            var requestUrl = await GetABougs(url, cancellationToken: cancellationToken);
            var resp = await HttpUtil.GetString(requestUrl,
                headers: await GetRequestHeaders(cancellationToken: cancellationToken),
                cancellationToken: cancellationToken);
            var json = JObject.Parse(resp);
            var hasMore = (json["data"]["data"] as JArray).Count >= 15;
            var items = new List<LiveRoomItem>();
            foreach (var item in json["data"]["data"])
            {
                var roomItem = new LiveRoomItem()
                {
                    RoomID = item["web_rid"].ToString(),
                    Title = item["room"]["title"].ToString(),
                    Cover = item["room"]["cover"]["url_list"][0].ToString(),
                    UserName = item["room"]["owner"]["nickname"].ToString(),
                    Online = item["room"]["room_view_stats"]?["display_value"]?.ToObject<int>() ?? 0,
                };
                items.Add(roomItem);
            }
            return new LiveCategoryResult()
            {
                HasMore = hasMore,
                Rooms = items
            };
        }
        public async Task<LiveCategoryResult> GetRecommendRooms(int page = 1, CancellationToken cancellationToken = default(CancellationToken))
        {
            var reqParams = new Dictionary<string, string> {
                    {"aid","6383"},
                    {"app_name","douyin_web" },
                    {"live_id", "1"},
                    {"device_platform","web" },
                    { "language", "zh-CN"},
                    { "enter_from", "link_share"},
                    { "cookie_enabled", "true"},
                    { "screen_width", "1980"},
                    { "screen_height", "1080"},
                    { "browser_language", "zh-CN"},
                    { "browser_platform", "Win32"},
                    { "browser_name", "Edge"},
                    { "browser_version", "125.0.0.0"},
                    {"browser_online", "true"},
                    { "count","15" },
                    { "offset", ((page - 1) * 15).ToString()},
                    {"partition","720" },
                    {"partition_type","1"},
                    {"req_from","2" }
                };
            var url = $"https://live.douyin.com/webcast/web/partition/detail/room/v2/?{Utils.BuildQueryString(reqParams)}";

            var requestUrl = await GetABougs(url, cancellationToken: cancellationToken);
            var resp = await HttpUtil.GetString(requestUrl,
                headers: await GetRequestHeaders(cancellationToken: cancellationToken),
                cancellationToken: cancellationToken);

            var json = JObject.Parse(resp);
            var hasMore = (json["data"]["data"] as JArray).Count >= 15;
            var items = new List<LiveRoomItem>();
            foreach (var item in json["data"]["data"])
            {
                var roomItem = new LiveRoomItem()
                {
                    RoomID = item["web_rid"].ToString(),
                    Title = item["room"]["title"].ToString(),
                    Cover = item["room"]["cover"]["url_list"][0].ToString(),
                    UserName = item["room"]["owner"]["nickname"].ToString(),
                    Online = item["room"]["room_view_stats"]?["display_value"]?.ToObject<int>() ?? 0,
                };
                items.Add(roomItem);
            }
            return new LiveCategoryResult()
            {
                HasMore = hasMore,
                Rooms = items
            };
        }
        public async Task<LiveRoomDetail> GetRoomDetail(object roomId, CancellationToken cancellationToken = default(CancellationToken))
        {
            // 有两种roomId，一种是webRid，一种是roomId
            // roomId是一次性的，用户每次重新开播都会生成一个新的roomId
            // roomId一般长度为19位，例如：7376429659866598196
            // webRid是固定的，用户每次开播都是同一个webRid
            // webRid一般长度为11-12位，例如：416144012050
            // 这里简单进行判断，如果roomId长度小于15，则认为是webRid
            if (roomId.ToString().Length <= 16)
            {
                var webRid = roomId as string;
                return await GetRoomDetailByWebRid(webRid, cancellationToken: cancellationToken);
            }

            return await GetRoomDetailByRoomID(roomId as string, cancellationToken: cancellationToken);
        }
        /// <summary>
        /// 通过RoomId获取直播间详情
        /// </summary>
        /// <param name="roomId">
        /// roomId是一次性的，用户每次重新开播都会生成一个新的roomId。
        /// roomId一般长度为19位，例如：7376429659866598196
        /// </param>
        /// <returns></returns>
        private async Task<LiveRoomDetail> GetRoomDetailByRoomID(string roomId, CancellationToken cancellationToken = default(CancellationToken))
        {
            var data = await GetRoomDataByRoomID(roomId, cancellationToken);
            var room = data?["data"]?["room"];
            var webRid = TryGetRoomWebRid(room);
            var status = LiveStatusParser.ReadRequiredNumber(room?["status"]);
            RememberWebRidRoomId(webRid, roomId);
            if (status == 4 && !string.IsNullOrEmpty(webRid))
                return await GetRoomDetailByWebRid(webRid, cancellationToken);
            return await BuildRoomDetailFromReflow(room, webRid ?? roomId, roomId, cancellationToken);
        }

        private async Task<LiveRoomDetail> BuildRoomDetailFromReflow(JToken room, string webRid, string roomId, CancellationToken token)
        {
            var live = LiveStatusParser.IsLive(room?["status"], 2, 4);
            var owner = room?["owner"];
            var requestHeaders = await GetRequestHeaders(token);
            return new LiveRoomDetail
            {
                RoomID = webRid,
                Title = room?["title"]?.ToString() ?? "",
                Cover = live ? room?["cover"]?["url_list"]?.FirstOrDefault()?.ToString() ?? "" : "",
                UserName = owner?["nickname"]?.ToString() ?? "",
                UserAvatar = owner?["avatar_thumb"]?["url_list"]?.FirstOrDefault()?.ToString() ?? "",
                Online = live ? (int)(TryGetDouyinPopularity(room) ?? 0) : 0,
                Popularity = live ? TryGetDouyinPopularity(room) : null,
                ViewerCount = live ? TryGetDouyinViewerCount(room) : null,
                Status = live,
                Url = $"https://live.douyin.com/{webRid}",
                Introduction = owner?["signature"]?.ToString() ?? "",
                Notice = "",
                DanmakuData = new DouyinDanmakuArgs
                {
                    WebRid = webRid, RoomId = roomId, UserId = GenerateRandomNumber(19), Cookie = requestHeaders["Cookie"]
                },
                Data = live ? room["stream_url"] : null
            };
        }

        /// <summary>
        /// 通过webRid获取直播间详情
        /// </summary>
        /// <param name="webRid">
        /// webRid是固定的，用户每次开播都是同一个webRid
        /// webRid一般长度为11-12位，例如：416144012050
        /// </param>
        /// <returns></returns>
        private Task<LiveRoomDetail> GetRoomDetailByWebRid(string webRid, CancellationToken cancellationToken = default(CancellationToken))
        {
            return DouyinRoomRequestPolicy.LoadAsync(
                () => GetRoomDetailByWebRidOnce(webRid, cancellationToken), cancellationToken);
        }

        private async Task<LiveRoomDetail> GetRoomDetailByWebRidOnce(string webRid, CancellationToken cancellationToken = default(CancellationToken))
        {
            try
            {
                var result = await GetRoomDetailByWebRidApi(webRid, cancellationToken: cancellationToken);
                return result;
            }
            catch (DouyinRoomDataBlockedException)
            {
                // 命中明确风控时停止本轮，不自动重复请求延长全局暂停。
                throw;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                CoreDebug.Log(() => $"[Douyin] GetRoomDetailByWebRidApi失败 webRid={webRid} error={DouyinRoomRequestPolicy.DescribeError(ex)}");
            }
            // Reuse internal IDs resolved by status refreshes before trying the same web host again.
            var roomId = GetRememberedRoomId(webRid);
            if (DouyinRoomPageParser.IsInternalRoomId(roomId))
            {
                try
                {
                    var data = await GetRoomDataByRoomID(roomId, cancellationToken);
                    var room = data?["data"]?["room"];
                    var ownerWebRid = TryGetRoomWebRid(room);
                    if (LiveStatusParser.ReadRequiredNumber(room?["status"]) == 2
                        && (string.IsNullOrEmpty(ownerWebRid) || ownerWebRid == webRid))
                    {
                        CoreDebug.Log(() => $"[Douyin] 房间详情使用reflow备用接口 webRid={webRid} roomId={roomId}");
                        return await BuildRoomDetailFromReflow(room, webRid, roomId, cancellationToken);
                    }
                    // An ended cached ID can belong to an earlier broadcast; resolve the current page.
                }
                catch (DouyinRoomDataBlockedException) { throw; }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    CoreDebug.Log(() => $"[Douyin] 房间详情reflow失败 webRid={webRid} error={DouyinRoomRequestPolicy.DescribeError(ex)}");
                }
            }
            return await GetRoomDetailByWebRidHtml(webRid, cancellationToken: cancellationToken);
        }

        private async Task<LiveRoomDetail> GetRoomDetailByWebRidApi(string webRid, CancellationToken cancellationToken = default(CancellationToken))
        {
            // 读取房间信息
            //var data = await _getRoomDataByApi(webRid);
            var data = await GetRoomDataApi(webRid, cancellationToken: cancellationToken);
            var roomData = data["data"][0];

            var userData = data["user"];
            var roomId = roomData["id_str"].ToString();
            RememberWebRidRoomId(webRid, roomId);

            // 读取用户唯一ID，用于弹幕连接
            // 似乎这个参数不是必须的，先随机生成一个
            //var userUniqueId = await GetUserUniqueId(webRid);
            var userUniqueId = GenerateRandomNumber(12).ToString();

            var owner = roomData["owner"];

            var roomStatus = roomData["status"].ToObject<int>() == 2;

            // 主要是为了获取cookie,用于弹幕websocket连接
            var headers = await GetRequestHeaders(cancellationToken: cancellationToken);
            return new LiveRoomDetail()
            {
                RoomID = webRid,
                Title = roomData["title"].ToString(),
                Cover = roomStatus ? roomData["cover"]["url_list"][0].ToString() : "",
                UserName = roomStatus
                    ? owner["nickname"].ToString()
                    : userData["nickname"].ToString(),
                UserAvatar = roomStatus
                    ? owner["avatar_thumb"]["url_list"][0].ToString()
                    : userData["avatar_thumb"]["url_list"][0].ToString(),
                Online = roomStatus
                    ? (int)(TryGetDouyinPopularity(roomData) ?? 0)
                    : 0,
                Popularity = roomStatus ? TryGetDouyinPopularity(roomData) : null,
                ViewerCount = roomStatus ? TryGetDouyinViewerCount(roomData) : null,
                Status = roomStatus,
                Url = $"https://live.douyin.com/{webRid}",
                Introduction = owner?["signature"]?.ToString() ?? "",
                Notice = "",
                DanmakuData = new DouyinDanmakuArgs()
                {
                    WebRid = webRid,
                    RoomId = roomId,
                    UserId = userUniqueId,
                    Cookie = headers["Cookie"],
                },
                Data = roomStatus ? roomData["stream_url"] : null,
            };

        }

        private async Task<LiveRoomDetail> GetRoomDetailByWebRidHtml(string webRid, CancellationToken cancellationToken = default(CancellationToken))
        {
            var roomData = await GetRoomDataHtml(webRid, cancellationToken: cancellationToken);
            var roomId = GetRoomIdFromRoomToken(roomData["roomStore"]["roomInfo"]["room"]);
            RememberWebRidRoomId(webRid, roomId);
            var userUniqueId = roomData["userStore"]?["odin"]?["user_unique_id"]?.ToString() ?? GenerateRandomNumber(19);

            var room = roomData["roomStore"]["roomInfo"]["room"];
            var owner = room["owner"];
            var anchor = roomData["roomStore"]["roomInfo"]["anchor"] ?? owner;
            var roomStatus = room["status"].ToObject<int>() == 2;

            // 主要是为了获取cookie,用于弹幕websocket连接
            var headers = await GetRequestHeaders(cancellationToken: cancellationToken);
            return new LiveRoomDetail()
            {
                RoomID = webRid,
                Title = room["title"].ToString(),
                Cover = roomStatus ? room["cover"]["url_list"][0].ToString() : "",
                UserName = roomStatus
                    ? owner["nickname"].ToString()
                    : anchor["nickname"].ToString(),
                UserAvatar = roomStatus
                    ? owner["avatar_thumb"]["url_list"][0].ToString()
                    : anchor["avatar_thumb"]["url_list"][0].ToString(),
                Online = roomStatus
                    ? (int)(TryGetDouyinPopularity(room) ?? 0)
                    : 0,
                Popularity = roomStatus ? TryGetDouyinPopularity(room) : null,
                ViewerCount = roomStatus ? TryGetDouyinViewerCount(room) : null,
                Status = roomStatus,
                Url = $"https://live.douyin.com/{webRid}",
                Introduction = owner?["signature"]?.ToString() ?? "",
                Notice = "",
                DanmakuData = new DouyinDanmakuArgs()
                {
                    WebRid = webRid,
                    RoomId = roomId,
                    UserId = userUniqueId,
                    Cookie = headers["Cookie"],
                },
                Data = roomStatus ? room["stream_url"] : null,
            };
        }

        private static long? TryGetDouyinPopularity(JToken room)
        {
            if (room == null)
            {
                return null;
            }

            return room["room_view_stats"]?["display_value"].ParseCountTextToLong()
                ?? room["popularity"].ParseCountTextToLong();
        }

        private static long? TryGetDouyinViewerCount(JToken room)
        {
            if (room == null)
            {
                return null;
            }

            return room["stats"]?["total_user"].ParseCountTextToLong()
                ?? room["room_view_stats"]?["total_user"].ParseCountTextToLong()
                ?? room["room_view_stats"]?["user_count"].ParseCountTextToLong()
                ?? room["total_user"].ParseCountTextToLong();
        }
        /// <summary>
        ///  进入直播间前需要先获取cookie
        /// </summary>
        /// <param name="webRid">直播间RID</param>
        /// <returns></returns>
        private async Task<string> GetWebCookie(string webRid, CancellationToken cancellationToken = default(CancellationToken))
        {
            return (await GetRequestHeaders(cancellationToken))["Cookie"];
        }

        /// <summary>
        /// 读取用户的唯一ID
        /// 暂时无用
        /// </summary>
        /// <param name="webRid"></param>
        /// <returns></returns>
        private async Task<string> GetUserUniqueId(string webRid, CancellationToken cancellationToken = default(CancellationToken))
        {
            var webInfo = await GetRoomDataHtml(webRid, cancellationToken: cancellationToken);
            return webInfo["userStore"]["odin"]["user_unique_id"].ToString();
        }

        private async Task<JToken> GetRoomDataHtml(string webRid, CancellationToken cancellationToken = default(CancellationToken))
        {
            await DouyinRequestGate.WaitAsync(cancellationToken: cancellationToken);
            var dyCookie = await GetWebCookie(webRid, cancellationToken: cancellationToken);
            CoreDebug.Log(() => $"[Douyin] GetRoomDataHtml webRid={webRid} cookieLen={dyCookie?.Length ?? 0}");
            using (var response = await HttpUtil.Get($"https://live.douyin.com/{webRid}",
                headers: new Dictionary<string, string>
                {
                    { "User-Agent", USER_AGENT },
                    { "Referer", REFERER },
                    { "Authority", AUTHORITY },
                    { "Accept", ACCEPT },
                    { "Accept-Language", ACCEPT_LANGUAGE },
                    { "Cookie", dyCookie }
                },
                ensureSuccess: false,
                cancellationToken: cancellationToken))
            {
                var resp = await response.Content.ReadAsStringAsync();
                var statusCode = (int)response.StatusCode;
                CoreDebug.Log(() => $"[Douyin] GetRoomDataHtml status={statusCode} respLen={resp?.Length ?? 0}");
                if (!response.IsSuccessStatusCode && statusCode == 444)
                {
                    CoreDebug.Log(() => "[Douyin] GetRoomDataHtml触发风控(444)");
                    DouyinRequestGate.ReportBlocked(DouyinBlockKind.Http444, "GetRoomDataHtml");
                    throw new DouyinRoomDataBlockedException("直播间HTML请求返回444");
                }
                response.EnsureSuccessStatusCode();
                var state = DouyinRoomPageParser.ParseState(resp);
                if (state != null) return state;
                if (DouyinRoomPageParser.IsChallenge(resp))
                {
                    DouyinRequestGate.ReportBlocked(DouyinBlockKind.Captcha, "GetRoomDataHtml");
                    throw new DouyinRoomDataBlockedException("直播间HTML返回验证码中间页");
                }
                var internalId = DouyinRoomPageParser.ExtractRoomId(resp);
                if (internalId != null)
                {
                    RememberWebRidRoomId(webRid, internalId);
                    var reflow = await GetRoomDataByRoomID(internalId, cancellationToken);
                    var room = reflow?["data"]?["room"];
                    LiveStatusParser.IsLive(room?["status"], 2, 4);
                    // Normalize the fallback to the state consumed by both status and details.
                    return new JObject
                    {
                        ["roomStore"] = new JObject { ["roomInfo"] = new JObject { ["room"] = room.DeepClone(), ["anchor"] = room["owner"]?.DeepClone() } },
                        ["userStore"] = new JObject { ["odin"] = new JObject { ["user_unique_id"] = GenerateRandomNumber(19) } }
                    };
                }
                // A changed page format must not pause all rooms as if it were a captcha.
                throw new InvalidOperationException("抖音直播间页面缺少有效房间数据，请检查房间号或更新客户端");
            }
        }

        private async Task<JToken> GetRoomDataApi(string webRid, CancellationToken cancellationToken = default(CancellationToken))
        {
            await DouyinRequestGate.WaitAsync(cancellationToken: cancellationToken);
            var reqParams = new Dictionary<string, string> {
                    {"aid","6383" },
                    {"app_name","douyin_web" },
                    {"live_id","1" },
                    {"device_platform","web" },
                    {"enter_from","web_live" },
                    {"web_rid",webRid },
                    {"room_id_str","" },
                    {"enter_source","" },
                    {"Room-Enter-User-Login-Ab","0" },
                    {"is_need_double_stream","false" },
                    {"cookie_enabled","true" },
                    {"screen_width","1980" },
                    {"screen_height","1080" },
                    {"browser_language","zh-CN" },
                    {"browser_platform","Win32" },
                    {"browser_name","Edge" },
                    {"browser_version","125.0.0.0" },
                    {"a_bogus","0" }
                };
            var url = $"https://live.douyin.com/webcast/room/web/enter/?{Utils.BuildQueryString(reqParams)}";

            var requestUrl = await GetABougs(url, cancellationToken: cancellationToken);
            string resp;
            using (var response = await HttpUtil.Get(requestUrl,
                headers: await GetRequestHeaders(cancellationToken: cancellationToken),
                ensureSuccess: false,
                cancellationToken: cancellationToken))
            {
                resp = await response.Content.ReadAsStringAsync();
                var statusCode = (int)response.StatusCode;
                if (!response.IsSuccessStatusCode)
                {
                    CoreDebug.Log(() => $"[Douyin] GetRoomDataApi status={statusCode} respLen={resp?.Length ?? 0}");
                    if (statusCode == 444)
                    {
                        DouyinRequestGate.ReportBlocked(DouyinBlockKind.Http444, "GetRoomDataApi");
                        throw new DouyinRoomDataBlockedException("直播间详情API返回444");
                    }
                    response.EnsureSuccessStatusCode();
                }
            }

            try
            {
                var data = JObject.Parse(resp)["data"];
                if (data != null && data.Type != JTokenType.Null) return data;
            }
            catch (JsonException) when (DouyinRoomPageParser.IsChallenge(resp))
            {
                DouyinRequestGate.ReportBlocked(DouyinBlockKind.Captcha, "GetRoomDataApi");
                throw new DouyinRoomDataBlockedException("直播间详情API返回验证码中间页");
            }
            if (DouyinRoomPageParser.IsChallenge(resp))
            {
                DouyinRequestGate.ReportBlocked(DouyinBlockKind.Captcha, "GetRoomDataApi");
                throw new DouyinRoomDataBlockedException("直播间详情API返回验证码中间页");
            }
            throw new InvalidOperationException("抖音直播间详情API返回空数据");
        }

        private async Task<JToken> GetRoomDataByRoomID(string roomId, CancellationToken cancellationToken = default(CancellationToken))
        {
            // reflow/info 属于抖音直播间数据请求，同样服从风控暂停闸门。
            await DouyinRequestGate.WaitAsync(cancellationToken: cancellationToken);
            using (var response = await HttpUtil.Get("https://webcast.amemv.com/webcast/room/reflow/info/",
                headers: await GetRequestHeaders(cancellationToken: cancellationToken),
                queryParameters: new Dictionary<string, string>
                {
                    {"type_id","0" },
                    {"live_id","1" },
                    {"room_id",roomId },
                    {"sec_user_id","" },
                    {"version_code","99.99.99" },
                    {"app_id","6383" },
                },
                ensureSuccess: false,
                cancellationToken: cancellationToken))
            {
                if ((int)response.StatusCode == 444)
                {
                    DouyinRequestGate.ReportBlocked(DouyinBlockKind.Http444, "GetRoomDataByRoomID");
                    throw new DouyinRoomDataBlockedException("直播间reflow接口返回444");
                }
                response.EnsureSuccessStatusCode();
                return JObject.Parse(await response.Content.ReadAsStringAsync());
            }
        }

        public Task<List<LivePlayQuality>> GetPlayQuality(LiveRoomDetail roomDetail, CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(DouyinStreamSelector.GetQualities(roomDetail?.Data as JObject, roomDetail?.RoomID));
        }

        public Task<List<string>> GetPlayUrls(LiveRoomDetail roomDetail, LivePlayQuality qn, CancellationToken cancellationToken = default(CancellationToken))
        {
            var urls = qn?.Data as List<string> ?? new List<string>();
            CoreDebug.Log(() => $"[Douyin] 播放URL选择 roomId={roomDetail?.RoomID} quality={qn?.Quality} total={urls.Count} flv={urls.Count(IsFlvUrl)} hls={urls.Count(IsHlsUrl)} first={DouyinStreamSelector.DescribeUrl(urls.FirstOrDefault())}");
            return Task.FromResult(urls);
        }

        private static bool IsFlvUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return false;
            }
            return url.IndexOf(".flv", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsHlsUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return false;
            }
            return url.IndexOf(".m3u8", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public async Task<LiveSearchResult> Search(string keyword, int page = 1, CancellationToken cancellationToken = default(CancellationToken))
        {
            var query = new Dictionary<string, string>
            {
                { "device_platform", "webapp" },
                { "aid", "6383" },
                { "channel", "channel_pc_web" },
                { "search_channel", "aweme_live" },
                { "keyword", keyword },  // 动态值
                { "search_source", "switch_tab" },
                { "query_correct_type", "1" },
                { "is_filter_search", "0" },
                { "from_group_id", "" },
                { "offset", ((page - 1) * 10).ToString() },  // 动态计算值
                { "count", "10" },
                { "pc_client_type", "1" },
                { "version_code", "170400" },
                { "version_name", "17.4.0" },
                { "cookie_enabled", "true" },
                { "screen_width", "1980" },
                { "screen_height", "1080" },
                { "browser_language", "zh-CN" },
                { "browser_platform", "Win32" },
                { "browser_name", "Edge" },
                { "browser_version", "125.0.0.0" },
                { "browser_online", "true" },
                { "engine_name", "Blink" },
                { "engine_version", "125.0.0.0" },
                { "os_name", "Windows" },
                { "os_version", "10" },
                { "cpu_core_num", "12" },
                { "device_memory", "8" },
                { "platform", "PC" },
                { "downlink", "10" },
                { "effective_type", "4g" },
                { "round_trip_time", "100" },
                { "webid", "7382872326016435738" }
            };

            var requestUrl = $"https://www.douyin.com/aweme/v1/web/live/search/?{Utils.BuildQueryString(query)}";
            var cookie = (await GetRequestHeaders(cancellationToken: cancellationToken))["Cookie"];
            var headers = new Dictionary<string, string>
            {
                { "accept", "application/json, text/plain, */*" },
                { "accept-language", "zh-CN,zh;q=0.9,en;q=0.8" },
                { "cookie", cookie },
                { "priority", "u=1, i" },
                { "referer", $"https://www.douyin.com/search/{Uri.EscapeUriString(keyword)}?type=live" },
                { "sec-ch-ua", "\"Microsoft Edge\";v=\"125\", \"Chromium\";v=\"125\", \"Not.A/Brand\";v=\"24\"" },
                { "sec-ch-ua-mobile", "?0" },
                { "sec-ch-ua-platform", "\"Windows\"" },
                { "sec-fetch-dest", "empty" },
                { "sec-fetch-mode", "cors" },
                { "sec-fetch-site", "same-origin" },
                { "user-agent", USER_AGENT }
            };
            var resp = await HttpUtil.GetString(requestUrl, headers, cancellationToken: cancellationToken);
            var json = JObject.Parse(resp);
            var items = new List<LiveRoomItem>();
            foreach (var item in json["data"])
            {
                var itemData = JObject.Parse(item["lives"]["rawdata"].ToString());
                var roomItem = new LiveRoomItem()
                {
                    RoomID = itemData["owner"]["web_rid"].ToString(),
                    Title = itemData["title"].ToString(),
                    Cover = itemData["cover"]["url_list"][0].ToString(),
                    UserName = itemData["owner"]["nickname"].ToString(),
                    Online = itemData["stats"]["total_user"].ToObject<int>(),
                };
                items.Add(roomItem);
            }
            return new LiveSearchResult()
            {
                HasMore = items.Count >= 10,
                Rooms = items
            };
        }
        public async Task<bool> GetLiveStatus(object roomId, CancellationToken cancellationToken = default(CancellationToken))
        {
            var id = roomId?.ToString();
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ArgumentException("Room ID is required.", nameof(roomId));
            }
            if (id.Length <= 16)
            {
                return await GetLiveStatusByWebRid(id, cancellationToken: cancellationToken);
            }

            var roomData = await GetRoomDataByRoomID(id, cancellationToken: cancellationToken);
            var room = roomData?["data"]?["room"];
            var status = LiveStatusParser.ReadRequiredNumber(room?["status"]);
            var webRid = TryGetRoomWebRid(room);
            RememberWebRidRoomId(webRid, id);
            if (status == 4)
            {
                if (!string.IsNullOrWhiteSpace(webRid))
                {
                    return await GetLiveStatusByWebRid(webRid, cancellationToken: cancellationToken);
                }
            }
            return LiveStatusParser.IsLive(room?["status"], 2, 4);

        }
        // web_rid ↔ 19 位 room_id 映射（会话内）：优先复用已解析到的映射，reflow 第二通道才能免签名直查。
        private void RememberWebRidRoomId(string webRid, string roomId)
        {
            if (!string.IsNullOrWhiteSpace(webRid) && !string.IsNullOrWhiteSpace(roomId))
            {
                _webRidRoomIds[webRid] = roomId;
            }
        }

        private string GetRememberedRoomId(string webRid)
        {
            string roomId;
            if (!string.IsNullOrWhiteSpace(webRid) && _webRidRoomIds.TryGetValue(webRid, out roomId))
            {
                return roomId;
            }
            return null;
        }

        private static string GetRoomIdFromRoomToken(JToken room)
        {
            if (room == null || room.Type != JTokenType.Object)
            {
                return null;
            }
            var roomId = room["id_str"]?.ToString();
            if (string.IsNullOrWhiteSpace(roomId))
            {
                roomId = room["id"]?.ToString();
            }
            return roomId;
        }

        private static string TryGetRoomWebRid(JToken room)
        {
            if (room == null || room.Type != JTokenType.Object)
            {
                return null;
            }
            var owner = room["owner"];
            if (owner == null || owner.Type != JTokenType.Object)
            {
                return null;
            }
            return owner["web_rid"]?.ToString();
        }

        private async Task<bool> GetLiveStatusByWebRid(string webRid, CancellationToken cancellationToken = default(CancellationToken))
        {
            try
            {
                var data = await GetRoomDataApi(webRid, cancellationToken: cancellationToken);
                var roomData = data?["data"]?[0];
                var statusToken = roomData?["status"];
                RememberWebRidRoomId(webRid, GetRoomIdFromRoomToken(roomData));
                var live = LiveStatusParser.IsLive(statusToken, 2, 4);
                CoreDebug.Log(() => $"[Douyin] GetLiveStatus webRid={webRid} status={statusToken} => {live}");
                return live;
            }
            catch (DouyinRoomDataBlockedException)
            {
                // 命中风控时不回退HTML（暂停期请求会再次被拦），本轮直接失败，下一轮刷新重试。
                throw;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                CoreDebug.Log(() => $"[Douyin] GetLiveStatusByWebRidApi失败 webRid={webRid} error={DouyinRoomRequestPolicy.DescribeError(ex)}");
            }

            // 第二通道：reflow/info（无签名，基于 19 位 room_id），仅复用本会话已解析到的映射。
            var reflowRoomId = GetRememberedRoomId(webRid);
            if (!string.IsNullOrEmpty(reflowRoomId))
            {
                try
                {
                    var reflowData = await GetRoomDataByRoomID(reflowRoomId, cancellationToken: cancellationToken);
                    var reflowRoom = reflowData?["data"]?["room"];
                    var reflowStatus = LiveStatusParser.ReadRequiredNumber(reflowRoom?["status"]);
                    if (reflowStatus == 2)
                    {
                        CoreDebug.Log(() => $"[Douyin] GetLiveStatus reflow第二通道 webRid={webRid} roomId={reflowRoomId} status=2 => True");
                        return true;
                    }
                    // 已结束(4)/其他值不能直接判未开播：主播可能已在新房间开播，继续走HTML兜底确认。
                    CoreDebug.Log(() => $"[Douyin] GetLiveStatus reflow第二通道未确认开播 webRid={webRid} roomId={reflowRoomId} status={reflowStatus}，继续HTML兜底");
                }
                catch (DouyinRoomDataBlockedException) { throw; }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    CoreDebug.Log(() => $"[Douyin] GetLiveStatus reflow第二通道失败 webRid={webRid} roomId={reflowRoomId} error={DouyinRoomRequestPolicy.DescribeError(ex)}");
                }
            }
            else
            {
                CoreDebug.Log(() => $"[Douyin] GetLiveStatus reflow第二通道跳过 webRid={webRid} reason=暂无room_id映射");
            }

            var roomDataHtml = await GetRoomDataHtml(webRid, cancellationToken: cancellationToken);
            var room = roomDataHtml?["roomStore"]?["roomInfo"]?["room"];
            RememberWebRidRoomId(webRid, GetRoomIdFromRoomToken(room));
            return LiveStatusParser.IsLive(room?["status"], 2, 4);
        }
        public Task<List<LiveSuperChatMessage>> GetSuperChatMessages(object roomId, CancellationToken cancellationToken = default(CancellationToken))
        {
            return Task.FromResult(new List<LiveSuperChatMessage>());
        }
        private string GenerateRandomNumber(int length)
        {
            var random = new Random();
            var sb = new StringBuilder();
            for (int i = 0; i < length; i++)
            {
                // 第一位不能为0
                if (i == 0)
                {
                    sb.Append(random.Next(1, 9));
                }
                else
                {
                    sb.Append(random.Next(0, 9));
                }
            }
            return sb.ToString();
        }

        private Task<string> GetABougs(string url, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return Task.FromResult(url);
            }
            try
            {
                var signedUrl = DouyinAbogus.BuildSignedUrl(url, USER_AGENT);
                if (!string.IsNullOrWhiteSpace(signedUrl))
                {
                    CoreDebug.Log(() => $"[Douyin] GetABogus local success len={signedUrl.Length}");
                    return Task.FromResult(signedUrl);
                }
                CoreDebug.Log(() => "[Douyin] GetABogus local empty");
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                CoreDebug.Log(() => $"[Douyin] GetABogus local failed error={DouyinRoomRequestPolicy.DescribeError(ex)}");
            }
            return Task.FromResult(url);
        }

        private static string NormalizeCookie(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "";
            }
            var cookie = value.Trim();
            if (cookie.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
            {
                cookie = cookie.Substring("Cookie:".Length).Trim();
            }
            return cookie;
        }

        private Task<string> ResolveCookieAsync(CancellationToken cancellationToken = default(CancellationToken))
        {
            return cookieCache.ResolveAsync(NormalizeCookie(CoreConfig.GetDouyinCookie()), FetchAnonymousCookieAsync, cancellationToken);
        }

        private async Task<string> FetchAnonymousCookieAsync(CancellationToken cancellationToken)
        {
            var requestHeaders = SnapshotRequestHeaders();
            requestHeaders.Remove("Cookie");
            requestHeaders.Remove("cookie");
            try
            {
                using (var response = await HttpUtil.Get("https://live.douyin.com/", requestHeaders,
                    ensureSuccess: false, cancellationToken: cancellationToken))
                {
                    if (!response.IsSuccessStatusCode) return "";
                    var cookies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    MergeCookiesFromResponse(cookies, response);
                    return BuildCookie(cookies);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                CoreDebug.Log(() => $"[Douyin] 匿名Cookie预请求失败 error={DouyinRoomRequestPolicy.DescribeError(ex)}");
                return "";
            }
        }

        private static void MergeCookiesFromResponse(Dictionary<string, string> cookieMap, HttpResponseMessage resp)
        {
            if (resp == null)
            {
                return;
            }
            if (resp.Headers.TryGetValues("Set-Cookie", out var values))
            {
                foreach (var item in values)
                {
                    var pair = item.Split(';')[0];
                    MergeCookiePair(cookieMap, pair);
                }
            }
        }

        private static void MergeCookiePair(Dictionary<string, string> map, string pair)
        {
            if (string.IsNullOrWhiteSpace(pair)) return;
            var kv = pair.Split(new[] { '=' }, 2);
            var key = kv[0].Trim();
            if (key.Length > 0 && !map.ContainsKey(key)) map[key] = kv.Length > 1 ? kv[1].Trim() : "";
        }

        private static string BuildCookie(Dictionary<string, string> map)
        {
            if (map == null || map.Count == 0)
            {
                return "";
            }
            return string.Join("; ", map.Select(kv => $"{kv.Key}={kv.Value}"));
        }
    }
}
