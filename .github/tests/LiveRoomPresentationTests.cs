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
            var fallbacks = 0;
            var beforeThreshold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<bool> Standalone(CancellationToken token)
            {
                fallbacks++;
                return Task.FromResult(true);
            }

            // Visibility can precede the WinRT completion by several seconds.
            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var view = new LiveRoomPresentation(Stopwatch.StartNew()))
            {
                var switching = view.SwitchAsync(token => pending.Task);
                var opening = view.WaitAsync(switching, Task.CompletedTask, Standalone);
                Assert(fallbacks == 0, "Slow switch launched a parallel request.");
                view.MarkVisible();
                view.Expire();
                await CheckAsync(opening, Result.Visible);
                Assert(view.VisibleMs >= 0 && view.ShowMs == -1, "Window waited for the switch callback.");
                pending.SetException(new InvalidOperationException());
                Assert(!await switching && fallbacks == 0, "Late failure launched another show.");
                await CheckAsync(view.Completion, Result.Visible);
            }

            using (var view = new LiveRoomPresentation(null))
            {
                var opening = view.WaitAsync(view.SwitchAsync(token => Task.CompletedTask), beforeThreshold.Task, Standalone);
                Assert(view.IsPending && fallbacks == 0, "Acknowledgement counted as visibility.");
                view.MarkVisible();
                await CheckAsync(opening, Result.Visible);
            }

            using (var view = new LiveRoomPresentation(null))
            {
                var failed = view.SwitchAsync(token => throw new InvalidOperationException());
                var opening = view.WaitAsync(failed, beforeThreshold.Task, Standalone);
                Assert(fallbacks == 1 && view.IsPending, "Failed switch did not fall back once.");
                view.MarkVisible();
                await CheckAsync(opening, Result.Visible);
            }

            using (var view = new LiveRoomPresentation(null))
            {
                var opening = view.WaitAsync(view.SwitchAsync(token => Task.CompletedTask), Task.CompletedTask, Standalone);
                Assert(fallbacks == 2 && view.IsPending, "Acknowledged but hidden view did not get a fallback.");
                view.MarkVisible();
                await CheckAsync(opening, Result.Visible);
            }

            using (var view = new LiveRoomPresentation(null))
            {
                var opening = view.WaitAsync(null, beforeThreshold.Task, token => Task.FromResult(false));
                await CheckAsync(opening, Result.Rejected);
            }

            using (var view = new LiveRoomPresentation(null))
            {
                var opening = view.WaitAsync(null, beforeThreshold.Task, token => Task.Delay(Timeout.Infinite, token)
                    .ContinueWith(t => false, TaskScheduler.Default));
                view.MarkClosed();
                view.MarkVisible();
                await CheckAsync(opening, Result.Closed);
            }

            CancellationToken showToken = default(CancellationToken);
            using (var view = new LiveRoomPresentation(null))
            {
                var switching = view.SwitchAsync(token =>
                {
                    showToken = token;
                    return Task.Delay(Timeout.Infinite, token);
                });
                var opening = view.WaitAsync(switching, Task.CompletedTask, Standalone);
                view.Expire();
                view.MarkVisible();
                await CheckAsync(opening, Result.TimedOut);
            }
            Assert(showToken.IsCancellationRequested && fallbacks == 2, "Timeout left a request alive or showed twice.");
            return "PASS: live room window visibility, late completion, fallback, rejection, close and timeout.";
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
