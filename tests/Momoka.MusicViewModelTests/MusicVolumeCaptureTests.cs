using Microsoft.UI.Xaml.Media;
using Momoka.Shell;

namespace Momoka.MusicViewModelTests
{
    internal static class MusicVolumeCaptureTests
    {
        internal static IEnumerable<(string Name, Func<Task> Run)> Cases()
        {
            yield return ("音乐悬停截图后恢复真实按钮命中，继续输入前保留归属守卫", RecoverAsync);
            yield return ("音乐截图前后外窗占用均拒绝移动指针", RejectForeignWindowAsync);
            yield return ("音乐截图失败保留原异常且不移动指针", CaptureFailureAsync);
            yield return ("音乐截图后移动失败或未命中按钮均拒绝后续输入", RejectPointerFailureAsync);
        }

        private static async Task RecoverAsync()
        {
            var fixture = new MusicVolumeCaptureBoundary();
            await fixture.CaptureAsync("volume-screen.png");
            Require(fixture.Captures == 1 && fixture.AllowedTooltip, "截图没有保留当前音量提示");
            Require(fixture.Events.SequenceEqual(["guard", "capture", "guard", "move", "hit", "guard"]),
                "截图后未按归属、移动、命中和再次归属的顺序恢复");
            Require(fixture.Pointer == fixture.Target, "截图挪开的指针没有恢复到按钮中心");
        }

        private static async Task RejectForeignWindowAsync()
        {
            foreach (var afterCapture in new[] { false, true })
            {
                var fixture = new MusicVolumeCaptureBoundary { ForegroundOwned = afterCapture, ForeignAfterCapture = afterCapture };
                await RejectAsync(fixture, "foreign window");
                Require(fixture.Moves == 0 && fixture.Captures == (afterCapture ? 1 : 0),
                    "外窗占用以后仍移动指针或执行截图");
            }
            var afterMove = new MusicVolumeCaptureBoundary { ForeignAfterMove = true };
            await RejectAsync(afterMove, "foreign window");
            Require(afterMove.Moves == 1 && afterMove.Events.Last() == "guard", "移动期间归属改变仍完成恢复");
        }

        private static async Task CaptureFailureAsync()
        {
            var failure = new IOException("capture failed");
            var fixture = new MusicVolumeCaptureBoundary { CaptureFailure = failure };
            try { await fixture.CaptureAsync("volume-screen.png"); }
            catch (IOException error) when (ReferenceEquals(error, failure))
            {
                Require(fixture.Moves == 0, "截图失败后仍移动指针");
                return;
            }
            throw new InvalidOperationException("截图原异常未保留");
        }

        private static async Task RejectPointerFailureAsync()
        {
            var failedMove = new MusicVolumeCaptureBoundary { MoveSucceeds = false };
            await RejectAsync(failedMove, "音量截图后恢复悬停指针失败");
            Require(failedMove.Moves == 1 && !failedMove.Events.Contains("hit"), "移动失败仍继续检查或输入");
            var missed = new MusicVolumeCaptureBoundary { MoveHitsTarget = false };
            await RejectAsync(missed, "pointer did not reach button");
            Require(missed.Moves == 1 && missed.Events.Last() == "hit", "按钮未命中仍完成恢复");
        }

        private static async Task RejectAsync(MusicVolumeCaptureBoundary fixture, string message)
        {
            try { await fixture.CaptureAsync("volume-screen.png"); }
            catch (InvalidOperationException error) when (error.Message == message) { return; }
            throw new InvalidOperationException("截图恢复错误地接受了失败条件：" + message);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    internal sealed partial class MusicVolumeCaptureBoundary
    {
        private readonly MusicVolumeCaptureRoot _root = new();
        internal (int X, int Y) Target { get; } = (350, 420);
        internal (int X, int Y) Pointer { get; set; } = (350, 420);
        internal object Tooltip => _root.XamlRoot.Tooltip;
        internal List<string> Events { get; } = [];
        internal bool ForegroundOwned { get; set; } = true;
        internal bool ForeignAfterCapture { get; set; }
        internal bool ForeignAfterMove { get; set; }
        internal bool MoveSucceeds { get; set; } = true;
        internal bool MoveHitsTarget { get; set; } = true;
        internal Exception? CaptureFailure { get; init; }
        internal bool AllowedTooltip { get; private set; }
        internal int Captures { get; private set; }
        internal int Moves { get; private set; }

        internal MusicVolumeCaptureBoundary() => MusicVolumeCaptureNative.Current = this;

        internal Task CaptureAsync(string name) => MusicVolumeCapture.SaveVolumeScreenAsync(
            name,
            () => Tooltip,
            () => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot).Cast<object>(),
            popup => ((MusicVolumeCapturePopup)popup).Child,
            Target,
            Guard,
            (label, popups) => SaveProbeScreenAsync(label, popups.Cast<MusicVolumeCapturePopup>().ToArray()),
            Move,
            PointerAtButton,
            ready => UntilAsync(ready));

        private Task SaveProbeScreenAsync(string name, params MusicVolumeCapturePopup[] popups)
        {
            Events.Add("capture");
            Captures++;
            AllowedTooltip = popups.Length == 1 && ReferenceEquals(popups[0].Child, Tooltip);
            Pointer = (0, 0);
            if (ForeignAfterCapture) ForegroundOwned = false;
            return CaptureFailure is { } error ? Task.FromException(error) : Task.CompletedTask;
        }

        private void Guard()
        {
            Events.Add("guard");
            Require(ForegroundOwned, "foreign window");
        }

        internal bool Move(int x, int y)
        {
            Events.Add("move");
            Moves++;
            if (MoveSucceeds && MoveHitsTarget) Pointer = (x, y);
            if (ForeignAfterMove) ForegroundOwned = false;
            return MoveSucceeds;
        }

        private bool PointerAtButton()
        {
            Events.Add("hit");
            return Pointer == Target;
        }

        private static Task UntilAsync(Func<bool> ready)
        {
            Require(ready(), "pointer did not reach button");
            return Task.CompletedTask;
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    internal static class MusicVolumeCaptureNative
    {
        internal static MusicVolumeCaptureBoundary Current { get; set; } = null!;
        internal static bool MovePointerTo(int x, int y) => Current.Move(x, y);
    }

    internal sealed class MusicVolumeCaptureRoot
    {
        internal MusicVolumeCaptureXamlRoot XamlRoot { get; } = new();
    }

    internal sealed class MusicVolumeCaptureXamlRoot
    {
        internal object Tooltip { get; } = new();
    }

    internal sealed record MusicVolumeCapturePopup(object Child);
}

namespace Microsoft.UI.Xaml.Media
{
    internal static class VisualTreeHelper
    {
        internal static Momoka.MusicViewModelTests.MusicVolumeCapturePopup[] GetOpenPopupsForXamlRoot(
            Momoka.MusicViewModelTests.MusicVolumeCaptureXamlRoot root) =>
            [new(root.Tooltip), new(new object())];
    }
}
