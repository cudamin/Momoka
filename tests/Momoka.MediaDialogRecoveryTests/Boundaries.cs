using Momoka.Tests;

namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public enum ElementTheme { Default, Light, Dark }
    public sealed class RoutedEventArgs : EventArgs;
    public readonly record struct Thickness(double Left, double Right);
    public sealed class SizeChangedEventArgs(double width) : EventArgs
    {
        public Windows.Foundation.Size NewSize { get; } = new() { Width = width };
    }
    public class FrameworkElement
    {
        public object? Tag { get; set; }
        public Visibility Visibility { get; set; }
        public XamlRoot? XamlRoot { get; set; }
        // 识别弹窗按窗口宽度给正文一个下限（2026-12-05），边界只读不排。
        public double MinWidth { get; set; }
        public double Width { get; set; }
        public double ActualWidth => Width;
    }
    public sealed class Application
    {
        public static Application Current { get; } = new();
        public Dictionary<string, object> Resources { get; } = new()
        {
            ["EgSpaceXS"] = 4d,
            ["EgSpaceL"] = 16d,
            ["EgPanelPadding"] = new Thickness(24, 24),
            ["EgCardBorderThickness"] = new Thickness(1, 1)
        };
    }
    public sealed class XamlRoot
    {
        public IslandEnvironment ContentIslandEnvironment { get; } = new();
        // 识别弹窗按窗口宽度撑开正文用得到这两样（2026-12-05）：替身给一档常见窗口尺寸，
        // Changed 只在真件里会响，这里留一个可订阅的钩子，边界用例不依赖它重排。
        public Windows.Foundation.Size Size { get; set; } = new() { Width = 1200, Height = 900 };
        public event Action<XamlRoot, XamlRootChangedEventArgs>? Changed { add { } remove { } }
    }
    public sealed class XamlRootChangedEventArgs : EventArgs;
    public sealed class IslandEnvironment { public Microsoft.UI.WindowId AppWindowId { get; } = new() { Value = 1 }; }
}

namespace Microsoft.UI
{
    public struct WindowId { public ulong Value { get; set; } }
    public static class Win32Interop { public static IntPtr GetWindowFromWindowId(WindowId id) => (IntPtr)1; }
}
namespace WinRT { public static class Interop { public static void InitializeWithWindowInitialize(object picker, IntPtr handle) { } public static class InitializeWithWindow { public static void Initialize(object picker, IntPtr handle) { } } } }
namespace Windows.Foundation
{
    public struct Size { public double Width { get; set; } public double Height { get; set; } }
}

namespace Windows.Storage.Pickers
{
    public sealed class FileOpenPicker
    {
        public static FakeFile? Selected { get; set; }
        public List<string> FileTypeFilter { get; } = [];
        public Task<FakeFile?> PickSingleFileAsync() => Task.FromResult(Selected);
    }
    public sealed class FakeFile(ulong size, ulong? openedSize = null)
    {
        public string Name => "fixture.jpg";
        public int Opens { get; private set; }
        public FakeStream Stream { get; } = new(openedSize ?? size);
        public Task<FakeProperties> GetBasicPropertiesAsync() => Task.FromResult(new FakeProperties(size));
        public Task<FakeStream> OpenReadAsync() { Opens++; return Task.FromResult(Stream); }
    }
    public sealed record FakeProperties(ulong Size);
    public sealed class FakeStream(ulong size) : IDisposable
    {
        public ulong Size => size;
        public int Reads { get; private set; }
        public bool Disposed { get; private set; }
        public object GetInputStreamAt(ulong offset)
        {
            Reads++;
            return new object();
        }
        public void Dispose() => Disposed = true;
    }
}
namespace Windows.Storage.Streams
{
    public sealed class DataReader(object stream) : IDisposable
    {
        private readonly object _stream = stream;
        public Task<uint> LoadAsync(uint size) => Task.FromResult(size);
        public void ReadBytes(byte[] bytes) { }
        public void Dispose() { GC.KeepAlive(_stream); }
    }
}

namespace Microsoft.UI.Xaml.Controls
{
    public enum ContentDialogResult { None, Primary, Secondary }
    public enum ContentDialogButton { None, Primary, Secondary, Close }
    public sealed class ContentDialogClosingEventArgs : EventArgs { public bool Cancel { get; set; } }
    public sealed class ContentDialogClosedEventArgs : EventArgs;
    public sealed class ContentDialogButtonClickEventArgs : EventArgs
    {
        public bool Cancel { get; set; }
        public ContentDialogButtonClickDeferral GetDeferral() => new();
    }
    public sealed class ContentDialogButtonClickDeferral { public void Complete() { } }
    public class ContentDialog : Microsoft.UI.Xaml.FrameworkElement
    {
        public object? Title { get; set; }
        public Microsoft.UI.Xaml.ElementTheme RequestedTheme { get; set; }
        public bool IsPrimaryButtonEnabled { get; set; } = true;

        // 2026-11-28 起识别表的行动键就是这张表自己的底栏三颗，边界里只留它们要用的读数。
        public string PrimaryButtonText { get; set; } = "";
        public string SecondaryButtonText { get; set; } = "";
        public ContentDialogButton DefaultButton { get; set; } = ContentDialogButton.None;
        public bool IsClosed { get; private set; }
        private TaskCompletionSource<ContentDialogResult>? _shown;
        public Task<ContentDialogResult> ShowAsync() { IsClosed = false; return (_shown = new()).Task; }
        public event Action<ContentDialog, object?>? Opened { add { } remove { } }
        public event Action<ContentDialog, ContentDialogClosingEventArgs>? Closing;
        public event Action<ContentDialog, ContentDialogClosedEventArgs>? Closed;
        public bool TryClose()
        {
            var args = new ContentDialogClosingEventArgs();
            Closing?.Invoke(this, args);
            if (args.Cancel) return false;
            IsClosed = true;
            Closed?.Invoke(this, new());
            _shown?.TrySetResult(ContentDialogResult.None);
            return true;
        }
        public void Hide() => TryClose();
    }
    public sealed class TextBox : Microsoft.UI.Xaml.FrameworkElement { public string Text { get; set; } = ""; public object? Header { get; set; } }
    public sealed class TextBlock : Microsoft.UI.Xaml.FrameworkElement { public string Text { get; set; } = ""; }
    public sealed class Button : Microsoft.UI.Xaml.FrameworkElement
    {
        public bool IsEnabled { get; set; } = true;
        internal Action? Invoke { get; set; }
    }
    public sealed class CheckBox : Microsoft.UI.Xaml.FrameworkElement { public bool? IsChecked { get; set; } }
    public sealed class InfoBar { public string Message { get; set; } = ""; public bool IsOpen { get; set; } }
    public sealed class StackPanel : Microsoft.UI.Xaml.FrameworkElement { public double Spacing { get; set; } public List<object> Children { get; } = []; }
    public sealed class HyperlinkButton { public object? Content { get; set; } public Uri? NavigateUri { get; set; } }
    public sealed class ScrollViewer : Microsoft.UI.Xaml.FrameworkElement { }
}

namespace Microsoft.UI.Xaml.Media.Imaging { public sealed class BitmapImage; }
namespace Momoka.Shell.Media
{
    internal static class PosterLoader
    {
        internal static int Decodes;
        internal static Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?> DecodeAsync(byte[] data, int width)
        { Decodes++; return Task.FromResult<Microsoft.UI.Xaml.Media.Imaging.BitmapImage?>(new()); }
    }
}
namespace Momoka.Shell.Localization
{
    /// <summary>底栏那几颗的字在边界里原样返回：译文本身由 UiLanguageTests 对着两份资源核。</summary>
    internal static class UiText
    {
        internal static string Translate(string source) => source;
    }
}
namespace Momoka.Shell.Views
{
    internal static class ThemeHost { internal static Theme Current { get; } = new(); }
    internal sealed class Theme { public bool IsDark => true; }
    public sealed partial class IdentifyDialog
    {
        internal Microsoft.UI.Xaml.Controls.TextBox NameBox = new() { Text = "fixture" }, YearBox = new();
        internal Microsoft.UI.Xaml.Controls.TextBlock ChosenName = new(), ChosenDetail = new(), PathText = new();
        internal Microsoft.UI.Xaml.Controls.CheckBox ReplaceImages = new();
        internal Microsoft.UI.Xaml.Controls.InfoBar Problem = new();
        internal Microsoft.UI.Xaml.Controls.StackPanel SearchForm = new(), ResultsArea = new(), ApplyArea = new(), NoResults = new(), PathRow = new(), ProviderFields = new();
        internal Microsoft.UI.Xaml.Controls.ScrollViewer Body = new();
        private void InitializeComponent() { }
        internal Microsoft.UI.Xaml.Controls.Button PickButton(IdentifyCandidate candidate) => new()
        {
            Tag = candidate,
            Visibility = Microsoft.UI.Xaml.Visibility.Visible,
            Invoke = () => OnPick(new Microsoft.UI.Xaml.FrameworkElement { Tag = candidate }, new())
        };
        // 行动键改由底栏那两颗承担之后，边界把「按了主键」「按了次键」直接交给那两段做事。
        internal void Apply(Momoka.Emby.RemoteSearchResult result) { _chosen = new(result); _ = ApplyAsync(); }
        internal void Search() => _ = SearchAsync();
    }
    public sealed partial class FnNasMetadataDialog
    {
        internal Microsoft.UI.Xaml.Controls.TextBox NameBox = new() { Width = 270 }, OverviewBox = new(), RatingBox = new(), ReleaseBox = new();
        internal Microsoft.UI.Xaml.Controls.StackPanel FormBody = new();
        internal Dictionary<string, object> Resources { get; } = new() { ["ContentDialogMaxWidth"] = 560d };
        internal void Resize(double width) => OnDialogSizeChanged(this, new(width));
        internal Microsoft.UI.Xaml.Controls.InfoBar Problem = new();
        private void InitializeComponent() { }
        internal void Save() => OnSave(this, new());
    }
}
