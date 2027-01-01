using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Emby;
using Momoka.Playback;
using Windows.System;

namespace Momoka.Shell.ViewModels
{
    public sealed class FakePlayback
    {
        public long Generation { get; set; } = 10;
        public long? ActiveFileGeneration { get; set; } = 5;
        public bool IsPlaying { get; set; } = true;
        public bool CanControl { get; set; } = true;
        public string? Scrollable { get; set; } = "false";
        public TaskCompletionSource<string?>? PendingRead { get; set; }
        public List<string[]> Commands { get; } = [];
        public TaskCompletionSource? PendingPause { get; set; }
        public Action<bool>? PauseApplied { get; set; }
        public bool RejectPause { get; set; }
        public bool Paused { get; private set; }
        public List<bool> PauseTransitions { get; } = [];
        public Task SetPropertyAsync(string name, bool value) => throw new InvalidOperationException("菜单不应改变暂停状态");
        public Task<bool> CommandAsync(params string[] args)
        {
            Commands.Add(args);
            return Task.FromResult(true);
        }
        public Task<string?> GetTextAsync(string name) => PendingRead?.Task ?? Task.FromResult(Scrollable);
        public async Task<bool> CommandForActiveFileAsync(long generation, long? file, params string[] args)
        {
            if (args is ["set", "pause", "yes"] && RejectPause) return false;
            if (args is ["set", "pause", "yes"] && PendingPause is { } pending) await pending.Task;
            if (generation != Generation || file != ActiveFileGeneration || !IsPlaying) return false;
            Commands.Add(args);
            if (args is ["set", "pause", var value])
            {
                Paused = value == "yes";
                PauseApplied?.Invoke(Paused);
            }
            if (args is ["cycle", "pause"])
            {
                Paused = !Paused;
                PauseTransitions.Add(Paused);
            }
            return true;
        }
    }
    public sealed partial class PlayerViewModel
    {
        private readonly CancellationTokenSource _lifetime = new();
        private readonly FakePlayback _playback = new();
        private int _playbackAttempt = 1, _generation = 1, _interactionVersion = 1;
        private EmbyItem? _nowPlaying;
        public bool Paused { get; set; }
        public bool NativeWindowPlayback => false;
        public bool PictureInHostWindow { get; set; } = true;
        public bool BlockInactiveClickPlayback => true;
        public bool SkipOffered { get; set; }
        public Dictionary<string, string> ShortcutBindings { get; } = new();
        public List<string> AdditionalActions { get; } = [];
        public List<(string Action, int KeyCode, bool Repeated)> SeekPresses { get; } = [];
        public List<int> SeekReleases { get; } = [];
        public bool RunAdditionalShortcut(string action) { AdditionalActions.Add(action); return true; }
        internal void NoteSeekKeyPress(string action, int keyCode, bool repeated = false) =>
            SeekPresses.Add((action, keyCode, repeated));
        internal void ReleaseSeekKey(int keyCode) => SeekReleases.Add(keyCode);
        internal void CancelSeekHold() { }
        public FakePlayback Playback => _playback;
        public void FirstPublish() { _generation++; _interactionVersion++; _nowPlaying = new EmbyItem { Id = "current" }; }
        public void Swap() { _playback.Generation++; _playback.ActiveFileGeneration++; }
        public void NativeSwapGap() => _playback.ActiveFileGeneration++;
        public void ExitNativeFullscreenOrStop() => throw new InvalidOperationException();
        public void Stop() { _playback.IsPlaying = false; _playback.CanControl = false; }
    }
}

namespace Momoka.Shell.Views
{
    public sealed class Window { public bool Fullscreen { get; set; } public IntPtr Handle => (IntPtr)1; public bool PlaybackTitleBar => true; public bool OccupiesScreen => false; public bool TopMost { get; set; } }
    public interface IWin32KeySink { bool Handle(int virtualKey, bool extended, bool released = false); }
    public sealed partial class PlayerPage : IWin32KeySink
    {
        private bool _resizePaused, _resizeLoop = false, _onStage = true;
        private int _resizeGeneration;
        private Task _resizeFreeze = Task.CompletedTask;
        private Task<bool> _freezePauseWrite = Task.FromResult(false);
        private bool _freezePauseAccepted;
        private Window? _window = new();
        private Momoka.Shell.ViewModels.PlayerViewModel.InteractionContext _resizePauseContext;
        private Momoka.Shell.ViewModels.PlayerViewModel.FreezeContext _resizeFreezeContext;
        public Momoka.Shell.ViewModels.PlayerViewModel ViewModel { get; } = new();
        public bool Attached => true;
        private long _handoffMutedAt;
        private static long Now => Environment.TickCount64;
        private readonly Dictionary<string, Action> ShortcutHandlers = [];
        private readonly ChromeReveal _chrome = new();
        private readonly bool _inputSuspended = false;
        private readonly bool _cursorHidden = false;
        private string? _woke;
        private ChromeHold _holds;
        public List<string> Actions { get; } = [];
        public bool NoticeShown { get; set; }
        public object Toast { get; } = new();
        public Visibility Visibility { get; set; } = Visibility.Visible;
        public object? FocusedElement { get; set; }
        public PlayerSlider SeekSlider { get; } = new();
        public PlayerSlider VolumeSlider { get; } = new();
        public Slider SpeedSlider { get; } = new();
        public bool MenuOpen
        {
            set
            {
                if (value) VersionMenu.Show();
                else VersionMenu.Hide();
            }
        }
        public bool PictureMenuOpen
        {
            set => HoldPictureMenu(value);
        }
        private static bool WakesChrome(string action) => false;
        private bool? FullscreenWanted => null;
        public bool Fullscreen { get => _window!.Fullscreen; set => _window!.Fullscreen = value; }
        private void SetFullscreen(bool on) => Fullscreen = on;
        private void Render() { _ = _woke; RenderCount++; }
        public PlayerPage()
        {
            WireTransportMenus();
            ViewModel.Playback.PauseApplied = paused => { ViewModel.Paused = paused; Pauses.Add(paused); };
            ShortcutHandlers[ShortcutCatalog.ExitPlayback] = ExitFullscreenOrStop;
            ShortcutHandlers[ShortcutCatalog.DismissNotice] = () => { Actions.Add(ShortcutCatalog.DismissNotice); NoticeShown = false; };
            ShortcutHandlers["toggle-fullscreen"] = () => Fullscreen = !Fullscreen;
            ShortcutHandlers["seek-forward"] = () => Actions.Add("seek-forward");
            ShortcutHandlers["volume-up"] = () => Actions.Add("volume-up");
            ShortcutHandlers["volume-down"] = () => Actions.Add("volume-down");
            ShortcutHandlers["seek-backward-long"] = () => Actions.Add("seek-backward-long");
            ShortcutHandlers["seek-forward-long"] = () => Actions.Add("seek-forward-long");
            ShortcutHandlers["chapter-previous"] = () => Actions.Add("chapter-previous");
            ShortcutHandlers["chapter-next"] = () => Actions.Add("chapter-next");
            foreach (var action in new[] { "dismiss-skip", "take-skip" })
                ShortcutHandlers[action] = () => { Actions.Add(action); ViewModel.SkipOffered = false; };
            ShortcutHandlers["toggle-pause"] = () => { Actions.Add("toggle-pause"); ViewModel.TogglePause(); };
        }
        public List<bool> Pauses { get; } = [];
        internal Action<bool>? PauseRequested { get; set; }
        public void Begin() => BeginResizeFreeze();
        public Task Release() => ReleaseResizeFreezeAsync();
        public void NextDrag() => _resizeGeneration++;
        public Task Key(VirtualKey key) { ShortcutCommand(key, out _, extended: true); return _statsKeyTail; }
        public bool FallbackKey(VirtualKey key, bool released = false) => ((IWin32KeySink)this).Handle((int)key, false, released);
        public void LoseWindowFocus() => OnPlaybackWindowFocusChanged(false);
        public void PreviewKey(VirtualKey key, bool repeated = false, bool extended = false, object? sender = null)
        {
            var args = new KeyRoutedEventArgs(key, new KeyStatus(extended, repeated));
            OnPreviewShortcut(sender ?? this, args);
            if (!args.Handled) FocusedDefaults++;
        }
        public bool ReleasePreviewKey(VirtualKey key, bool extended = false, object? sender = null)
        {
            var args = new KeyRoutedEventArgs(key, new KeyStatus(extended, false));
            OnPreviewShortcutKeyUp(sender ?? this, args);
            return args.Handled;
        }
        public int FocusedDefaults { get; private set; }
    }
    public sealed class PlayerSlider : Slider { }
}

namespace Microsoft.UI.Xaml
{
    public enum FocusState { Unfocused, Pointer, Keyboard, Programmatic }
    public enum Visibility { Visible, Collapsed }
}
namespace Microsoft.UI.Xaml.Controls
{
    public class Control
    {
        public FocusState FocusState { get; set; }
        public Visibility Visibility { get; set; } = Visibility.Visible;
    }
    public class Slider : Control { }
}
namespace Microsoft.UI.Xaml.Controls.Primitives
{
    public class ButtonBase : Control { }
}
namespace Microsoft.UI.Xaml.Input
{
    public readonly record struct KeyStatus(bool IsExtendedKey, bool WasKeyDown);
    public sealed class KeyRoutedEventArgs(VirtualKey key, KeyStatus keyStatus)
    {
        public VirtualKey Key { get; } = key;
        public KeyStatus KeyStatus { get; } = keyStatus;
        public bool Handled { get; set; }
    }
}
namespace Windows.System
{
    public enum VirtualKey { Control = 17, Escape = 27, F = 70, F1 = 112, I = 73, Up = 38, Down = 40, Left = 37, Right = 39, PageUp = 33, PageDown = 34, Space = 32, Enter = 13, Delete = 46 }
}
namespace Momoka.Shell.Interop
{
    public static class Native
    {
        public static bool CtrlHeld { get; set; }
        public static bool AltHeld => false;
        public static bool ShiftHeld => false;
        public static IntPtr GetForegroundWindow() => new(1);
        public static bool GetCursorPos(out NativePoint point) { point = new(500, 500); return true; }
    }
    public readonly record struct NativePoint(int X, int Y);
    public static class KeyStrokeInterop
    {
        public static string? Token(VirtualKey key, bool extended = false) => Momoka.Playback.ShortcutKeyCatalog.Token((int)key, extended);
    }
}
