using System;
using System.Threading;
using System.Threading.Tasks;

namespace AllLive.Core
{
    internal sealed class DouyinCookieCache
    {
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private string anonymousCookie = "";
        private DateTimeOffset refreshAfter;

        internal async Task<string> ResolveAsync(string manualCookie, Func<CancellationToken, Task<string>> fetch,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(manualCookie)) return manualCookie;
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (DateTimeOffset.UtcNow < refreshAfter) return anonymousCookie;
                anonymousCookie = await fetch(token).ConfigureAwait(false) ?? "";
                // Share successful warmups for 30 minutes. Empty results get a short cooldown
                // so a favorites refresh cannot issue a warmup for every room.
                refreshAfter = DateTimeOffset.UtcNow.AddSeconds(anonymousCookie.Length > 0 ? 1800 : 60);
                return anonymousCookie;
            }
            finally { gate.Release(); }
        }
    }
}
