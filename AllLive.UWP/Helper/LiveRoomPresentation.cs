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
        internal enum Result { Visible, Closed, Rejected, TimedOut }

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
        internal string Method { get; private set; } = "none";
        internal string Error { get; private set; } = "none";

        internal void MarkVisible()
        {
            Interlocked.CompareExchange(ref firstVisible, clock?.ElapsedMilliseconds ?? -1, -1);
            completion.TrySetResult(Result.Visible);
        }

        internal void MarkClosed() => completion.TrySetResult(Result.Closed);
        internal void Expire() => completion.TrySetResult(Result.TimedOut);

        // Start on the new UI thread immediately after Activate. Observe even
        // late WinRT failures here so they cannot tear down a visible player.
        internal async Task<bool> SwitchAsync(Func<CancellationToken, Task> request)
        {
            if (!IsPending) return false;
            Method = "switch";
            Interlocked.Exchange(ref showStarted, clock?.ElapsedMilliseconds ?? -1);
            try
            {
                await request(requests.Token).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                Error = ex.GetType().Name;
                return false;
            }
            finally
            {
                Interlocked.Exchange(ref showCompleted, clock?.ElapsedMilliseconds ?? -1);
            }
        }

        // Resume on the original UI thread for the standalone API. A switch
        // that finished without making the view visible also gets one fallback,
        // but never issue a second request while the first is still in flight.
        internal async Task<Result> WaitAsync(Task<bool> switching, Task slow, Func<CancellationToken, Task<bool>> standalone)
        {
            if (switching != null)
            {
                await Task.WhenAny(Completion, switching);
                if (IsPending && await switching)
                    await Task.WhenAny(Completion, slow);
            }
            if (IsPending)
            {
                Method = switching == null ? "standalone" : "fallback";
                Interlocked.Exchange(ref showStarted, clock?.ElapsedMilliseconds ?? -1);
                Interlocked.Exchange(ref showCompleted, -1);
                _ = ShowStandaloneAsync(standalone);
            }
            return await Completion;
        }

        private async Task ShowStandaloneAsync(Func<CancellationToken, Task<bool>> request)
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
        }

        public void Dispose()
        {
            MarkClosed();
            // A window already on screen owns its pending transition.
            if (Completion.Result != Result.Visible)
            {
                try { requests.Cancel(); } catch (AggregateException) { }
            }
            requests.Dispose();
        }
    }
}
