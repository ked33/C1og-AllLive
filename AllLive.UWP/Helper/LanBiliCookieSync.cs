using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Networking;
using Windows.Networking.Connectivity;
using Windows.Networking.Sockets;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;
using Windows.Storage.Streams;

namespace AllLive.UWP.Helper
{
    /// <summary>
    /// Direct LAN-only transfer for the local Bilibili cookie.
    /// Never uses SignalR or any remote relay: targets must be literal private/link-local/loopback IPv4 addresses.
    /// Payload is encrypted and authenticated with PBKDF2-SHA256 (20000 iterations) + AES-256-CBC + HMAC-SHA256
    /// keyed by an 8-character one-time pairing code, and the listener closes after success, timeout or repeated failures.
    /// </summary>
    internal sealed class LanBiliCookieSync : IDisposable
    {
        private const string ProtocolVersion = "AllLive-LanBiliCookie-v1";
        private static readonly TimeSpan ListenerLifetime = TimeSpan.FromSeconds(300);
        private static readonly TimeSpan NetworkTimeout = TimeSpan.FromSeconds(20);
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private readonly object stateLock = new object();
        private StreamSocketListener listener;
        private Timer lifetimeTimer;
        private string currentPairCode = "";
        private int failedAttempts;
        private bool disposed;

        public bool IsListening { get; private set; }
        public string LocalAddressHint { get; private set; } = "";
        public string ListenPort { get; private set; } = "";
        public string PairCode { get; private set; } = "";

        public event EventHandler<string> StatusChanged;
        public event EventHandler<string> CookieReceived;

        public async Task StartReceiveAsync()
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                ThrowIfDisposed();
                StopListeningCore();
                var pairCode = GeneratePairCode();
                var newListener = new StreamSocketListener();
                newListener.ConnectionReceived += OnConnectionReceived;
                try
                {
                    await newListener.BindServiceNameAsync("0");
                }
                catch
                {
                    newListener.ConnectionReceived -= OnConnectionReceived;
                    newListener.Dispose();
                    throw;
                }

                lock (stateLock)
                {
                    listener = newListener;
                    currentPairCode = pairCode;
                    PairCode = pairCode;
                    failedAttempts = 0;
                    ListenPort = newListener.Information.LocalPort;
                    LocalAddressHint = FindLocalLanAddresses();
                    IsListening = true;
                    lifetimeTimer = new Timer(OnLifetimeElapsed, null, ListenerLifetime, Timeout.InfiniteTimeSpan);
                }
                RaiseStatus("正在监听局域网连接（5 分钟内有效）。请将上方地址与配对码告知发送方。");
            }
            finally
            {
                gate.Release();
            }
        }

        public void StopListening()
        {
            gate.Wait();
            try
            {
                StopListeningCore();
                RaiseStatus("已停止局域网接收。");
            }
            finally
            {
                gate.Release();
            }
        }

        public async Task SendCookieAsync(string endpointText, string pairCodeText)
        {
            ThrowIfDisposed();
            string host;
            int port;
            if (!LanSyncPolicy.TryParseLanEndpoint(endpointText, out host, out port))
            {
                throw new FormatException("对方地址无效。仅支持局域网私网 IPv4 的 IP:端口（例如 192.168.1.8:43127），不接受域名或公网地址。");
            }
            if (!LanSyncPolicy.IsValidPairCode(pairCodeText))
            {
                throw new FormatException("配对码格式无效。请输入接收方显示的 8 位配对码。");
            }

            var cookie = (BiliAccount.Instance.Cookie ?? string.Empty).Trim();
            if (cookie.Length == 0)
            {
                throw new InvalidOperationException("本机尚未登录哔哩哔哩，没有可发送的 Cookie。");
            }
            if (cookie.Length > 16384 || cookie.IndexOf('=') < 0)
            {
                throw new InvalidOperationException("本机哔哩哔哩 Cookie 格式异常。");
            }

            var pairCode = LanSyncPolicy.NormalizePairCode(pairCodeText);
            var salt = CryptographicBuffer.GenerateRandom(16);
            var iv = CryptographicBuffer.GenerateRandom(16);
            IBuffer encKey;
            IBuffer macKey;
            DeriveKeys(pairCode, salt, out encKey, out macKey);

            var plainBuffer = CryptographicBuffer.ConvertStringToBinary(cookie, BinaryStringEncoding.Utf8);
            var aesKey = SymmetricKeyAlgorithmProvider.OpenAlgorithm(SymmetricAlgorithmNames.AesCbcPkcs7).CreateSymmetricKey(encKey);
            var cipher = CryptographicEngine.Encrypt(aesKey, plainBuffer, iv);

            var saltText = CryptographicBuffer.EncodeToBase64String(salt);
            var ivText = CryptographicBuffer.EncodeToBase64String(iv);
            var dataText = CryptographicBuffer.EncodeToBase64String(cipher);
            var macText = ComputeMac(macKey, saltText, ivText, dataText);
            var json = JsonConvert.SerializeObject(new
            {
                v = 1,
                salt = saltText,
                iv = ivText,
                data = dataText,
                mac = macText
            });
            var frame = CryptographicBuffer.ConvertStringToBinary(json, BinaryStringEncoding.Utf8);
            if (frame.Length > (uint)LanSyncPolicy.MaxFrameBytes)
            {
                throw new InvalidOperationException("Cookie 数据超出局域网同步大小限制。");
            }

            using (var socket = new StreamSocket())
            {
                var connectTask = Task.Run(async () => await socket.ConnectAsync(new HostName(host), port.ToString(), SocketProtectionLevel.PlainSocket));
                await RunWithTimeoutAsync(connectTask, NetworkTimeout).ConfigureAwait(false);

                using (var writer = new DataWriter(socket.OutputStream))
                using (var reader = new DataReader(socket.InputStream))
                {
                    writer.WriteUInt32((uint)frame.Length);
                    writer.WriteBuffer(frame);
                    await writer.StoreAsync();
                    await writer.FlushAsync();

                    string response = await ReadTextFrameAsync(reader).ConfigureAwait(false);
                    if (response != "OK")
                    {
                        throw new InvalidOperationException("对方未确认接收，请检查配对码是否正确。");
                    }
                }
            }
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }
            disposed = true;
            gate.Wait();
            try
            {
                StopListeningCore();
            }
            finally
            {
                gate.Release();
            }
            gate.Dispose();
        }

        private void OnLifetimeElapsed(object state)
        {
            try
            {
                StopListening();
            }
            catch
            {
                // Disposal or shutdown race; nothing else to do.
            }
        }

        private void StopListeningCore()
        {
            StreamSocketListener oldListener;
            Timer oldTimer;
            lock (stateLock)
            {
                oldListener = listener;
                oldTimer = lifetimeTimer;
                listener = null;
                lifetimeTimer = null;
                IsListening = false;
                currentPairCode = "";
                PairCode = "";
            }

            if (oldTimer != null)
            {
                oldTimer.Dispose();
            }
            if (oldListener != null)
            {
                oldListener.ConnectionReceived -= OnConnectionReceived;
                try
                {
                    oldListener.Dispose();
                }
                catch
                {
                    // Already disposed by platform.
                }
            }
        }

        private void OnConnectionReceived(StreamSocketListener sender, StreamSocketListenerConnectionReceivedEventArgs args)
        {
            string pairCode;
            lock (stateLock)
            {
                if (!IsListening || !ReferenceEquals(sender, listener))
                {
                    args.Socket.Dispose();
                    return;
                }
                pairCode = currentPairCode;
            }

            string remoteAddress = "";
            try
            {
                remoteAddress = args.Socket.Information.RemoteAddress.CanonicalName;
            }
            catch
            {
                args.Socket.Dispose();
                return;
            }

            if (!LanSyncPolicy.IsLanIPv4(remoteAddress))
            {
                args.Socket.Dispose();
                RaiseStatus("已拒绝来自非局域网地址的连接。");
                return;
            }

            _ = HandleIncomingAsync(sender, args.Socket, pairCode);
        }

        private async Task HandleIncomingAsync(StreamSocketListener sourceListener, StreamSocket socket, string pairCode)
        {
            bool receivedOk = false;
            string failureMessage = "连接未完成，未修改本机 Cookie。";
            try
            {
                using (socket)
                {
                    string remoteAddress = socket.Information.RemoteAddress.CanonicalName;
                    if (!LanSyncPolicy.IsLanIPv4(remoteAddress))
                    {
                        return;
                    }

                    using (var reader = new DataReader(socket.InputStream))
                    using (var writer = new DataWriter(socket.OutputStream))
                    {
                        JObject request = await ReadEncryptedFrameAsync(reader).ConfigureAwait(false);
                        string decrypted = DecryptPayload(request, pairCode);
                        if (string.IsNullOrWhiteSpace(decrypted))
                        {
                            RegisterFailure();
                            failureMessage = "配对码校验失败（可能是输错配对码或有人尝试连接）。";
                            try
                            {
                                await WriteTextFrameAsync(writer, "ERR").ConfigureAwait(false);
                            }
                            catch
                            {
                                // Peer may already have disconnected.
                            }
                            return;
                        }

                        JObject body = JObject.Parse(decrypted);
                        var cookie = body.Value<string>("cookie") ?? string.Empty;
                        cookie = cookie.Trim();
                        if (cookie.Length == 0 || cookie.Length > 16384 || cookie.IndexOf('=') < 0)
                        {
                            RegisterFailure();
                            failureMessage = "收到的 Cookie 数据无效。";
                            return;
                        }

                        // Signal to sender first, then apply locally on the UI thread via event.
                        try
                        {
                            await WriteTextFrameAsync(writer, "OK").ConfigureAwait(false);
                            await writer.FlushAsync();
                        }
                        catch
                        {
                            // Applying locally is still safe even if acknowledgement fails.
                        }

                        receivedOk = true;
                        var handlers = CookieReceived;
                        if (handlers != null)
                        {
                            handlers(this, cookie);
                        }
                    }
                }
            }
            catch (TimeoutException)
            {
                failureMessage = "局域网连接超时，未修改本机 Cookie。";
            }
            catch (Exception)
            {
                // Never log exception payloads here; cryptographic decode errors must not leak cookie material.
                RegisterFailure();
                failureMessage = "局域网数据包解析或解密失败，未修改本机 Cookie。";
            }
            finally
            {
                if (receivedOk)
                {
                    try
                    {
                        await gate.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            bool stillCurrent;
                            lock (stateLock)
                            {
                                stillCurrent = ReferenceEquals(sourceListener, listener);
                            }
                            if (stillCurrent)
                            {
                                StopListeningCore();
                                RaiseStatus("已通过局域网接收并应用哔哩哔哩 Cookie，监听已自动关闭。");
                            }
                        }
                        finally
                        {
                            gate.Release();
                        }
                    }
                    catch
                    {
                        // Disposed during shutdown.
                    }
                }
                else
                {
                    RaiseStatus(failureMessage);
                }
            }
        }

        private void RegisterFailure()
        {
            bool exceeded;
            lock (stateLock)
            {
                failedAttempts++;
                exceeded = failedAttempts >= LanSyncPolicy.MaxFailedAttempts;
            }
            if (exceeded)
            {
                try
                {
                    StopListening();
                }
                catch
                {
                    // Ignore shutdown races.
                }
            }
        }

        private static string DecryptPayload(JObject request, string pairCode)
        {
            if (request == null)
            {
                return null;
            }
            var saltText = request.Value<string>("salt");
            var ivText = request.Value<string>("iv");
            var dataText = request.Value<string>("data");
            var macText = request.Value<string>("mac");
            if (string.IsNullOrEmpty(saltText) || string.IsNullOrEmpty(ivText) || string.IsNullOrEmpty(dataText) || string.IsNullOrEmpty(macText))
            {
                return null;
            }

            IBuffer salt;
            IBuffer iv;
            IBuffer cipher;
            IBuffer expectedMac;
            try
            {
                salt = CryptographicBuffer.DecodeFromBase64String(saltText);
                iv = CryptographicBuffer.DecodeFromBase64String(ivText);
                cipher = CryptographicBuffer.DecodeFromBase64String(dataText);
                expectedMac = CryptographicBuffer.DecodeFromBase64String(macText);
            }
            catch
            {
                return null;
            }

            if (salt.Length != 16 || iv.Length != 16 || cipher.Length == 0 || cipher.Length > (uint)LanSyncPolicy.MaxFrameBytes || expectedMac.Length != 32)
            {
                return null;
            }

            IBuffer encKey;
            IBuffer macKey;
            DeriveKeys(pairCode, salt, out encKey, out macKey);

            var actualMacBuffer = ComputeMac(macKey, saltText, ivText, dataText);
            var actualMac = CryptographicBuffer.DecodeFromBase64String(actualMacBuffer);
            if (!CryptographicBuffer.Compare(expectedMac, actualMac))
            {
                return null;
            }

            try
            {
                var aesKey = SymmetricKeyAlgorithmProvider.OpenAlgorithm(SymmetricAlgorithmNames.AesCbcPkcs7).CreateSymmetricKey(encKey);
                var plain = CryptographicEngine.Decrypt(aesKey, cipher, iv);
                return CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, plain);
            }
            catch
            {
                return null;
            }
        }

        private static void DeriveKeys(string pairCode, IBuffer salt, out IBuffer encKey, out IBuffer macKey)
        {
            var secret = CryptographicBuffer.ConvertStringToBinary(pairCode, BinaryStringEncoding.Utf8);
            var provider = KeyDerivationAlgorithmProvider.OpenAlgorithm(KeyDerivationAlgorithmNames.Pbkdf2Sha256);
            var baseKey = provider.CreateKey(secret);
            var parameters = KeyDerivationParameters.BuildForPbkdf2(salt, LanSyncPolicy.Pbkdf2Iterations);
            var material = CryptographicEngine.DeriveKeyMaterial(baseKey, parameters, 64);
            var reader = DataReader.FromBuffer(material);
            encKey = reader.ReadBuffer(32);
            macKey = reader.ReadBuffer(32);
        }

        private static string ComputeMac(IBuffer macKey, string saltText, string ivText, string dataText)
        {
            var algorithm = MacAlgorithmProvider.OpenAlgorithm(MacAlgorithmNames.HmacSha256);
            var key = algorithm.CreateKey(macKey);
            var input = CryptographicBuffer.ConvertStringToBinary(
                ProtocolVersion + ":" + saltText + ":" + ivText + ":" + dataText, BinaryStringEncoding.Utf8);
            var mac = CryptographicEngine.Sign(key, input);
            return CryptographicBuffer.EncodeToBase64String(mac);
        }

        private static async Task<string> ReadTextFrameAsync(DataReader reader)
        {
            if (!await LoadWithTimeoutAsync(reader, 4).ConfigureAwait(false))
            {
                throw new TimeoutException("读取局域网响应超时。");
            }
            var length = reader.ReadUInt32();
            if (length < 1 || length > 1024)
            {
                throw new FormatException("局域网响应长度无效。");
            }
            if (!await LoadWithTimeoutAsync(reader, length).ConfigureAwait(false))
            {
                throw new TimeoutException("读取局域网响应不完整。");
            }
            var buffer = reader.ReadBuffer(length);
            return CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, buffer);
        }

        private static async Task<JObject> ReadEncryptedFrameAsync(DataReader reader)
        {
            if (!await LoadWithTimeoutAsync(reader, 4).ConfigureAwait(false))
            {
                throw new TimeoutException("局域网连接建立后未收到数据。");
            }
            var length = reader.ReadUInt32();
            if (length < 32 || length > (uint)LanSyncPolicy.MaxFrameBytes)
            {
                throw new FormatException("局域网数据帧长度超限。");
            }
            if (!await LoadWithTimeoutAsync(reader, length).ConfigureAwait(false))
            {
                throw new TimeoutException("局域网数据帧读取不完整。");
            }
            var buffer = reader.ReadBuffer(length);
            var json = CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, buffer);
            return JObject.Parse(json);
        }

        private static async Task WriteTextFrameAsync(DataWriter writer, string text)
        {
            var buffer = CryptographicBuffer.ConvertStringToBinary(text, BinaryStringEncoding.Utf8);
            writer.WriteUInt32((uint)buffer.Length);
            writer.WriteBuffer(buffer);
            await writer.StoreAsync();
            await writer.FlushAsync();
        }

        private static async Task<bool> LoadWithTimeoutAsync(DataReader reader, uint count)
        {
            uint totalRead = 0;
            while (totalRead < count)
            {
                var remaining = count - totalRead;
                var loadTask = Task.Run(async () => await reader.LoadAsync(remaining));
                var completed = await Task.WhenAny(loadTask, Task.Delay(NetworkTimeout)).ConfigureAwait(false);
                if (!ReferenceEquals(completed, loadTask))
                {
                    ObserveFault(loadTask);
                    return false;
                }
                var read = await loadTask.ConfigureAwait(false);
                if (read == 0)
                {
                    return false;
                }
                totalRead += read;
            }
            return true;
        }

        private static async Task RunWithTimeoutAsync(Task operation, TimeSpan timeout)
        {
            var completed = await Task.WhenAny(operation, Task.Delay(timeout)).ConfigureAwait(false);
            if (!ReferenceEquals(completed, operation))
            {
                ObserveFault(operation);
                throw new TimeoutException("连接对方超时，请确认两台设备处于同一局域网。");
            }
            await operation.ConfigureAwait(false);
        }

        private static void ObserveFault(Task task)
        {
            task.ContinueWith(t2 => { _ = t2.Exception; }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        private static string GeneratePairCode()
        {
            var random = CryptographicBuffer.GenerateRandom(8);
            var reader = DataReader.FromBuffer(random);
            var bytes = new byte[8];
            reader.ReadBytes(bytes);
            var chars = new char[8];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = LanSyncPolicy.PairCodeAlphabet[bytes[i] & 0x1F];
            }
            return new string(chars);
        }

        private static string FindLocalLanAddresses()
        {
            var addresses = new List<string>();
            try
            {
                var hostNames = NetworkInformation.GetHostNames();
                foreach (var hostName in hostNames)
                {
                    if (hostName.Type != HostNameType.Ipv4)
                    {
                        continue;
                    }
                    var ip = hostName.CanonicalName;
                    if (LanSyncPolicy.IsLanIPv4(ip) && !ip.StartsWith("127.", StringComparison.Ordinal) && !addresses.Contains(ip))
                    {
                        addresses.Add(ip);
                    }
                }
            }
            catch
            {
                // Fall back to loopback hint below.
            }
            if (addresses.Count == 0)
            {
                addresses.Add("127.0.0.1");
            }
            return string.Join(" 或 ", addresses);
        }

        private void RaiseStatus(string message)
        {
            var handler = StatusChanged;
            if (handler != null)
            {
                handler(this, message);
            }
        }

        private void ThrowIfDisposed()
        {
            if (disposed)
            {
                throw new ObjectDisposedException(nameof(LanBiliCookieSync));
            }
        }
    }
}
