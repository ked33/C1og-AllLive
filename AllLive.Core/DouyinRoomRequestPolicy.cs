using AllLive.Core.Helper;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace AllLive.Core
{
    internal static class DouyinRoomRequestPolicy
    {
        internal static async Task<T> LoadAsync<T>(Func<Task<T>> load, CancellationToken token)
        {
            for (var attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try { return await load().ConfigureAwait(false); }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    CoreDebug.Log(() => $"[Douyin] 房间请求失败 attempt={attempt + 1} error={DescribeError(ex)}");
                    if (attempt != 0 || !IsTransient(ex)) throw;
                    await Task.Delay(750, token).ConfigureAwait(false);
                }
            }
        }

        // Explicit risk control and parsing failures are not transient transport errors.
        private static bool IsTransient(Exception ex) => ex is HttpRequestException || ex is TimeoutException || ex is OperationCanceledException;

        internal static string DescribeError(Exception error)
        {
            var chain = new List<string>();
            for (var current = error; current != null && chain.Count < 6; current = current.InnerException)
                chain.Add($"{current.GetType().Name}(0x{current.HResult:X8})");
            // Exception messages may contain signed URLs or credentials; log types/codes only.
            return string.Join(" -> ", chain);
        }
    }
}
