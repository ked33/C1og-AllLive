using AllLive.Core.Interface;
using AllLive.UWP.Helper;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace AllLive.UWP.ViewModels
{
    public class MainVM
    {

        public static List<Site> Sites = new List<Site>() {
            new Site(() => new AllLive.Core.BiliBili())
            {
                SiteType=LiveSite.Bilibili,
                Name="哔哩哔哩直播",
                Logo="ms-appx:///Assets/Logo/bilibili.png",
            },
            new Site(() => new AllLive.Core.Douyu())
            {
                SiteType=LiveSite.Douyu,
                Name="斗鱼直播",
                Logo="ms-appx:///Assets/Logo/douyu.png",
            },
            new Site(() => new AllLive.Core.Huya())
            {
                SiteType=LiveSite.Huya,
                Name="虎牙直播",
                Logo="ms-appx:///Assets/Logo/huya.png",
            },
            new Site(() => new AllLive.Core.Douyin())
            {
                SiteType=LiveSite.Douyin,
                Name="抖音直播",
                Logo="ms-appx:///Assets/Logo/douyin.png",
            },
            new Site(() => new AllLive.Core.Twitch())
            {
                SiteType=LiveSite.Twitch,
                Name="Twitch直播",
                // 当前仓库没有 Twitch 专用图标，先使用通用占位图，避免引入
                // 未核实授权的第三方 Logo 资源。
                Logo="ms-appx:///Assets/Placeholder/Placeholder1x1.png",
            },
        };

    }
    public class Site
    {
        private readonly Lazy<ILiveSite> liveSite;

        public Site(Func<ILiveSite> createSite)
        {
            // Account restoration and tab labels should not construct unrelated HTTP clients.
            liveSite = new Lazy<ILiveSite>(createSite);
        }

        public LiveSite SiteType { get; set; }
        public string Name { get; set; }
        public ILiveSite LiveSite => liveSite.Value;
        public string Logo { get; set; }
    }
}
