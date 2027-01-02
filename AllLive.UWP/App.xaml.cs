using AllLive.UWP.Helper;
using AllLive.UWP.Models;
using CoreConfig = AllLive.Core.Helper.CoreConfig;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Core;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Navigation;

namespace AllLive.UWP
{
    /// <summary>
    /// 提供特定于应用程序的行为，以补充默认的应用程序类。
    /// </summary>
    sealed partial class App : Application
    {
        /// <summary>
        /// 初始化单一实例应用程序对象。这是执行的创作代码的第一行，
        /// 已执行，逻辑上等同于 main() 或 WinMain()。
        /// </summary>
        public App()
        {
            startupClock.Start();
            this.InitializeComponent();
            ApplyDouyuSignServiceSetting();
            ApplyDouyuDeviceIdSetting();
            ApplyDouyinSignServiceSetting();
            ApplyBilibiliFilterSetting();
            LogHelper.SetEnabled(SettingHelper.GetValue<bool>(SettingHelper.LOG_ENABLED, false));
            AllLive.Core.Helper.CoreDebug.IsEnabled = () => LogHelper.Enabled;
            AllLive.Core.Helper.CoreDebug.Logger = message => LogHelper.Log(message, LogType.DEBUG);
            DouyinPauseToast.Initialize();
            AllLive.Core.DouyinRequestGate.BlockedPauseSecondsProvider = () => SettingHelper.GetDouyinHttp444PauseSeconds();
            AllLive.Core.DouyinRequestGate.CaptchaPauseSecondsProvider = () => SettingHelper.GetDouyinCaptchaPauseSeconds();
            if (Utils.IsXbox && SettingHelper.GetValue<int>(SettingHelper.XBOX_MODE, 0) == 0)
            {
                this.RequiresPointerMode = Windows.UI.Xaml.ApplicationRequiresPointerMode.WhenRequested;
            }

            App.Current.UnhandledException += App_UnhandledException;
            this.Suspending += OnSuspending;
        }

        private static void ApplyDouyuSignServiceSetting()
        {
            var enabled = SettingHelper.GetValue<bool>(SettingHelper.DOUYU_SIGN_ENABLED, true);
            var url = SettingHelper.GetValue<string>(SettingHelper.DOUYU_SIGN_URL, SettingHelper.DOUYU_SIGN_URL_DEFAULT);
            if (enabled)
            {
                CoreConfig.SetDouyuSignServiceUrl(url);
            }
            else
            {
                CoreConfig.SetDouyuSignServiceUrl(SettingHelper.DOUYU_SIGN_URL_PUBLIC);
            }
        }

        private static void ApplyDouyuDeviceIdSetting()
        {
            CoreConfig.SetDouyuDeviceId(SettingHelper.GetDouyuDeviceId());
        }

        private static void ApplyDouyinSignServiceSetting()
        {
            var enabled = SettingHelper.GetValue<bool>(SettingHelper.DOUYIN_SIGN_ENABLED, true);
            var url = SettingHelper.GetValue<string>(SettingHelper.DOUYIN_SIGN_URL, SettingHelper.DOUYIN_SIGN_URL_DEFAULT);
            if (enabled)
            {
                CoreConfig.SetDouyinSignServiceUrl(url);
            }
            else
            {
                CoreConfig.SetDouyinSignServiceUrl(SettingHelper.DOUYIN_SIGN_URL_PUBLIC);
            }
        }

        private static void ApplyBilibiliFilterSetting()
        {
            CoreConfig.SetBilibiliFilterHiddenRooms(SettingHelper.GetValue<bool>(SettingHelper.BILI_FILTER_HIDDEN_ROOMS, true));
        }

        private static async Task ApplyDouyinCookieSettingAsync()
        {
            var cookie = await DouyinCookieStore.LoadAsync();
            if (string.IsNullOrWhiteSpace(cookie))
            {
                cookie = SettingHelper.GetValue<string>(SettingHelper.DOUYIN_COOKIE, "");
            }
            CoreConfig.SetDouyinCookie(cookie);
        }
        private void RegisterExceptionHandlingSynchronizationContext()
        {
            ExceptionHandlingSynchronizationContext
                .Register()
                .UnhandledException += SynchronizationContext_UnhandledException;
        }
        private void SynchronizationContext_UnhandledException(object sender, AysncUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            try
            {
                LogHelper.Log("程序运行出现错误", LogType.ERROR, e.Exception);
                Utils.ShowMessageToast("程序出现一个错误，已记录");
            }
            catch (Exception)
            {
            }
        }
        private void App_UnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            try
            {
                LogHelper.Log("程序运行出现错误", LogType.ERROR, e.Exception);
                Utils.ShowMessageToast("程序出现一个错误，已记录");
            }
            catch (Exception)
            {
            }

        }


        // One foreground launch per process. Never hold up activation on this signal.
        private static readonly Stopwatch startupClock = new Stopwatch();
        private static readonly TaskCompletionSource<long> firstFrame =
            new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        internal static Task FirstFrame => firstFrame.Task;
        internal static long StartupMilliseconds => startupClock.ElapsedMilliseconds;
        private bool prelaunched;

        // Start the SELECT alongside XAML construction. Only the initial load consumes
        // this task. Later visits, refreshes and imports always read the database again.
        private static Task<List<FavoriteItem>> startupFavorites;
        internal static Task<List<FavoriteItem>> TakeStartupFavorites()
        {
            return System.Threading.Interlocked.Exchange(ref startupFavorites, null);
        }

        private static Task startupInitialization;
        private static readonly object startupInitializationLock = new object();

        internal static Task EnsureStartupInitializationAsync()
        {
            lock (startupInitializationLock)
            {
                if (startupInitialization == null || startupInitialization.IsFaulted || startupInitialization.IsCanceled)
                {
                    startupInitialization = InitializeStartupAsync();
                }
                return startupInitialization;
            }
        }

        private static Task InitializeStartupAsync()
        {
            // The database and both account stores are independent of the XAML thread.
            return Task.WhenAll(
                DatabaseHelper.InitializeDatabase(),
                Task.Run(ApplyDouyinCookieSettingAsync),
                Task.Run(DouyuAccount.InitializeAsync));
        }

        private static void OnFirstFrameRendered(object sender, RenderedEventArgs args)
        {
            if (Window.Current.Visible) firstFrame.TrySetResult(StartupMilliseconds);
        }

        protected override async void OnLaunched(LaunchActivatedEventArgs e)
        {
            if (e.PrelaunchActivated)
            {
                prelaunched = true;
                await EnsureStartupInitializationAsync();
                return;
            }

            // A Windows prelaunch may precede the actual click by minutes.
            var wasPrelaunched = prelaunched;
            prelaunched = false;
            if (wasPrelaunched) startupClock.Restart();
            var launchMs = StartupMilliseconds;
            var initialization = EnsureStartupInitializationAsync();
            var window = Window.Current;
            var rootFrame = window.Content as Frame;
            if (rootFrame?.Content != null)
            {
                window.Activate();
                ThemeHelper.Apply(rootFrame);
                LocalServiceManager.RegisterCurrentView();
                DouyinPauseToast.RegisterCurrentView();
                await initialization;
                return;
            }

            startupFavorites = DatabaseHelper.GetFavorites();
            LocalServiceManager.Initialize();
            if (Utils.IsXbox)
            {
                ApplicationView.GetForCurrentView().SetDesiredBoundsMode(ApplicationViewBoundsMode.UseCoreWindow);
                Resources["GridViewDesiredWidth"] = 200.0;
                Resources["GridViewItemHeight"] = 148.0;
            }

            if (rootFrame == null)
            {
                rootFrame = new Frame();
                rootFrame.NavigationFailed += OnNavigationFailed;
                rootFrame.Navigated += RootFrame_Navigated;
            }
            var prepareMs = StartupMilliseconds;
            ThemeHelper.Apply(rootFrame);
            var themeMs = StartupMilliseconds;
            window.Content = rootFrame;
            rootFrame.Navigate(typeof(BaseFramePage), e.Arguments, new SuppressNavigationTransitionInfo());
            var navigationMs = StartupMilliseconds;
            CompositionTarget.Rendered += OnFirstFrameRendered;
            window.Activate();
            var activatedMs = StartupMilliseconds;
            LocalServiceManager.RegisterCurrentView();
            DouyinPauseToast.RegisterCurrentView();

            // Some presentation modes skip Rendered. Only deferred work waits, and
            // a missing callback must never disable live status or update checks.
            await Task.WhenAny(FirstFrame, Task.Delay(500));
            CompositionTarget.Rendered -= OnFirstFrameRendered;
            firstFrame.TrySetResult(-1);
            var frameMs = await firstFrame.Task;
            if (LogHelper.Enabled)
            {
                _ = Task.Run(() => LogHelper.LogDebug(
                    $"[Startup] prelaunch={wasPrelaunched} launchMs={launchMs} prepareMs={prepareMs} themeMs={themeMs} " +
                    $"navigationMs={navigationMs} activatedMs={activatedMs} frameMs={frameMs}"));
            }

            await initialization;
            _ = DouyuAccount.RefreshAsync();
        }

        // UISettings 必须复用单例：每次 new 并订阅 ColorValuesChanged 会被系统事件源
        // 永久持有（旧实例的订阅无法通过新实例的 -= 解除），反复调用会无限累积。
        private static UISettings titleBarUISettings;
        private static readonly object titleBarSettingsLock = new object();
        private static readonly object titleBarViewsLock = new object();
        private static readonly Dictionary<CoreWindow, CoreDispatcher> titleBarViews =
            new Dictionary<CoreWindow, CoreDispatcher>();

        public static void SetTitleBar()
        {
            UpdateTitleBarColors();
        }

        internal static Color UpdateTitleBarColors()
        {
            UISettings settings;
            lock (titleBarSettingsLock)
            {
                if (titleBarUISettings == null)
                {
                    titleBarUISettings = new UISettings();
                    titleBarUISettings.ColorValuesChanged += TitleBarColorValuesChanged;
                }
                settings = titleBarUISettings;
            }

            var window = Window.Current?.CoreWindow;
            if (window != null)
            {
                RegisterTitleBarWindow(window);
            }
            return ApplyTitleBarColors(settings);
        }

        private static void TitleBarColorValuesChanged(UISettings sender, object args)
        {
            CoreDispatcher[] dispatchers;
            lock (titleBarViewsLock)
            {
                dispatchers = titleBarViews.Values.ToArray();
            }

            foreach (var dispatcher in dispatchers)
            {
                try
                {
                    if (dispatcher.HasThreadAccess)
                    {
                        ApplyTitleBarColorsSafe(sender);
                    }
                    else
                    {
                        _ = dispatcher.TryRunAsync(CoreDispatcherPriority.Low,
                            () => ApplyTitleBarColorsSafe(sender));
                    }
                }
                catch
                {
                    // The view may have closed between copying the dispatchers and dispatching.
                }
            }
        }

        private static void RegisterTitleBarWindow(CoreWindow window)
        {
            lock (titleBarViewsLock)
            {
                if (!titleBarViews.ContainsKey(window))
                {
                    titleBarViews.Add(window, window.Dispatcher);
                    window.Closed += TitleBarWindow_Closed;
                }
            }
        }

        private static void TitleBarWindow_Closed(CoreWindow sender, CoreWindowEventArgs args)
        {
            lock (titleBarViewsLock)
            {
                titleBarViews.Remove(sender);
            }
            sender.Closed -= TitleBarWindow_Closed;
        }

        private static void ApplyTitleBarColorsSafe(UISettings settings)
        {
            try
            {
                ApplyTitleBarColors(settings);
            }
            catch
            {
                // A view can finish closing after its dispatcher receives the update.
            }
        }

        internal static Color GetLiveRoomTitleBarBackground(UISettings systemColors)
        {
            return ThemeHelper.GetTitleBarBackgroundColor() ?? systemColors.GetColorValue(UIColorType.Background);
        }

        private static Color ApplyTitleBarColors(UISettings uISettings)
        {
            ApplicationViewTitleBar titleBar = ApplicationView.GetForCurrentView().TitleBar;
            var foreground = ThemeHelper.GetTitleBarButtonForeground(uISettings.GetColorValue(UIColorType.Foreground));
            var background = CoreApplication.GetCurrentView().IsMain
                ? ThemeHelper.GetTitleBarBackgroundColor() ?? Colors.Transparent
                : GetLiveRoomTitleBarBackground(uISettings);

            // 主窗口扩展标题栏、直播间窗口保留原生标题栏，两者都使用同一套主题色。
            titleBar.ForegroundColor = foreground;
            titleBar.InactiveForegroundColor = foreground;
            titleBar.ButtonForegroundColor = foreground;
            titleBar.ButtonInactiveForegroundColor = foreground;
            titleBar.ButtonBackgroundColor = background;
            titleBar.ButtonInactiveBackgroundColor = background;
            titleBar.BackgroundColor = background;
            titleBar.InactiveBackgroundColor = background;
            return background;
        }


        private void RootFrame_Navigated(object sender, NavigationEventArgs e)
        {
            SystemNavigationManager.GetForCurrentView().AppViewBackButtonVisibility = (sender as Frame).CanGoBack ?
                AppViewBackButtonVisibility.Visible : AppViewBackButtonVisibility.Collapsed;
        }

        /// <summary>
        /// 导航到特定页失败时调用
        /// </summary>
        ///<param name="sender">导航失败的框架</param>
        ///<param name="e">有关导航失败的详细信息</param>
        void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            throw new Exception("Failed to load Page " + e.SourcePageType.FullName);
        }

        /// <summary>
        /// 在将要挂起应用程序执行时调用。  在不知道应用程序
        /// 无需知道应用程序会被终止还是会恢复，
        /// 并让内存内容保持不变。
        /// </summary>
        /// <param name="sender">挂起的请求的源。</param>
        /// <param name="e">有关挂起请求的详细信息。</param>
        private void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            //TODO: 保存应用程序状态并停止任何后台活动
            deferral.Complete();
        }
    }
}
