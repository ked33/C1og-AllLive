using AllLive.UWP.Helper;
using AllLive.UWP.ViewModels;
using System;
using Windows.UI.Core;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace AllLive.UWP.Views
{
    public sealed partial class SyncPage : Page
    {
        readonly SyncVM syncVM;
        private readonly LanBiliCookieSync lanCookieSync = new LanBiliCookieSync();

        public SyncPage()
        {
            this.InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            syncVM = new SyncVM();
            syncVM.Dispatcher = this.Dispatcher;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            HookLanEvents();
            RefreshLanListenInfo();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            UnhookLanEvents();
            try
            {
                lanCookieSync.StopListening();
            }
            catch
            {
                // Ignore shutdown races.
            }
        }

        private void HookLanEvents()
        {
            lanCookieSync.StatusChanged -= OnLanStatusChanged;
            lanCookieSync.CookieReceived -= OnLanCookieReceived;
            lanCookieSync.StatusChanged += OnLanStatusChanged;
            lanCookieSync.CookieReceived += OnLanCookieReceived;
        }

        private void UnhookLanEvents()
        {
            lanCookieSync.StatusChanged -= OnLanStatusChanged;
            lanCookieSync.CookieReceived -= OnLanCookieReceived;
        }

        private void btnCreateRoom_Click(object sender, RoutedEventArgs e)
        {
            syncVM.ConnectSignalR("");
        }

        private async void btnJoinRoom_Click(object sender, RoutedEventArgs e)
        {
            ContentDialog dialog = ThemeHelper.CreateContentDialog();
            dialog.Title = "加入房间";
            TextBox textBox = new TextBox();
            textBox.PlaceholderText = "请输入房间号";
            dialog.Content = textBox;
            dialog.PrimaryButtonText = "加入";
            dialog.SecondaryButtonText = "取消";
            dialog.PrimaryButtonClick += (s, a) =>
            {
                a.Cancel = true;
                if (string.IsNullOrEmpty(textBox.Text) || textBox.Text.Length != 5)
                {
                    Utils.ShowMessageToast("请输入5位房间号");
                    return;
                }
                dialog.Hide();
                syncVM.ConnectSignalR(textBox.Text);
            };
            await dialog.ShowAsync();
        }

        private void btnQR_Click(object sender, RoutedEventArgs e)
        {
            ContentDialog dialog = ThemeHelper.CreateContentDialog();
            dialog.Title = "二维码";
            dialog.IsSecondaryButtonEnabled = false;
            dialog.PrimaryButtonText = "关闭";

            Image image = new Image()
            {
                Width = 260,
                Height = 260
            };
            var qrCode = new ZXing.BarcodeWriter
            {
                Format = ZXing.BarcodeFormat.QR_CODE,
                Options = new ZXing.Common.EncodingOptions
                {
                    Width = 260,
                    Height = 260,
                    Margin = 4,
                }
            };
            var qrCodeImage = qrCode.Write(syncVM.RoomID);
            image.Source = qrCodeImage;
            dialog.Content = image;
            dialog.PrimaryButtonClick += (s, a) =>
            {
                dialog.Hide();
            };
            _ = dialog.ShowAsync();
        }

        private void btnDisconnect_Click(object sender, RoutedEventArgs e)
        {
            syncVM.DisconnectSignalR();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            UnhookLanEvents();
            try
            {
                lanCookieSync.StopListening();
            }
            catch
            {
                // Ignore shutdown races.
            }
            syncVM.DisconnectSignalR();
            base.OnNavigatedFrom(e);
        }

        private async void btnSendFollow_Click(object sender, RoutedEventArgs e)
        {
            btnSendFollow.IsEnabled = false;
            try
            {
                await syncVM.SendFollowAsync();
            }
            finally
            {
                btnSendFollow.IsEnabled = true;
            }
        }

        private void btnSendHistory_Click(object sender, RoutedEventArgs e)
        {
            syncVM.SendHistory();
        }

        private void btnSendShieldWord_Click(object sender, RoutedEventArgs e)
        {
            syncVM.SendShieldWord();
        }

        private async void btnLanListen_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                txtLanStatus.Text = "正在启动本机局域网监听...";
                await lanCookieSync.StartReceiveAsync();
                RefreshLanListenInfo();
            }
            catch (Exception ex)
            {
                txtLanStatus.Text = "开启局域网监听失败（请检查系统网络/防火墙专用网络权限）：" + ex.Message;
            }
        }

        private void btnLanStop_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                lanCookieSync.StopListening();
            }
            catch
            {
                // Ignore stop races.
            }
            RefreshLanListenInfo();
        }

        private async void btnLanSend_Click(object sender, RoutedEventArgs e)
        {
            btnLanSend.IsEnabled = false;
            try
            {
                txtLanStatus.Text = "正在通过局域网直连发送（不会上传到任何公网服务器）...";
                await lanCookieSync.SendCookieAsync(txtLanTargetEndpoint.Text, txtLanPairCode.Text);
                txtLanStatus.Text = "局域网发送成功，对方已确认接收。";
            }
            catch (FormatException ex)
            {
                txtLanStatus.Text = ex.Message;
            }
            catch (InvalidOperationException ex)
            {
                txtLanStatus.Text = ex.Message;
            }
            catch (Exception ex)
            {
                txtLanStatus.Text = "局域网发送失败，请确认对方已开启本机接收且两台设备在同一局域网：" + ex.Message;
            }
            finally
            {
                btnLanSend.IsEnabled = true;
            }
        }

        private void OnLanStatusChanged(object sender, string message)
        {
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                txtLanStatus.Text = message;
                RefreshLanListenInfo();
            });
        }

        private void OnLanCookieReceived(object sender, string cookie)
        {
            _ = Dispatcher.RunAsync(CoreDispatcherPriority.Normal, async () =>
            {
                try
                {
                    // Never log cookie values. Apply locally, update BiliBili site adapter, then refresh profile.
                    BiliAccount.Instance.ApplyLoginState(cookie, BiliAccount.Instance.UserId, BiliAccount.Instance.UserName);
                    txtLanStatus.Text = "已应用局域网接收的 Cookie，正在获取哔哩哔哩账号信息...";
                    await BiliAccount.Instance.LoadUserInfo();
                    txtLanStatus.Text = BiliAccount.Instance.Logined
                        ? "局域网同步完成，本机哔哩哔哩登录状态已更新。"
                        : "Cookie 已写入，账号信息拉取未完成，可在设置页查看登录状态。";
                }
                catch (Exception ex)
                {
                    txtLanStatus.Text = "应用收到的 Cookie 时出错：" + ex.Message;
                }
            });
        }

        private void RefreshLanListenInfo()
        {
            if (txtLanListenInfo == null)
            {
                return;
            }
            if (lanCookieSync.IsListening)
            {
                txtLanListenInfo.Text = "本机局域网 IP：" + lanCookieSync.LocalAddressHint +
                    "\n端口：" + lanCookieSync.ListenPort +
                    "\n8 位配对码：" + lanCookieSync.PairCode;
            }
            else
            {
                txtLanListenInfo.Text = "未开启监听。接收方点击“开启本机接收”后，此处显示本机局域网地址、端口和配对码。";
            }
        }
    }
}
