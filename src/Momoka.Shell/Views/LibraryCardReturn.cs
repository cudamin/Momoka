using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>详情返回只跟随打开的那一张卡。导航历史只存身份和输入方式，不持有旧页或图片。</summary>
internal sealed class LibraryCardReturn
{
    private (string Identity, int Index, double Y, bool Keyboard)? _opening;
    private (string Identity, bool Keyboard)? _target;
    private bool _focusObserved;
    private WeakReference<object>? _initialFocus;
    private EventHandler<object>? _rendering;

    // 卡片调用和离页保存共用这一次输入。只有本次导航已打开同一条目的详情才交接焦点。
    internal void Open(Frame? frame, (string Identity, int Index, double Y, bool Keyboard)? opening, Action navigate)
    {
        _opening = opening;
        try { navigate(); }
        finally { _opening = null; }
        if (opening is not { Keyboard: true } card || frame?.XamlRoot is not { } root
            || frame.Content is not DetailPage { NavigationRequest: DetailRequest request } detail
            || request.Item.IdentityKey != card.Identity) return;
        if (detail.IsLoaded)
        {
            detail.FocusFromCard();
            return;
        }

        // 只等第一次上树。移焦、重用、换页或窗口离树时放弃，不让旧回调跟到下一次访问。
        var initial = FocusManager.GetFocusedElement(root);
        detail.Loaded += Loaded;
        frame.Navigated += Navigated;
        frame.Unloaded += Unloaded;

        void Detach()
        {
            detail.Loaded -= Loaded;
            frame.Navigated -= Navigated;
            frame.Unloaded -= Unloaded;
        }
        void Navigated(object sender, NavigationEventArgs args) => Detach();
        void Unloaded(object sender, RoutedEventArgs args) => Detach();
        void Loaded(object sender, RoutedEventArgs args)
        {
            Detach();
            if (ReferenceEquals(frame.Content, detail) && ReferenceEquals(detail.NavigationRequest, request)
                && ReferenceEquals(frame.XamlRoot, root) && ReferenceEquals(initial, FocusManager.GetFocusedElement(root)))
                detail.FocusFromCard();
        }
    }

    internal static (string Identity, int Index, double Y, bool Keyboard)? Capture(string identity, int index,
        ItemsRepeater? repeater, ScrollView? scroll)
    {
        if (index < 0 || scroll is null || Container(repeater, index) is not { } row
            || row.DataContext is CardItem card && card.Item.IdentityKey != identity) return null;
        var y = row.TransformToVisual(scroll).TransformPoint(new()).Y;
        if (!double.IsFinite(y) || y + row.ActualHeight <= 0 || y >= scroll.ViewportHeight) return null;
        return (identity, index, y, row.FocusState == FocusState.Keyboard);
    }

    private static ItemContainer? Container(ItemsRepeater? repeater, int index) =>
        repeater?.TryGetElement(index) is ItemContainer { IsLoaded: true, ActualHeight: > 0 } row
        && repeater.GetElementIndex(row) == index ? row : null;

    internal bool Pending => _target is not null;

    internal bool TrySave(LibraryRequest request, IReadOnlyList<CardItem> cards, int columns, Action<int, double, int> capture)
    {
        Begin(null);
        request.OpenedCard = null;
        if (_opening is not { } opened || opened.Index >= cards.Count
            || cards[opened.Index].Item.IdentityKey != opened.Identity) return false;
        capture(opened.Index, opened.Y, columns);
        if (request.AnchorIdentityKey != opened.Identity) return false;
        request.OpenedCard = (opened.Identity, opened.Keyboard);
        return true;
    }

    internal void Begin((string Identity, bool Keyboard)? target)
    {
        StopWatching();
        _target = target;
        _focusObserved = false;
        _initialFocus = null;
    }

    internal void ObserveFocus(ItemsView wall)
    {
        if (_target is not { Keyboard: true } || _focusObserved || wall.XamlRoot is not { } root) return;
        // 首次没有焦点也是有效记录。重挂时保留原值，避免把用户后来选中的按钮当成初始焦点。
        _focusObserved = true;
        if (FocusManager.GetFocusedElement(root) is { } current) _initialFocus = new(current);
    }

    private bool FocusMoved(object? focus) => _initialFocus is null ? focus is not null
        : !_initialFocus.TryGetTarget(out var initial) || !ReferenceEquals(focus, initial);

    internal void StopWatching()
    {
        if (_rendering is null) return;
        CompositionTarget.Rendering -= _rendering;
        _rendering = null;
    }

    // 首次 BringIntoView 和交还焦点都可能在合成线程上引发滚动。等新容器连续两帧落稳再放开分页。
    internal bool TryRestore(IReadOnlyList<CardItem> cards, int index, double y, ItemsView wall, ScrollView scroll,
        Func<int> columns, Func<ItemsRepeater?> repeater,
        Func<bool> current, Action complete)
    {
        StopWatching();
        if (_target is not { } target || target.Identity != cards[index].Item.IdentityKey)
        {
            Begin(null);
            return false;
        }
        ObserveFocus(wall);
        var frames = 0;
        var lastBring = -8;
        var previousTop = double.NaN;
        var previousOffset = double.NaN;
        var correctedTop = double.NaN;
        var focused = false;
        EventHandler<object>? rendering = null;
        void Finish()
        {
            if (!ReferenceEquals(_rendering, rendering)) return;
            Begin(null);
            complete();
        }
        void OnRendering(object? sender, object args)
        {
            // 同一帧中较早的监听器可能已重新定位，旧回调不能清掉新监听和分页状态。
            if (!ReferenceEquals(_rendering, rendering)) return;
            if (!current()) { Begin(null); return; }
            if (index >= cards.Count || cards[index].Item.IdentityKey != target.Identity) { Finish(); return; }
            if (++frames > 24 || scroll.State == ScrollingInteractionState.Interaction) { Finish(); return; }
            if (wall.XamlRoot is not { } root) { Finish(); return; }
            var focus = FocusManager.GetFocusedElement(root);
            if (target.Keyboard && !focused && FocusMoved(focus))
            {
                Finish();
                return;
            }
            // 页缓存和模板重建会在同一帧多次请求恢复。合并到空闲帧，跳过旧范围遗留的合成偏移。
            var offset = scroll.VerticalOffset;
            if (scroll.State != ScrollingInteractionState.Idle || scroll.ViewportHeight <= 0
                || offset < -1 || offset > scroll.ScrollableHeight + 1)
            {
                previousTop = double.NaN;
                return;
            }
            var row = Container(repeater(), index);
            if (row?.DataContext is CardItem card && card.Item.IdentityKey != target.Identity
                || focused && !ReferenceEquals(focus, row))
            {
                Finish();
                return;
            }
            var top = row is null ? double.NaN : row.TransformToVisual(scroll).TransformPoint(new()).Y;
            if (row is null || !double.IsFinite(top) || top + row.ActualHeight <= 0 || top >= scroll.ViewportHeight)
            {
                // 换列时容器可能已经实现但尚未移入视口，不能用停放在屏幕外的坐标校正。
                previousTop = double.NaN;
                if (focused || frames - lastBring < 8) return;
                lastBring = frames;
                // 用当前布局的行首实现整行。直接请求非行首项会让上一行末几张卡错排到下一行。
                var rowStart = index - index % Math.Max(1, columns());
                wall.StartBringItemIntoView(rowStart, new BringIntoViewOptions
                {
                    AnimationDesired = false,
                    HorizontalAlignmentRatio = 0,
                    VerticalAlignmentRatio = 0,
                    VerticalOffset = y
                });
                return;
            }
            var stable = Math.Abs(top - previousTop) <= 1 && Math.Abs(offset - previousOffset) <= 1;
            previousTop = top;
            previousOffset = offset;
            if (!stable) return;
            var desired = Math.Clamp(y, 0, Math.Max(0, scroll.ViewportHeight - row.ActualHeight));
            var next = Math.Clamp(offset + top - desired, 0, scroll.ScrollableHeight);
            if (Math.Abs(offset - next) > 1)
            {
                // ScrollTo 的回执和容器坐标可以相差多帧。同一坐标只校正一次。
                if (Math.Abs(top - correctedTop) <= 1) return;
                correctedTop = top;
                previousTop = double.NaN;
                scroll.ScrollTo(0, next, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
                return;
            }
            if (!target.Keyboard || focused) { Finish(); return; }
            previousTop = correctedTop = double.NaN;
            focused = row.Focus(FocusState.Keyboard);
            if (!focused) Finish();
        }
        _rendering = rendering = OnRendering;
        CompositionTarget.Rendering += rendering;
        return true;
    }
}
