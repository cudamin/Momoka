using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI.ViewManagement;

namespace Momoka.Shell.Views;

/// <summary>在目标行文字左侧短暂标出搜索落点。标记和行在同一个分组内，随分组入场和滚动。</summary>
internal sealed class SettingsSearchMarker
{
    internal const int DurationMs = 780;
    private static readonly AccessibilitySettings Accessibility = new();
    private FeedbackMotion? _motion;
    private FrameworkElement? _row;
    private FrameworkElement? _section;
    internal Storyboard? Current => _motion?.Current;
    internal Border? Mark { get; private set; }

    internal void Show(FrameworkElement row)
    {
        Stop();
        if (!HomeMotion.DecorativeAnimationsEnabled || Accessibility.HighContrast || !row.IsLoaded
            || row.XamlRoot is null || row.ActualHeight <= 0 || row.Visibility != Visibility.Visible) return;

        for (var parent = VisualTreeHelper.GetParent(row); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not StackPanel { Name: "SettingsSection" } section) continue;
            if (section.FindName("SettingsSearchMark") is not Border { IsLoaded: true } mark
                || VisualTreeHelper.GetParent(mark) is not Canvas layer) return;

            // 高度较大的设置块对准开头，普通行对准垂直中心。零高画布不改变行高和滚动范围。
            var top = row.TransformToVisual(layer).TransformPoint(new()).Y;
            Canvas.SetTop(mark, top + Math.Min(row.ActualHeight / 2, 30) - mark.Height / 2);
            var board = new Storyboard();
            board.AddDouble(mark, "Opacity", 1, 0, DurationMs, new CubicEase { EasingMode = EasingMode.EaseIn });
            Mark = mark;
            _row = row;
            _section = section;
            row.Unloaded += OnRowUnloaded;
            section.SizeChanged += OnSectionResized;
            _motion = new FeedbackMotion(mark);
            _motion.Play(board, Stop);
            return;
        }
    }

    private void OnRowUnloaded(object sender, RoutedEventArgs args) => Stop();
    private void OnSectionResized(object sender, SizeChangedEventArgs args) => Stop();

    internal void Stop()
    {
        if (_row is not null) _row.Unloaded -= OnRowUnloaded;
        if (_section is not null) _section.SizeChanged -= OnSectionResized;
        _row = _section = null;
        _motion?.Stop();
        _motion = null;
        Mark = null;
    }
}
