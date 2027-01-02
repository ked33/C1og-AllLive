using AllLive.UWP.Helper;
using AllLive.UWP.Models;
using AllLive.UWP.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace AllLive.UWP.Views
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class FavoritePage : Page
    {
        readonly FavoriteVM favoriteVM;
        private DispatcherTimer autoRefreshTimer;
        private int autoRefreshMinutes;
        private bool isPageActive;
        private bool isUpdateFavoriteSubscribed;
        private bool isFavoriteLiveInfoSubscribed;
        public FavoritePage()
        {
            favoriteVM = new FavoriteVM();
            this.NavigationCacheMode = NavigationCacheMode.Enabled;
            this.InitializeComponent();
            if (LogHelper.Enabled && !App.FirstFrame.IsCompleted)
            {
                Loaded += OnStartupLoaded;
            }
        }

        private long pageFrameMs = -1;

        private void OnStartupLoaded(object sender, RoutedEventArgs args)
        {
            Loaded -= OnStartupLoaded;
            CompositionTarget.Rendered += OnStartupRendered;
            Unloaded += OnStartupUnloaded;
        }

        private void OnStartupUnloaded(object sender, RoutedEventArgs args) => StopStartupMeasurement();

        private void StopStartupMeasurement()
        {
            CompositionTarget.Rendered -= OnStartupRendered;
            Unloaded -= OnStartupUnloaded;
        }

        private void OnStartupRendered(object sender, RenderedEventArgs args)
        {
            if (!Window.Current.Visible || !IsLoaded) return;
            if (pageFrameMs < 0) pageFrameMs = App.StartupMilliseconds;

            // The page can be visible before SQLite returns. Count only a laid-out
            // container or an explicit empty/filtered state, never an empty loading grid.
            var first = FavoriteGrid.Items.Count == 0 ? null : FavoriteGrid.ContainerFromIndex(0) as FrameworkElement;
            var hasCard = first != null && first.IsLoaded && first.ActualWidth > 0 && first.ActualHeight > 0;
            if (!hasCard && !favoriteVM.IsEmpty && favoriteVM.Loading) return;
            if (!hasCard && favoriteVM.DisplayItems.Count != 0) return;

            StopStartupMeasurement();
            var result = hasCard ? "card" : !favoriteVM.IsEmpty ? "error"
                : favoriteVM.Items.Count == 0 ? "empty" : "filtered";
            var pageMs = pageFrameMs;
            var localFrameMs = App.StartupMilliseconds;
            var renderedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _ = Task.Run(() => LogHelper.LogDebug(
                $"[Startup] favoritesPageMs={pageMs} localFrameMs={localFrameMs} result={result} renderedUnixMs={renderedUnixMs}"));
        }

        private void MessageCenter_UpdateFavoriteEvent(object sender, EventArgs e)
        {
            if (!ShouldRunAutoRefresh())
            {
                return;
            }
            favoriteVM.RefreshLiveStatusOnly();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            isPageActive = true;
            SubscribeUpdateFavorite();
            SubscribeFavoriteLiveInfo();
            favoriteVM.HideOffline = SettingHelper.GetValue<bool>(SettingHelper.FAVORITE_HIDE_OFFLINE, false);

            if(favoriteVM.Items.Count==0)
            {
                favoriteVM.LoadData();
            }
            else
            {
                favoriteVM.RefreshLiveStatusOnly();
            }

            StartAutoRefreshTimer();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            isPageActive = false;
            UnsubscribeUpdateFavorite();
            UnsubscribeFavoriteLiveInfo();
            favoriteVM.CancelRefresh();
            // 无直播窗口需要后台刷新时停掉定时器，避免离开页面后空转
            if (!MessageCenter.HasActiveLiveRoomWindows)
            {
                autoRefreshTimer?.Stop();
            }
        }

        private void SubscribeUpdateFavorite()
        {
            if (isUpdateFavoriteSubscribed)
            {
                return;
            }
            MessageCenter.UpdateFavoriteEvent += MessageCenter_UpdateFavoriteEvent;
            isUpdateFavoriteSubscribed = true;
        }

        private void UnsubscribeUpdateFavorite()
        {
            if (!isUpdateFavoriteSubscribed)
            {
                return;
            }
            MessageCenter.UpdateFavoriteEvent -= MessageCenter_UpdateFavoriteEvent;
            isUpdateFavoriteSubscribed = false;
        }

        private void MessageCenter_FavoriteLiveInfoUpdatedEvent(object sender, FavoriteLiveInfo e)
        {
            if (!isPageActive)
            {
                return;
            }
            favoriteVM.ApplyFavoriteLiveInfo(e);
        }

        private void FavoriteSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            favoriteVM.SearchText = sender?.Text;
        }

        private void SubscribeFavoriteLiveInfo()
        {
            if (isFavoriteLiveInfoSubscribed)
            {
                return;
            }
            MessageCenter.FavoriteLiveInfoUpdatedEvent += MessageCenter_FavoriteLiveInfoUpdatedEvent;
            isFavoriteLiveInfoSubscribed = true;
        }

        private void UnsubscribeFavoriteLiveInfo()
        {
            if (!isFavoriteLiveInfoSubscribed)
            {
                return;
            }
            MessageCenter.FavoriteLiveInfoUpdatedEvent -= MessageCenter_FavoriteLiveInfoUpdatedEvent;
            isFavoriteLiveInfoSubscribed = false;
        }

        private void ls_ItemClick(object sender, ItemClickEventArgs e)
        {
            var item = e.ClickedItem as FavoriteItem;
            var site = MainVM.Sites.FirstOrDefault(x => x.Name == item.SiteName);
            MessageCenter.OpenLiveRoom(site.LiveSite, new Core.Models.LiveRoomItem()
            {
                RoomID = item.RoomID
            });
        }

        private void MenuFlyoutItem_Click(object sender, RoutedEventArgs e)
        {
            var item = (sender as MenuFlyoutItem).DataContext as FavoriteItem;
            favoriteVM.RemoveItem(item);
        }

        private async void MenuFlyoutItem_Sort_Click(object sender, RoutedEventArgs e)
        {
            var item = (sender as MenuFlyoutItem).DataContext as FavoriteItem;
            if (item == null)
            {
                return;
            }
            ContentDialog dialog = ThemeHelper.CreateContentDialog();
            dialog.Title = "排序";
            TextBox textBox = new TextBox();
            textBox.PlaceholderText = "请输入排序数字";
            textBox.Text = item.SortOrder.ToString();
            textBox.InputScope = new InputScope
            {
                Names = { new InputScopeName(InputScopeNameValue.Number) }
            };
            dialog.Content = textBox;
            dialog.PrimaryButtonText = "确定";
            dialog.SecondaryButtonText = "取消";
            dialog.PrimaryButtonClick += (s, a) =>
            {
                a.Cancel = true;
                if (!int.TryParse(textBox.Text, out int sortValue))
                {
                    Utils.ShowMessageToast("请输入有效数字");
                    return;
                }
                dialog.Hide();
                favoriteVM.UpdateSort(item, sortValue);
            };
            await dialog.ShowAsync();
        }

        private void StartAutoRefreshTimer()
        {
            autoRefreshMinutes = GetAutoRefreshMinutes();
            if (autoRefreshTimer == null)
            {
                autoRefreshTimer = new DispatcherTimer();
                autoRefreshTimer.Tick += AutoRefreshTimer_Tick;
            }
            autoRefreshTimer.Interval = TimeSpan.FromMinutes(autoRefreshMinutes);
            autoRefreshTimer.Start();
        }

        private void AutoRefreshTimer_Tick(object sender, object e)
        {
            var minutes = GetAutoRefreshMinutes();
            if (minutes != autoRefreshMinutes)
            {
                autoRefreshMinutes = minutes;
                autoRefreshTimer.Interval = TimeSpan.FromMinutes(autoRefreshMinutes);
            }
            if (!ShouldRunAutoRefresh())
            {
                // 页面不在前台且直播窗口已全部关闭：停掉自己，回到页面时会重新启动
                if (!isPageActive)
                {
                    autoRefreshTimer.Stop();
                }
                return;
            }
            if (favoriteVM.Loading || favoriteVM.LoaddingLiveStatus)
            {
                return;
            }
            favoriteVM.RefreshLiveStatusOnly();
        }

        private bool ShouldRunAutoRefresh()
        {
            return isPageActive || MessageCenter.HasActiveLiveRoomWindows;
        }

        private static int GetAutoRefreshMinutes()
        {
            var minutes = SettingHelper.GetValue<int>(SettingHelper.FAVORITE_AUTO_REFRESH_MINUTES, 5);
            if (minutes < 1)
            {
                minutes = 5;
            }
            return minutes;
        }
    }
}
