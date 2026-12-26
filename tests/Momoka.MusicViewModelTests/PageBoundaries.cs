using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Momoka.Shell.ViewModels;

namespace Microsoft.UI.Xaml
{
    public sealed class RoutedEventArgs : EventArgs
    {
        public object? OriginalSource { get; init; }
    }
    public readonly record struct Thickness(double Left, double Top, double Right, double Bottom);
}

namespace Microsoft.UI.Xaml.Controls
{
    public enum ScrollingAnimationMode { Disabled }
    public enum ScrollingSnapPointsMode { Ignore }
    public sealed record ScrollingScrollOptions(ScrollingAnimationMode Animation, ScrollingSnapPointsMode Snap);
    public sealed class ScrollView
    {
        public double Offset { get; set; }
        public void ScrollTo(double x, double y, ScrollingScrollOptions options) => Offset = y;
    }
    public sealed class Grid
    {
        public List<object> Children { get; } = [];
        public int Entrances { get; set; }
        public (int Duration, double Rise)? SectionMotion { get; set; }
        public bool Running { get; set; }
    }
    public sealed class ItemsView
    {
        public ScrollView ScrollView { get; } = new();
        public Microsoft.UI.Xaml.Thickness Padding { get; set; }
    }

    public sealed class ListView
    {
        public Microsoft.UI.Xaml.Thickness Padding { get; set; }
    }

    public sealed class Button
    {
        public Microsoft.UI.Xaml.Thickness Margin { get; set; }
    }
}

namespace Microsoft.UI.Xaml.Controls.Primitives
{
    public sealed class ToggleButton
    {
        public object? Tag { get; set; }
        public bool? IsChecked { get; set; }
    }
}

namespace Momoka.Shell.Views
{
    internal static class HomeMotion
    {
        public static void Reveal(Grid host, int delay, int duration, double rise) { host.Entrances++; host.Running = true; }
        public static void RevealSection(Grid host, int duration, double rise)
        {
            host.SectionMotion = (duration, rise);
            Reveal(host, 0, duration, rise);
        }
        public static void Stop(Grid host) => host.Running = false;
    }
    // Methods come from MusicLibraryPage.xaml.cs at build time; no paging decision is copied here.
    public sealed partial class MusicLibraryPage(MusicLibraryViewModel viewModel)
    {
        private bool _released;
        internal Grid SectionTabs { get; } = new();
        internal Grid WallHost { get; } = new();
        internal Grid TrackView { get; } = new();
        internal Task ClickSectionAsync(Momoka.Music.MusicSection section)
        {
            var tag = ((int)section).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var button = SectionTabs.Children.OfType<ToggleButton>().SingleOrDefault(tab => Equals(tab.Tag, tag));
            if (button is null)
            {
                button = new ToggleButton { Tag = tag };
                SectionTabs.Children.Add(button);
            }
            button.IsChecked = button.IsChecked != true;
            return SelectSectionAsync(button);
        }
        private LibraryRequest? _request;
        internal Microsoft.UI.Xaml.Controls.AutoSuggestBox MusicSearch { get; } = new();
        public MusicLibraryViewModel ViewModel { get; } = viewModel;
        internal Microsoft.UI.Xaml.Controls.ItemsView MusicWall { get; } = new();
        internal Microsoft.UI.Xaml.Controls.ListView MusicRows { get; } = new();
        internal Microsoft.UI.Xaml.Controls.Button WallMoreButton { get; } = new();
        internal void InvokeMore() => OnMore(this, new Microsoft.UI.Xaml.RoutedEventArgs());
        internal void InvokeRefresh() => OnRefresh(this, new Microsoft.UI.Xaml.RoutedEventArgs());
        internal void SubmitSearch() => OnSearch(MusicSearch, new() { QueryText = ViewModel.Search });
        internal void AttachSearch(LibraryRequest request) { _request = request; _released = false; }
        internal void ReleaseSearch() => _released = true;
        internal void ReleaseSearchInput() => DetachSearchInput();

        // 输入法补偿的事件源接真实编辑框边界；页面不另做输入防抖，文字由绑定回 VM。
        internal void FocusSearch(Microsoft.UI.Xaml.Controls.TextBox field) =>
            OnMusicSearchGotFocus(this, new Microsoft.UI.Xaml.RoutedEventArgs { OriginalSource = field });
        internal bool InvokeFind()
        {
            var args = new Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs();
            CtrlF_Invoked(new(), args);
            return args.Handled;
        }
    }
}
