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
            yield return ("用户在音乐截图时接管指针也不能抢回或继续发送滚轮", RejectTakeoverAsync);
            yield return ("音乐截图失败保留原异常且不移动指针", CaptureFailureAsync);
            yield return ("音乐截图后未命中按钮或命中后失焦均拒绝后续输入", RejectPointerFailureAsync);
            yield return ("音量提示延后注册时只在对应弹层就绪后截图", WaitForTooltipAsync);
            yield return ("缺失当前音量提示不能用其他弹层代替", RejectMissingTooltipAsync);
            yield return ("截图中音量提示消失不能算有百分比画面", RejectDismissedTooltipAsync);
            yield return ("音量按钮只在前台且指针命中时发送一次点击，发送失败不重发", GuardClickAsync);
            yield return ("滑杆截图前后都只能有一次 37% 绝对设置，拒绝重复命令与意外滚轮", SingleSliderSetAsync);
        }

        private static Task GuardClickAsync()
        {
            var fixture = new MusicVolumeCaptureBoundary();
            fixture.Click();
            Require(fixture.Events.SequenceEqual(["guard", "hit", "guard", "click"]), "真实点击前缺少前台和命中核对");
            foreach (var blocked in new[] {
                new MusicVolumeCaptureBoundary { ForegroundOwned = false },
                new MusicVolumeCaptureBoundary { Missed = true },
                new MusicVolumeCaptureBoundary { ForeignAfterHit = true },
                new MusicVolumeCaptureBoundary { Pointer = (0, 0) } })
            {
                Reject(blocked.Click);
                Require(!blocked.Events.Contains("click"), "目标丢失仍发送点击");
            }
            var failed = new MusicVolumeCaptureBoundary { ClickFailure = true };
            Reject(failed.Click);
            Require(failed.Events.Count(item => item == "click") == 1, "发送失败后尝试重复点击");
            return Task.CompletedTask;
        }

        private static Task SingleSliderSetAsync()
        {
            string[] scroll = ["add", "volume", "2"];
            string[] set = ["set", "volume", "37"];
            static void Check(string[][] commands) => MusicVolumeCapture.RequireSingleSliderSet(commands, 1, 37, "slider-captured");
            Check([scroll, ["cycle", "mute"], set]);
            Reject(() => Check([scroll]));
            Reject(() => Check([scroll, ["set", "volume", "36"]]));
            Reject(() => Check([scroll, ["add", "volume", "37"]]));
            Reject(() => Check([scroll, set, scroll]));
            Reject(() => Check([scroll, scroll, set]));
            Reject(() => Check([scroll, set, set]));
            return Task.CompletedTask;
        }

        private static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("音量探针未拒绝错误输入");
        }

        private static async Task WaitForTooltipAsync()
        {
            var fixture = new MusicVolumeCaptureBoundary { Delayed = true };
            await fixture.CaptureAsync("volume-screen.png");
            Require(fixture.Captures == 1 && fixture.AllowedTooltip, "提示弹层注册前就截了图");
        }

        private static async Task RejectMissingTooltipAsync()
        {
            var fixture = new MusicVolumeCaptureBoundary { Missing = true };
            await RejectAsync(fixture, "未等到音量提示");
            Require(fixture.Captures == 0, "没有对应音量提示仍执行了截图");
        }

        private static async Task RejectDismissedTooltipAsync()
        {
            var fixture = new MusicVolumeCaptureBoundary { Dismissed = true };
            await RejectAsync(fixture, "音量提示在截图期间消失或被替换");
            Require(fixture.Captures == 1, "未覆盖截图后丢失提示的情况");
        }

        private static async Task RejectTakeoverAsync()
        {
            var fixture = new MusicVolumeCaptureBoundary { TakenOver = true };
            await RejectAsync(fixture, "音量按钮未命中或指针已被接管，停止输入");
            Require(fixture.Captures == 1, "未覆盖截图时移开指针");
            Require(fixture.Pointer == (85, 64), "夺回了用户移动后的鼠标");
        }

        private static async Task RecoverAsync()
        {
            var fixture = new MusicVolumeCaptureBoundary();
            await fixture.CaptureAsync("volume-screen.png");
            Require(fixture.Captures == 1 && fixture.AllowedTooltip, "截图没有保留当前音量提示");
            Require(fixture.Events.SequenceEqual(["guard", "hit", "guard", "capture", "guard", "hit", "guard"]),
                "截图后未按归属、命中和再次归属的顺序确认");
            Require(fixture.Pointer == fixture.Target, "截图挪开的指针没有恢复到按钮中心");
        }

        private static async Task RejectForeignWindowAsync()
        {
            foreach (var afterCapture in new[] { false, true })
            {
                var fixture = new MusicVolumeCaptureBoundary { ForegroundOwned = afterCapture, ForeignAfterCapture = afterCapture };
                await RejectAsync(fixture, "foreign window");
                Require(fixture.Captures == (afterCapture ? 1 : 0),
                    "外窗占用以后仍移动指针或执行截图");
            }
        }

        private static async Task CaptureFailureAsync()
        {
            var failure = new IOException("capture failed");
            var fixture = new MusicVolumeCaptureBoundary { CaptureFailure = failure };
            try { await fixture.CaptureAsync("volume-screen.png"); }
            catch (IOException error) when (ReferenceEquals(error, failure))
            {
                Require(fixture.Events.Last() == "capture", "截图失败后仍检查后续输入");
                return;
            }
            throw new InvalidOperationException("截图原异常未保留");
        }

        private static async Task RejectPointerFailureAsync()
        {
            var missed = new MusicVolumeCaptureBoundary { Missed = true };
            await RejectAsync(missed, "音量按钮未命中或指针已被接管，停止输入");
            Require(missed.Events.Last() == "hit", "按钮未命中仍完成恢复");
            var afterHit = new MusicVolumeCaptureBoundary { ForeignAfterHit = true };
            await RejectAsync(afterHit, "foreign window");
            Require(afterHit.Events.Last() == "guard", "命中后归属改变仍完成恢复");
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
        internal bool ForeignAfterHit { get; set; }
        internal bool TakenOver { get; init; }
        internal bool ClickFailure { get; init; }
        internal bool Delayed { get; init; }
        internal bool Missing { get; init; }
        internal bool Dismissed { get; init; }
        private int _popupReads;
        internal bool Missed { get; init; }
        internal Exception? CaptureFailure { get; init; }
        internal bool AllowedTooltip { get; private set; }
        internal int Captures { get; private set; }

        internal void Click() => MusicVolumeCapture.ClickVolumeButton(Guard, PointerAtButton, () =>
        {
            Events.Add("click");
            return !ClickFailure;
        });

        internal Task CaptureAsync(string name) => MusicVolumeCapture.SaveVolumeScreenAsync(
            name,
            () => Tooltip,
            () => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                .Skip(Missing || (Delayed && _popupReads++ == 0) || (Dismissed && Captures > 0) ? 1 : 0),
            popup => ((MusicVolumeCapturePopup)popup).Child,
            Guard,
            (label, popups) => SaveProbeScreenAsync(label, popups.Cast<MusicVolumeCapturePopup>().ToArray()),
            PointerAtButton,
            ready => UntilAsync(ready));

        private Task SaveProbeScreenAsync(string name, params MusicVolumeCapturePopup[] popups)
        {
            Events.Add("capture");
            Captures++;
            AllowedTooltip = popups.Length == 1 && ReferenceEquals(popups[0].Child, Tooltip);
            if (TakenOver) Pointer = (85, 64);
            if (ForeignAfterCapture) ForegroundOwned = false;
            return CaptureFailure is { } error ? Task.FromException(error) : Task.CompletedTask;
        }

        private void Guard()
        {
            Events.Add("guard");
            Require(ForegroundOwned, "foreign window");
        }

        private bool PointerAtButton()
        {
            Events.Add("hit");
            if (ForeignAfterHit) ForegroundOwned = false;
            return !Missed && Pointer == Target;
        }

        private static Task UntilAsync(Func<bool> ready)
        {
            Require(ready() || ready(), "未等到音量提示");
            return Task.CompletedTask;
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    internal sealed class MusicVolumeCaptureRoot
    {
        internal MusicVolumeCaptureXamlRoot XamlRoot { get; } = new();
    }

    internal sealed class MusicVolumeCaptureXamlRoot
    {
        internal object Tooltip { get; } = new();
        internal MusicVolumeCapturePopup[] Popups => _popups ??= [new(Tooltip), new(new object())];
        private MusicVolumeCapturePopup[]? _popups;
    }

    internal sealed record MusicVolumeCapturePopup(object Child);
}

namespace Microsoft.UI.Xaml.Media
{
    internal static partial class VisualTreeHelper
    {
        internal static Momoka.MusicViewModelTests.MusicVolumeCapturePopup[] GetOpenPopupsForXamlRoot(
            Momoka.MusicViewModelTests.MusicVolumeCaptureXamlRoot root) =>
            root.Popups;
    }
}
