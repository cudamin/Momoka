using Momoka.Shell.Interop;

namespace Momoka.Shell.Windowing
{
    public sealed partial class HostWindow
    {
        private const string Category = "匿名主窗";
        private bool _topMost;
        private bool _band = false;
        private bool _aside = false;
        public void Activate() => Native.HostInFront = Native.HostTopMost || !Native.CompetitorTopMost;
        internal void SetDialogPolicy(bool topMost, bool fullscreen, bool band, bool aside)
        {
            _topMost = topMost; Fullscreen = fullscreen; _band = band; _aside = aside;
        }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    internal enum ContentDialogButton { Close }
    internal sealed class ContentDialog
    {
        internal static ContentDialog? Latest { get; private set; }
        internal static int Shows { get; private set; }
        internal object? XamlRoot { get; set; }
        internal string? Title { get; set; }
        internal object? Content { get; set; }
        internal string? CloseButtonText { get; set; }
        internal ContentDialogButton DefaultButton { get; set; }
        internal event Action<ContentDialog, object>? Opened;
        private readonly TaskCompletionSource _closed = new();
        internal DialogOperation ShowAsync()
        {
            Latest = this;
            Shows++;
            Opened?.Invoke(this, new object());
            return new DialogOperation(_closed.Task);
        }
        internal void Close() => _closed.TrySetResult();
        internal static void Reset() { Latest = null; Shows = 0; }
    }
    internal sealed class DialogOperation(Task task)
    {
        internal Task AsTask() => task;
    }
}

namespace Momoka.Shell.Views
{
    internal sealed class DanmakuPanel
    {
        internal static bool FailCreate { get; set; }
        internal static int Closed { get; private set; }
        internal DanmakuPanel() { if (FailCreate) throw new InvalidOperationException("匿名面板创建失败"); }
        internal void Attach(DanmakuVmBoundary vm) { }
        internal void Close() => Closed++;
        internal static void Reset() { FailCreate = false; Closed = 0; }
    }
    internal sealed class DanmakuVmBoundary { internal bool DanmakuAvailable => true; }
    internal sealed class DanmakuPlayerBoundary { internal DanmakuVmBoundary ViewModel { get; } = new(); }
    internal sealed class DialogRootBoundary { internal object XamlRoot { get; } = new(); }
    internal sealed class DialogQueueBoundary
    {
        private readonly Queue<Action> _work = new();
        internal bool TryEnqueue(Action action) { _work.Enqueue(action); return true; }
        internal void Drain() { while (_work.TryDequeue(out var action)) action(); }
    }
    internal static class UiText { internal static string Translate(string value) => value; }
    internal sealed partial class ShellPage
    {
        private const string Category = "匿名外壳";
        private bool _danmakuDialogOpen;
        private Windowing.HostWindow.DialogFrontLease? _danmakuDialogFront;
        private readonly DialogRootBoundary Root = new();
        private readonly DanmakuPlayerBoundary Player = new();
        private readonly Windowing.HostWindow? _window = new();
        internal Windowing.HostWindow? Window => _window;
        internal bool DialogOpen => _danmakuDialogOpen;
        internal DialogQueueBoundary DispatcherQueue { get; } = new();
        internal DialogQueueBoundary Queue => DispatcherQueue;
        internal void RequestDanmakuForTest() => OnDanmakuRequested();
        internal void CloseDialog(bool drain = true)
        {
            Microsoft.UI.Xaml.Controls.ContentDialog.Latest!.Close();
            if (drain) DispatcherQueue.Drain();
        }
    }
}

namespace Momoka.Tests
{
    internal sealed class CapturedExceptionContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _work = new();
        internal List<Exception> Errors { get; } = [];
        public override void Post(SendOrPostCallback callback, object? state) => _work.Enqueue((callback, state));
        internal void Drain()
        {
            while (_work.TryDequeue(out var item))
                try { item.Callback(item.State); }
                catch (Exception error) { Errors.Add(error); }
        }
    }
}
