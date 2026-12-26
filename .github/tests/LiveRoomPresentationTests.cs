using AllLive.UWP.Helper;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Result = AllLive.UWP.Helper.LiveRoomPresentation.Result;

namespace AllLive.Tests
{
    public static class LiveRoomPresentationTests
    {
        public static async Task<string> RunAsync()
        {
            var requests = 0;
            Task<bool> Standalone(CancellationToken token)
            {
                requests++;
                return Task.FromResult(true);
            }

            // Activate can signal visibility early. It must not bypass the
            // standalone request or allow the caller to navigate prematurely.
            using (var view = new LiveRoomPresentation(null))
            {
                view.MarkVisible();
                Assert(view.IsPending, "Visibility bypassed standalone presentation.");
                await CheckAsync(view.ShowStandaloneAsync(Standalone), Result.Visible);
                Assert(requests == 1 && view.Method == "standalone", "Missing standalone request.");
            }

            using (var view = new LiveRoomPresentation(null))
            {
                var opening = view.ShowStandaloneAsync(Standalone);
                Assert(view.IsPending, "Acknowledgement counted as visibility.");
                Assert(view.ShowStandaloneAsync(Standalone) == opening && requests == 2, "Duplicate presentation.");
                view.MarkVisible();
                await CheckAsync(opening, Result.Visible);
            }

            // A visible view can start navigation before the OS callback returns.
            using (var view = new LiveRoomPresentation(Stopwatch.StartNew()))
            {
                var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var opening = view.ShowStandaloneAsync(token => pending.Task);
                view.MarkVisible();
                view.Expire();
                await CheckAsync(opening, Result.Visible);
                Assert(view.VisibleMs >= 0 && view.ShowMs == -1, "Window waited for the OS callback.");
                pending.SetException(new InvalidOperationException());
                await CheckAsync(view.Completion, Result.Visible);
            }

            using (var view = new LiveRoomPresentation(null))
            {
                view.MarkVisible();
                await CheckAsync(view.ShowStandaloneAsync(token => Task.FromResult(false)), Result.Rejected);
            }

            using (var view = new LiveRoomPresentation(null))
            {
                await CheckAsync(view.ShowStandaloneAsync(token => throw new InvalidOperationException()), Result.Rejected);
            }

            using (var view = new LiveRoomPresentation(null))
            {
                view.MarkVisible();
                view.MarkClosed();
                await CheckAsync(view.ShowStandaloneAsync(Standalone), Result.Closed);
                Assert(requests == 2, "A closed view was presented again.");
            }

            using (var view = new LiveRoomPresentation(null))
            {
                view.Expire();
                await CheckAsync(view.ShowStandaloneAsync(Standalone), Result.TimedOut);
                Assert(requests == 2, "A timed-out view was presented again.");
            }

            using (var view = new LiveRoomPresentation(null))
            {
                var opening = view.ShowStandaloneAsync(Standalone);
                view.MarkClosed();
                view.MarkVisible();
                await CheckAsync(opening, Result.Closed);
            }

            CancellationToken showToken = default(CancellationToken);
            using (var view = new LiveRoomPresentation(null))
            {
                var opening = view.ShowStandaloneAsync(async token =>
                {
                    showToken = token;
                    await Task.Delay(Timeout.Infinite, token);
                    return true;
                });
                view.Expire();
                view.MarkVisible();
                await CheckAsync(opening, Result.TimedOut);
            }
            Assert(showToken.IsCancellationRequested, "Timeout left a request alive.");

            // Restore has no fresh visibility event. The shell may ignore cancellation.
            var late = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken restoreToken = default(CancellationToken);
            var restore = LiveRoomPresentation.RestoreStandaloneAsync(token =>
            {
                restoreToken = token;
                return late.Task;
            }, TimeSpan.FromMilliseconds(50));
            await CheckAsync(restore, Result.TimedOut);
            Assert(restoreToken.IsCancellationRequested, "Stalled restore was not canceled.");
            late.SetResult(true);
            await CheckAsync(restore, Result.TimedOut);
            await CheckAsync(LiveRoomPresentation.RestoreStandaloneAsync(token => Task.FromResult(false),
                LiveRoomPresentation.ShowTimeout), Result.Rejected);
            await CheckAsync(LiveRoomPresentation.RestoreStandaloneAsync(Standalone,
                LiveRoomPresentation.ShowTimeout), Result.Restored);
            return "PASS: standalone room presentation, visibility order, duplicate requests, rejection, close, timeout and restore.";
        }

        private static async Task CheckAsync(Task<Result> opening, Result expected)
        {
            Assert(await Task.WhenAny(opening, Task.Delay(3000)) == opening, "Opening did not finish.");
            Assert(await opening == expected, "Wrong presentation result: " + expected);
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
