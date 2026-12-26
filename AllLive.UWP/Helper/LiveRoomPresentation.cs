using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace AllLive.UWP.Helper
{
    // One per new view. The shell can make a window visible before its show
    // operation completes, or acknowledge the request while it is still hidden.
    internal sealed class LiveRoomPresentation : IDisposable
    {
        internal enum Result { Visible, Restored, Closed, Rejected, TimedOut }

        internal static readonly TimeSpan ShowTimeout = TimeSpan.FromSeconds(12);

        private readonly TaskCompletionSource<Result> completion =
            new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource requests = new CancellationTokenSource();
        private readonly Stopwatch clock;
        private long showStarted = -1;
        private long showCompleted = -1;
        private long firstVisible = -1;

        internal LiveRoomPresentation(Stopwatch clock)
        {
            this.clock = clock;
        }

        internal Task<Result> Completion => completion.Task;
        internal bool IsPending => !Completion.IsCompleted;
        internal long ShowStartMs => Interlocked.Read(ref showStarted);
        internal long ShowMs => Interlocked.Read(ref showCompleted);
        internal long VisibleMs => Interlocked.Read(ref firstVisible);
        internal string Method => ShowStartMs < 0 ? "none" : "standalone";
        internal string Error { get; private set; } = "none";

        internal void MarkVisible()
        {
            Interlocked.CompareExchange(ref firstVisible, clock?.ElapsedMilliseconds ?? 0, -1);
            if (ShowStartMs >= 0) completion.TrySetResult(Result.Visible);
        }

        internal void MarkClosed() => completion.TrySetResult(Result.Closed);
        internal void Expire() => completion.TrySetResult(Result.TimedOut);

        // Always issue the standalone request on the source UI thread, even if
        // Activate already raised VisibilityChanged. Never reopen a retired view.
        internal Task<Result> ShowStandaloneAsync(Func<CancellationToken, Task<bool>> request)
        {
            if (IsPending && Interlocked.CompareExchange(ref showStarted, clock?.ElapsedMilliseconds ?? 0, -1) == -1)
            {
                _ = ObserveShowAsync(request, restoring: false);
                if (VisibleMs >= 0) completion.TrySetResult(Result.Visible);
            }
            return Completion;
        }

        // An existing window can already be visible and never raise VisibilityChanged.
        // Bound only this attempt to bring it forward, leaving the player alive.
        internal static async Task<Result> RestoreStandaloneAsync(
            Func<CancellationToken, Task<bool>> request, TimeSpan timeout)
        {
            using (var restore = new LiveRoomPresentation(null))
            using (var deadline = new Timer(_ => restore.Expire(), null, timeout, Timeout.InfiniteTimeSpan))
            {
                _ = restore.ObserveShowAsync(request, restoring: true);
                return await restore.Completion.ConfigureAwait(false);
            }
        }

        // Observe late failures without blocking a window that is already visible.
        private async Task ObserveShowAsync(Func<CancellationToken, Task<bool>> request, bool restoring)
        {
            bool accepted;
            try
            {
                accepted = await request(requests.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Error = ex.GetType().Name;
                accepted = false;
            }
            Interlocked.Exchange(ref showCompleted, clock?.ElapsedMilliseconds ?? -1);
            if (!accepted) completion.TrySetResult(Result.Rejected);
            else if (restoring) completion.TrySetResult(Result.Restored);
        }

        public void Dispose()
        {
            MarkClosed();
            // A window already on screen owns its pending transition.
            if (Completion.Result != Result.Visible && Completion.Result != Result.Restored)
            {
                try { requests.Cancel(); } catch (AggregateException) { }
            }
            requests.Dispose();
        }
    }
}
