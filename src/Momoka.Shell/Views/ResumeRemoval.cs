using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>一次续播核对只记录视口内的现有容器。卡片是否还在由重读结果决定。</summary>
internal sealed class ResumeRemoval(FrameworkElement viewport, IList<CardItem> cards, Func<IEnumerable<UserControl>> realized)
{
    private readonly Dictionary<UserControl, (CardItem Card, Point Point)> _positions = [];
    private int _focusIndex = -1;
    private CardItem? _neighbor;
    private CardItem? _target;
    internal bool TargetRemoved => _target is not null && !cards.Contains(_target);

    /// <summary>仅当离场结束后宿主仍拥有焦点时，保存当前列表中的相邻卡。</summary>
    internal static bool TryCaptureFocusNeighbor(
        IList<CardItem> cards,
        CardItem target,
        bool hostOwnsFocus,
        out int focusIndex,
        out CardItem? neighbor)
    {
        focusIndex = -1;
        neighbor = null;
        if (!hostOwnsFocus) return false;

        focusIndex = cards.IndexOf(target);
        if (focusIndex < 0) return false;
        neighbor = focusIndex + 1 < cards.Count ? cards[focusIndex + 1]
            : focusIndex > 0 ? cards[focusIndex - 1] : null;
        return true;
    }

    internal static CardItem? Item(UserControl element) => element switch
    {
        PosterCard poster => poster.Card,
        EpisodeRow row => row.Card,
        _ => null
    };

    private static Control? Host(UserControl element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is Button or ItemContainer) return (Control)parent;
        return null;
    }

    private bool Visible(UserControl element, out Point point)
    {
        point = default;
        if (!element.IsLoaded || element.XamlRoot is null || element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
        point = element.TransformToVisual(viewport).TransformPoint(default);
        return point.X + element.ActualWidth > 0 && point.X < viewport.ActualWidth
            && point.Y + element.ActualHeight > 0 && point.Y < viewport.ActualHeight;
    }

    private static bool OwnsFocus(Control host)
    {
        if (host.XamlRoot is null) return false;
        for (var focus = FocusManager.GetFocusedElement(host.XamlRoot) as DependencyObject; focus is not null;
            focus = VisualTreeHelper.GetParent(focus))
        {
            if (ReferenceEquals(focus, host)) return true;
        }
        return false;
    }

    internal async Task LeaveAsync(CardItem target, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        var element = realized().FirstOrDefault(view => ReferenceEquals(Item(view), target));
        if (element is null || !Visible(element, out _) || Host(element) is not { } host) return;
        _target = target;
        if (HomeMotion.AnimationsEnabled)
        {
            // 行和海报都只动各自的内部根，外层命中与键盘焦点归宿主管。
            await FadeAsync(element, token).ConfigureAwait(true);
            if (token.IsCancellationRequested || !ReferenceEquals(Item(element), target) || !Visible(element, out _)) return;
            if (HomeMotion.AnimationsEnabled)
                foreach (var view in realized())
                    if (Item(view) is { } card && card != target && Visible(view, out var point))
                        _positions[view] = (card, point);
        }
        TryCaptureFocusNeighbor(cards, target, OwnsFocus(host), out _focusIndex, out _neighbor);
    }

    internal void Complete(Action fallback)
    {
        if (_focusIndex < 0 && _positions.Count == 0) return;
        viewport.UpdateLayout();
        if (_focusIndex >= 0)
        {
            var target = _neighbor is not null && cards.Contains(_neighbor) ? _neighbor
                : cards.Count > 0 ? cards[Math.Min(_focusIndex, cards.Count - 1)] : null;
            if (target is null || realized().FirstOrDefault(view => ReferenceEquals(Item(view), target)) is not { } view
                || Host(view)?.Focus(FocusState.Keyboard) != true) fallback();
        }
        if (!HomeMotion.AnimationsEnabled) return;
        foreach (var (view, previous) in _positions)
        {
            if (!ReferenceEquals(Item(view), previous.Card) || !Visible(view, out var point)) continue;
            var dx = previous.Point.X - point.X;
            var dy = previous.Point.Y - point.Y;
            // 跨行或用户已经滚过一屏，不拉着卡片横跨整面墙。
            if (Math.Abs(dx) > view.ActualWidth + 48 || Math.Abs(dy) > view.ActualHeight + 48
                || Math.Abs(dx) + Math.Abs(dy) < 1) continue;
            Reposition(view, dx, dy);
        }
    }

    private static async Task FadeAsync(UserControl element, CancellationToken token)
    {
        using var hold = element is PosterCard poster ? poster.BeginRemoval() : ((EpisodeRow)element).BeginRemoval();
        try { await hold.Completion.WaitAsync(token).ConfigureAwait(true); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { /* 只退出这次核对。 */ }
    }

    private static void Reposition(UserControl view, double x, double y)
    {
        if (view.RenderTransform is not (null or MatrixTransform { Matrix.IsIdentity: true })) return;
        var previous = view.ReadLocalValue(UIElement.RenderTransformProperty);
        var drift = new TranslateTransform();
        var board = new Storyboard();
        var property = view is PosterCard ? PosterCard.CardProperty : EpisodeRow.CardProperty;
        var active = true;
        long binding = 0;
        MotionPreferenceWatch? watch = null;
        watch = new MotionPreferenceWatch(view, Stop);
        binding = view.RegisterPropertyChangedCallback(property, (_, _) => Stop());
        view.Unloaded += Detached;
        board.Completed += Finished;
        watch.Start();
        if (!watch.AnimationsEnabled) { Stop(); return; }
        try
        {
            view.RenderTransform = drift;
            Add(board, drift, nameof(TranslateTransform.X), x);
            Add(board, drift, nameof(TranslateTransform.Y), y);
            board.Begin();
        }
        catch (Exception) { Stop(); } // 平台拒绝启动时保留集合已提交的位置。

        void Detached(object sender, RoutedEventArgs args) => Stop();
        void Finished(object? sender, object args) => Stop();
        void Stop()
        {
            if (!active) return;
            active = false;
            view.Unloaded -= Detached;
            view.UnregisterPropertyChangedCallback(property, binding);
            board.Completed -= Finished;
            watch?.Stop();
            board.Stop();
            if (!ReferenceEquals(view.RenderTransform, drift)) return;
            if (previous == DependencyProperty.UnsetValue) view.ClearValue(UIElement.RenderTransformProperty);
            else view.SetValue(UIElement.RenderTransformProperty, previous);
        }
    }

    private static void Add(Storyboard board, DependencyObject target, string property, double from)
    {
        var motion = new DoubleAnimation
        {
            From = from,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(190)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(motion, target);
        Storyboard.SetTargetProperty(motion, property);
        board.Children.Add(motion);
    }
}
