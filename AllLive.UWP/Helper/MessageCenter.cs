using AllLive.Core.Interface;
using AllLive.Core.Models;
using AllLive.UWP.Controls;
using AllLive.UWP.Models;
using AllLive.UWP.ViewModels;
using AllLive.UWP.Views;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.Popups;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;

namespace AllLive.UWP.Helper
{
    public static class MessageCenter
    {
        private static readonly ConcurrentDictionary<string, int> OpenLiveRoomWindows = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, byte> OpeningLiveRoomWindows = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, FavoriteLiveInfo> FavoriteLiveInfoCache = new ConcurrentDictionary<string, FavoriteLiveInfo>(StringComparer.OrdinalIgnoreCase);
        private static int ActiveLiveRoomWindowCount;
        private static int LiveRoomMemorySnapshotScheduled;
        public delegate void NavigatePageHandler(Type page, object data);
        public static event NavigatePageHandler NavigatePageEvent;
        public delegate void ChangeTitleHandler(string title, string logo);
        public static event ChangeTitleHandler ChangeTitleEvent;
        public static event EventHandler<bool> HideTitlebarEvent;
        public static event EventHandler UpdateFavoriteEvent;
        public static event EventHandler<FavoriteLiveInfo> FavoriteLiveInfoUpdatedEvent;
        public static event EventHandler UpdatePanelDisplayModeEvent;
        public static bool HasActiveLiveRoomWindows => Volatile.Read(ref ActiveLiveRoomWindowCount) > 0;
        public async static void OpenLiveRoom(ILiveSite liveSite, LiveRoomItem item)
        {
            var arg = new PageArgs()
            {
                Site = liveSite,
                Data = item
            };

            // 如果是哔哩哔哩
            if (liveSite.Name == "哔哩哔哩直播" && !BiliAccount.Instance.Logined&&!SettingHelper.GetValue(SettingHelper.IGNORE_BILI_LOGIN_TIP,false))
            {
                // 弹窗询问是否登录（ContentDialog 跟随主题）
                var dialog = ThemeHelper.CreateContentDialog();
                dialog.Title = "未登录";
                dialog.Content = new TextBlock
                {
                    Text = "您尚未登录哔哩哔哩账号，部分直播可能无法观看，是否前往登录账号？",
                    TextWrapping = TextWrapping.Wrap
                };
                dialog.PrimaryButtonText = "登录";
                dialog.SecondaryButtonText = "取消";
                dialog.CloseButtonText = "不再提示";
                dialog.DefaultButton = ContentDialogButton.Primary;
                var result = await dialog.ShowAsync();
                if (result == ContentDialogResult.Primary)
                {
                    var login = await BiliBiliLogin();
                    if (login)
                    {
                        NavigatePage(typeof(LiveRoomPage), arg);
                    }
                    else
                    {
                        Utils.ShowMessageToast("未登录成功");
                        NavigatePage(typeof(LiveRoomPage), arg);
                    }
                }
                else if (result == ContentDialogResult.None)
                {
                    // CloseButton = 不再提示
                    SettingHelper.SetValue(SettingHelper.IGNORE_BILI_LOGIN_TIP, true);
                    NavigatePage(typeof(LiveRoomPage), arg);
                }
                else
                {
                    NavigatePage(typeof(LiveRoomPage), arg);
                }
                return;
            }

            //if (SettingHelper.GetValue(SettingHelper.NEW_WINDOW_LIVEROOM, false))
            //{
            //    CoreApplicationView newView = CoreApplication.CreateNewView();
            //    int newViewId = 0;
            //    await newView.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            //    {
            //        Frame frame = new Frame();
            //        frame.Navigate(typeof(LiveRoomPage), arg);
            //        Window.Current.Content = frame;
            //        Window.Current.Activate();
            //        newViewId = ApplicationView.GetForCurrentView().Id;
            //        ApplicationView.GetForCurrentView().Consolidated += (sender, args) =>
            //        {
            //            frame.Navigate(typeof(BlankPage));
            //            CoreWindow.GetForCurrentThread().Close();
            //        };
            //    });
            //    bool viewShown = await ApplicationViewSwitcher.TryShowAsStandaloneAsync(newViewId);
            //}
            //else
            //{
                NavigatePage(typeof(LiveRoomPage), arg);
                //(Window.Current.Content as Frame).Navigate(typeof(LiveRoomPage), arg);
           // }

        }

        public async static void NavigatePage(Type page, object data)
        {
            if (SettingHelper.GetValue(SettingHelper.NEW_WINDOW_LIVEROOM, true) && page == typeof(LiveRoomPage))
                await OpenLiveRoomWindowAsync(data);
            else
                NavigatePageEvent?.Invoke(page, data);
        }

        private static async Task OpenLiveRoomWindowAsync(object data)
        {
            var liveRoomKey = GetLiveRoomWindowKey(data);
            // The opening claim protects lookup and initial showing. Once the view is
            // shown, subsequent clicks can restore it even while the loading UI is up.
            if (!TryMarkLiveRoomWindowOpening(liveRoomKey)) return;

            var clock = LogHelper.Enabled ? Stopwatch.StartNew() : null;
            long reservedAt = -1, createdAt = -1, dispatcherAt = -1, registeredAt = -1, activatedAt = -1;
            long shownAt = -1, renderedAt = -1, navigatingAt = -1, readyAt = -1;
            var outcome = "closed";
            var holdsOpeningClaim = true;
            CoreApplicationView newView = null;
            Grid root = null;
            Grid loading = null;
            Frame frame = null;
            var newViewId = 0;
            var viewClosed = 0;
            Task<long> firstFrame = null;
            Action stopWaitingForFirstFrame = null;
            var pageReady = false;
            try
            {
                if (!string.IsNullOrWhiteSpace(liveRoomKey) &&
                    OpenLiveRoomWindows.TryGetValue(liveRoomKey, out var existingViewId))
                {
                    outcome = "reuse";
                    newViewId = existingViewId;
                    if (existingViewId == ApplicationView.GetForCurrentView().Id) return;
                    try
                    {
                        if (await ApplicationViewSwitcher.TryShowAsStandaloneAsync(existingViewId)) return;
                    }
                    catch (Exception ex)
                    {
                        LogHelper.LogDebug(() => "[Window] Existing view unavailable: " + ex.GetType().Name);
                    }
                    if (OpenLiveRoomWindows.TryGetValue(liveRoomKey, out var registeredViewId) &&
                        registeredViewId == existingViewId)
                    {
                        // A rejected show request does not establish that this view closed.
                        outcome = "reuse-rejected";
                        Utils.ShowMessageToast("无法恢复直播间窗口，请从任务栏切换或重试");
                        return;
                    }
                    outcome = "closed";
                    newViewId = 0;
                }

                using (var serviceView = LocalServiceManager.ReserveNewView())
                {
                    reservedAt = clock?.ElapsedMilliseconds ?? -1;
                    newView = CoreApplication.CreateNewView();
                    createdAt = clock?.ElapsedMilliseconds ?? -1;
                    if (!await RunLiveRoomViewActionAsync(newView, () =>
                    {
                        dispatcherAt = clock?.ElapsedMilliseconds ?? -1;
                        var view = ApplicationView.GetForCurrentView();
                        var window = Window.Current;
                        var coreWindow = window.CoreWindow;
                        newViewId = view.Id;

                        void MarkClosed()
                        {
                            RemoveLiveRoomWindow(liveRoomKey, newViewId);
                            Interlocked.Exchange(ref viewClosed, 1);
                            stopWaitingForFirstFrame?.Invoke();
                            stopWaitingForFirstFrame = null;
                        }

                        view.Consolidated += (sender, args) =>
                        {
                            MarkClosed();
                            if (!(frame?.Content is LiveRoomPage))
                            {
                                window.Content = null;
                                try { coreWindow.Close(); } catch { }
                            }
                        };
                        coreWindow.Closed += (sender, args) => MarkClosed();
                        LocalServiceManager.RegisterCurrentView();
                        DouyinPauseToast.RegisterCurrentView();
                        registeredAt = clock?.ElapsedMilliseconds ?? -1;
                        frame = new Frame();
                        loading = CreateLiveRoomLoading(data, out var titleBar);
                        root = new Grid();
                        ThemeHelper.Apply(root);
                        var chromeBrush = new SolidColorBrush(App.UpdateTitleBarColors());
                        root.Background = chromeBrush;
                        loading.Background = chromeBrush;
                        titleBar.Background = chromeBrush;
                        root.Children.Add(frame);
                        root.Children.Add(loading);
                        if (!string.IsNullOrWhiteSpace(liveRoomKey))
                            OpenLiveRoomWindows[liveRoomKey] = newViewId;
                        CoreApplication.GetCurrentView().TitleBar.ExtendViewIntoTitleBar = true;
                        var appTitleBar = ApplicationView.GetForCurrentView().TitleBar;
                        appTitleBar.BackgroundColor = chromeBrush.Color;
                        appTitleBar.InactiveBackgroundColor = chromeBrush.Color;
                        appTitleBar.ButtonBackgroundColor = chromeBrush.Color;
                        appTitleBar.ButtonInactiveBackgroundColor = chromeBrush.Color;
                        window.SetTitleBar(titleBar);
                        window.Content = root;
                        // TryShow can present the shell before its caller resumes.
                        firstFrame = WaitForLiveRoomFirstFrameAsync(window, root, clock, out stopWaitingForFirstFrame);
                        window.Activate();
                        activatedAt = clock?.ElapsedMilliseconds ?? -1;
                    })) return;
                }

                if (Volatile.Read(ref viewClosed) != 0) return;
                var shown = await ApplicationViewSwitcher.TryShowAsStandaloneAsync(newViewId);
                shownAt = clock?.ElapsedMilliseconds ?? -1;
                if (Volatile.Read(ref viewClosed) != 0) return;
                if (!shown)
                {
                    outcome = "show-rejected";
                    Utils.ShowMessageToast("打开直播间窗口失败，请重试");
                    return;
                }

                ClearLiveRoomWindowOpening(liveRoomKey);
                holdsOpeningClaim = false;
                while (!pageReady)
                {
                    var rendered = await firstFrame;
                    if (Volatile.Read(ref viewClosed) != 0) return;

                    if (!await RunLiveRoomViewActionAsync(newView, () =>
                    {
                        if (Volatile.Read(ref viewClosed) != 0) return;
                        stopWaitingForFirstFrame = null;
                        var window = Window.Current;
                        if (!window.Visible)
                        {
                            firstFrame = WaitForLiveRoomFirstFrameAsync(window, root, clock, out stopWaitingForFirstFrame);
                            return;
                        }

                        renderedAt = rendered;
                        navigatingAt = clock?.ElapsedMilliseconds ?? -1;
                        if (!frame.Navigate(typeof(LiveRoomPage), data, new SuppressNavigationTransitionInfo()) ||
                            !(frame.Content is LiveRoomPage room))
                            throw new InvalidOperationException("Live room navigation failed.");
                        // The page registers its attached title bar in Loaded. Keep the
                        // loading bar attached until the page can take over the drag area.
                        void RemoveLoading()
                        {
                            root.Children.Remove(loading);
                            loading = null;
                        }

                        void OnRoomLoaded(object sender, RoutedEventArgs args)
                        {
                            room.Loaded -= OnRoomLoaded;
                            RemoveLoading();
                        }

                        if (room.IsLoaded) RemoveLoading();
                        else room.Loaded += OnRoomLoaded;
                        readyAt = clock?.ElapsedMilliseconds ?? -1;
                        pageReady = true;
                    })) return;
                    if (Volatile.Read(ref viewClosed) != 0) return;
                }
                outcome = "ready";
            }
            catch (Exception ex)
            {
                outcome = "failed";
                LogHelper.LogDebug(() => "[Window] Open failed: " + (ex.InnerException ?? ex).GetType().Name);
                if (Volatile.Read(ref viewClosed) == 0)
                    Utils.ShowMessageToast("打开直播间失败，请重试");
            }
            finally
            {
                if (!pageReady && newView != null && Volatile.Read(ref viewClosed) == 0)
                {
                    RemoveLiveRoomWindow(liveRoomKey, newViewId);
                    if (newViewId != 0) LocalServiceManager.UnregisterView(newViewId);
                    try
                    {
                        var cleanup = Task.CompletedTask;
                        if (await RunLiveRoomViewActionAsync(newView, () =>
                        {
                            if (Interlocked.Exchange(ref viewClosed, 1) != 0) return;
                            stopWaitingForFirstFrame?.Invoke();
                            stopWaitingForFirstFrame = null;
                            if (frame?.Content is LiveRoomPage room)
                                cleanup = room.CloseLiveRoomWindowAsync();
                            else
                            {
                                Window.Current.Content = null;
                                try { Window.Current.CoreWindow.Close(); } catch { }
                            }
                        })) await cleanup;
                    }
                    catch { /* The view may already have closed its dispatcher. */ }
                }
                if (holdsOpeningClaim) ClearLiveRoomWindowOpening(liveRoomKey);
                if (clock != null)
                {
                    var totalMs = clock.ElapsedMilliseconds;
                    _ = Task.Run(() => LogHelper.LogDebug(
                        $"[Window] Open timing result={outcome} view={newViewId} totalMs={totalMs} " +
                        $"reserveMs={reservedAt} createMs={createdAt} dispatcherMs={dispatcherAt} registeredMs={registeredAt} " +
                        $"activateMs={activatedAt} showMs={shownAt} renderMs={renderedAt} " +
                        $"navigateStartMs={navigatingAt} readyMs={readyAt}"));
                }
            }
        }

        private static async Task<bool> RunLiveRoomViewActionAsync(CoreApplicationView view, Action action)
        {
            ExceptionDispatchInfo failure = null;
            var ran = await view.Dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try { action(); }
                catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            });
            failure?.Throw();
            return ran;
        }

        private static Grid CreateLiveRoomLoading(object data, out Grid titleBar)
        {
            var colors = new UISettings();
            var background = new SolidColorBrush(App.GetLiveRoomTitleBarBackground(colors));
            var foreground = new SolidColorBrush(ThemeHelper.GetTitleBarButtonForeground(colors.GetColorValue(UIColorType.Foreground)));
            var room = (data as PageArgs)?.Data as LiveRoomItem;
            titleBar = new Grid { Height = 32, VerticalAlignment = VerticalAlignment.Top, Background = background };
            titleBar.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(room?.UserName) ? "直播间" : room.UserName,
                Margin = new Thickness(12, 0, 144, 0),
                FontSize = 12,
                Foreground = foreground,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var indicator = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            indicator.Children.Add(new ProgressRing
            {
                Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center, IsActive = true
            });
            indicator.Children.Add(new TextBlock
            {
                Text = "正在打开直播间…",
                Margin = new Thickness(0, 12, 0, 0),
                Foreground = foreground
            });
            var loading = new Grid { Background = background };
            loading.Children.Add(indicator);
            loading.Children.Add(titleBar);
            return loading;
        }

        private static Task<long> WaitForLiveRoomFirstFrameAsync(Window window, Grid root, Stopwatch clock, out Action cancel)
        {
            var presentation = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            // Some presentation modes may skip the XAML render callback. Bound the
            // visible wait, and pause it completely while the window is hidden.
            var fallback = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };

            void OnRendered(object sender, RenderedEventArgs args)
            {
                if (window.Visible && root.IsLoaded) Complete(clock?.ElapsedMilliseconds ?? 0);
            }

            void OnVisibilityChanged(object sender, VisibilityChangedEventArgs args)
            {
                CompositionTarget.Rendered -= OnRendered;
                fallback.Stop();
                if (args.Visible)
                {
                    CompositionTarget.Rendered += OnRendered;
                    fallback.Start();
                }
            }

            void OnTimeout(object sender, object args)
            {
                if (window.Visible) Complete(-1);
            }

            void Complete(long renderedAt)
            {
                if (presentation.Task.IsCompleted) return;
                CompositionTarget.Rendered -= OnRendered;
                window.VisibilityChanged -= OnVisibilityChanged;
                fallback.Stop();
                fallback.Tick -= OnTimeout;
                presentation.TrySetResult(renderedAt);
            }

            cancel = () => Complete(-1);
            window.VisibilityChanged += OnVisibilityChanged;
            fallback.Tick += OnTimeout;
            if (window.Visible)
            {
                CompositionTarget.Rendered += OnRendered;
                fallback.Start();
            }
            return presentation.Task;
        }

        private static void RemoveLiveRoomWindow(string liveRoomKey, int viewId)
        {
            if (string.IsNullOrWhiteSpace(liveRoomKey)) return;
            // A late Closed callback must not remove a replacement window's registration.
            ((ICollection<KeyValuePair<string, int>>)OpenLiveRoomWindows).Remove(
                new KeyValuePair<string, int>(liveRoomKey, viewId));
        }

        public static void ChangeTitle(string title, ILiveSite site = null)
        {
            // The main shell owns this event. Separate views update their own title.
            if (!CoreApplication.MainView.Dispatcher.HasThreadAccess) return;
            var logo = "ms-appx:///Assets/Square44x44Logo.png";
            if (site != null)
            {
                var siteInfo = MainVM.Sites.FirstOrDefault(x => x.LiveSite.Equals(site));
                if (siteInfo != null)
                {
                    logo = siteInfo.Logo;
                }
            }

            ChangeTitleEvent?.Invoke(title, logo);
        }
        public static void HideTitlebar(bool show)
        {
            HideTitlebarEvent?.Invoke(null, show);
        }

        public static void UpdateFavorite()
        {
            var dispatcher = CoreApplication.MainView?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasThreadAccess)
            {
                _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    UpdateFavoriteEvent?.Invoke(null, EventArgs.Empty);
                });
                return;
            }
            UpdateFavoriteEvent?.Invoke(null, EventArgs.Empty);
        }
        public static void UpdateFavoriteLiveInfo(string siteName, string roomId, string sourceRoomId, string title, bool liveStatus)
        {
            if (string.IsNullOrWhiteSpace(siteName) || (string.IsNullOrWhiteSpace(roomId) && string.IsNullOrWhiteSpace(sourceRoomId)))
            {
                return;
            }
            var liveInfo = new FavoriteLiveInfo()
            {
                SiteName = siteName,
                RoomID = roomId ?? string.Empty,
                SourceRoomID = sourceRoomId ?? string.Empty,
                Title = title ?? string.Empty,
                LiveStatus = liveStatus
            };
            CacheFavoriteLiveInfo(liveInfo, liveInfo.RoomID);
            CacheFavoriteLiveInfo(liveInfo, liveInfo.SourceRoomID);

            var dispatcher = CoreApplication.MainView?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasThreadAccess)
            {
                _ = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                {
                    FavoriteLiveInfoUpdatedEvent?.Invoke(null, liveInfo);
                });
                return;
            }
            FavoriteLiveInfoUpdatedEvent?.Invoke(null, liveInfo);
        }

        public static List<FavoriteLiveInfo> GetFavoriteLiveInfoCache()
        {
            return FavoriteLiveInfoCache.Values.Distinct().ToList();
        }

        private static void CacheFavoriteLiveInfo(FavoriteLiveInfo liveInfo, string roomId)
        {
            if (liveInfo == null || string.IsNullOrWhiteSpace(roomId))
            {
                return;
            }
            FavoriteLiveInfoCache[GetFavoriteLiveInfoKey(liveInfo.SiteName, roomId)] = liveInfo;
        }

        private static string GetFavoriteLiveInfoKey(string siteName, string roomId)
        {
            return $"{siteName}|{roomId}";
        }
        public static void UpdatePanelDisplayMode()
        {
            UpdatePanelDisplayModeEvent?.Invoke(null, new EventArgs());
        }

        public static void RegisterLiveRoomWindow()
        {
            Interlocked.Increment(ref ActiveLiveRoomWindowCount);
        }

        public static void UnregisterLiveRoomWindow()
        {
            var count = Interlocked.Decrement(ref ActiveLiveRoomWindowCount);
            if (count <= 0)
            {
                Interlocked.Exchange(ref ActiveLiveRoomWindowCount, 0);
                ScheduleLastLiveRoomMemorySnapshot();
            }
        }

        private static void ScheduleLastLiveRoomMemorySnapshot()
        {
            if (!LogHelper.Enabled || Interlocked.CompareExchange(ref LiveRoomMemorySnapshotScheduled, 1, 0) != 0)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(3));
                    if (Volatile.Read(ref ActiveLiveRoomWindowCount) > 0 || !OpeningLiveRoomWindows.IsEmpty)
                    {
                        return;
                    }

                    // All views share the managed heap. Forced collections/finalizer waits
                    // can stall the next opening view even when scheduled on Task.Run.
                    // Resource owners dispose explicitly; leave collection to the runtime.
                    LogMemorySnapshot("最后一个直播间已关闭，资源释放后采样");
                    await Task.Delay(TimeSpan.FromSeconds(10));
                    if (Volatile.Read(ref ActiveLiveRoomWindowCount) == 0)
                    {
                        LogMemorySnapshot("直播间关闭后10秒采样");
                    }
                    await Task.Delay(TimeSpan.FromSeconds(20));
                    if (Volatile.Read(ref ActiveLiveRoomWindowCount) == 0)
                    {
                        LogMemorySnapshot("直播间关闭后30秒采样");
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.Log("直播间内存采样失败", LogType.ERROR, ex);
                }
                finally
                {
                    Interlocked.Exchange(ref LiveRoomMemorySnapshotScheduled, 0);
                }
            });
        }

        private static void LogMemorySnapshot(string stage)
        {
            if (!LogHelper.Enabled)
            {
                return;
            }

            LogHelper.Log($"{stage}。AppMemory={MemoryManager.AppMemoryUsage} Managed={GC.GetTotalMemory(false)} ActiveLiveRoomWindows={Volatile.Read(ref ActiveLiveRoomWindowCount)}", LogType.DEBUG);
        }

        public static async Task<bool> BiliBiliLogin()
        {
            BiliLoginDialog biliLoginDialog = new BiliLoginDialog();
            await biliLoginDialog.ShowAsync();
            return BiliAccount.Instance.Logined;

        }

        private static string GetLiveRoomWindowKey(object data)
        {
            var pageArgs = data as PageArgs;
            var room = pageArgs?.Data as LiveRoomItem;
            var siteName = pageArgs?.Site?.Name?.Trim();
            var roomId = room?.RoomID?.Trim();
            if (string.IsNullOrWhiteSpace(siteName) || string.IsNullOrWhiteSpace(roomId))
            {
                return null;
            }
            return $"{siteName}|{roomId}";
        }

        private static bool TryMarkLiveRoomWindowOpening(string liveRoomKey)
        {
            return string.IsNullOrWhiteSpace(liveRoomKey) || OpeningLiveRoomWindows.TryAdd(liveRoomKey, 0);
        }

        private static void ClearLiveRoomWindowOpening(string liveRoomKey)
        {
            if (string.IsNullOrWhiteSpace(liveRoomKey))
            {
                return;
            }
            OpeningLiveRoomWindows.TryRemove(liveRoomKey, out _);
        }
    }
    public class FavoriteLiveInfo
    {
        public string SiteName { get; set; }
        public string RoomID { get; set; }
        public string SourceRoomID { get; set; }
        public string Title { get; set; }
        public bool LiveStatus { get; set; }
    }
    class BlankPage : Page { }

}
