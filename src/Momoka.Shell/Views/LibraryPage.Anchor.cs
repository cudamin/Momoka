using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Momoka.Shell.Views;

public sealed partial class LibraryPage
{
    private sealed record ScrollAnchor(string IdentityKey, int AbsoluteIndex, double Y);
    private ScrollAnchor? _pendingAnchor;
    private bool _restoringAnchor;
    private int _anchorVersion;
    private int _anchorAttempts;

    private long? _wallScrollToken;

    private void ConnectWallScroll()
    {
        // 收起的卡片墙可能在页面 Loaded 后才创建模板，切换模板也会换掉滚动器。
        _wallScrollToken ??= CardWall.RegisterPropertyChangedCallback(ItemsView.ScrollViewProperty, (_, _) =>
        {
            if (_wallScrollToken is null) return;
            SetWallScroll(CardWall.ScrollView);
            // 避免在模板应用期间重入 UpdateLayout。仅恢复当前访问仍在等待的位置。
            if (_scroll is not { } scroll || (_pendingScroll is null && _pendingAnchor is null)) return;
            var navigation = _navigation;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_released && navigation == _navigation && ReferenceEquals(scroll, _scroll)) ApplyPendingScroll();
            });
        });
        SetWallScroll(CardWall.ScrollView);
        if (_scroll is not null) ApplyPendingScroll();
    }

    private void SetWallScroll(ScrollView? scroll)
    {
        if (ReferenceEquals(scroll, _scroll)) return;
        if (_scroll is not null) _scroll.ViewChanged -= OnViewChanged;
        _scroll = scroll;
        if (_scroll is not null) _scroll.ViewChanged += OnViewChanged;
    }

    private void DisconnectWallScroll()
    {
        if (_wallScrollToken is { } token)
        {
            _wallScrollToken = null;
            CardWall.UnregisterPropertyChangedCallback(ItemsView.ScrollViewProperty, token);
        }
        SetWallScroll(null);
    }

    private void OnViewChanged(ScrollView sender, object args)
    {
        if (!ReferenceEquals(sender, _scroll) || _removingCard || _restoringAnchor || _pendingAnchor is not null || _released) return;
        if (ViewModel.HasPrevious && sender.VerticalOffset < sender.ViewportHeight)
        {
            _ = ViewModel.LoadPreviousAsync();
            return;
        }
        var remaining = sender.ExtentHeight - (sender.VerticalOffset + sender.ViewportHeight);
        if (remaining < sender.ViewportHeight) ViewModel.LoadMore();
    }

    private bool AnchorContinuationCurrent(int version, int navigation, CancellationToken query)
    {
        if (version != _anchorVersion) return false;
        if (!_released && navigation == _navigation && ViewModel.QueryCurrent(query)) return true;
        _pendingAnchor = null;
        _restoringAnchor = false;
        _anchorAttempts = 0;
        return false;
    }

    private ScrollAnchor? SavedScrollAnchor() => ViewModel.HasSavedAnchor && _request is { } request
        ? new(request.AnchorIdentityKey!, request.AnchorIndex, request.AnchorY) : null;

    /// <summary>Use the real layout's nearest item, then its live visual position relative to the viewport.</summary>
    private ScrollAnchor? ReadScrollAnchor(bool allowReleased = false, bool forViewSwitch = false)
    {
        if (_released && !allowReleased || !forViewSwitch && !ViewModel.WindowEligible || _scroll is null || ViewModel.Cards.Count == 0
            || !CardWall.TryGetItemIndex(0, 0, out var index) || index < 0 || index >= ViewModel.Cards.Count) return null;
        var card = ViewModel.Cards[index];
        // 两种模板行高不同，沿用原有的负偏移可能把整条较矮的新行藏到视口上方。
        if (forViewSwitch) return new(card.Item.IdentityKey, ViewModel.WindowStart + index, 0);
        var container = RealizedAnchor(card.Item.IdentityKey);
        if (container is null) return null;
        var y = container.TransformToVisual(_scroll).TransformPoint(new Point(0, 0)).Y;
        return double.IsFinite(y) ? new(card.Item.IdentityKey, ViewModel.WindowStart + index, y) : null;
    }

    private FrameworkElement? RealizedAnchor(string identityKey)
    {
        foreach (var node in DescendantsOf(CardWall).OfType<FrameworkElement>())
        {
            var card = node switch
            {
                PosterCard poster => poster.Card,
                EpisodeRow row => row.Card,
                _ => node.DataContext as CardItem
            };
            if (card?.Item.IdentityKey == identityKey && node.ActualHeight > 0) return node;
        }
        return null;
    }

    private void RememberScrollAnchor(bool allowReleased = false)
    {
        if (ReadScrollAnchor(allowReleased) is not { } anchor) return;
        ViewModel.CaptureAnchor(anchor.AbsoluteIndex - ViewModel.WindowStart, anchor.Y, ViewModel.GridColumns);
    }

    private void BeforeWindowChange()
    {
        if (_released) return;
        _pendingAnchor = ReadScrollAnchor() ?? SavedScrollAnchor();
        _restoringAnchor = _pendingAnchor is not null;
        _anchorAttempts = 0;
        if (_pendingAnchor is { } anchor)
            ViewModel.CaptureAnchor(anchor.AbsoluteIndex - ViewModel.WindowStart, anchor.Y, ViewModel.GridColumns);
    }

    private void AfterWindowChange()
    {
        if (_released) return;
        ApplyPendingScroll();
    }

    /// <summary>先核对原位置，条目移位时按身份找回。已移除时落在原位置最近的有效行。</summary>
    private int ResolveAnchorIndex(ScrollAnchor anchor)
    {
        var cards = ViewModel.Cards;
        if (cards.Count == 0) return -1;
        var nearest = Math.Clamp(anchor.AbsoluteIndex - ViewModel.WindowStart, 0, cards.Count - 1);
        if (cards[nearest].Item.IdentityKey == anchor.IdentityKey) return nearest;
        for (var index = 0; index < cards.Count; index++)
            if (cards[index].Item.IdentityKey == anchor.IdentityKey) return index;
        return nearest;
    }

    /// <summary>
    /// Bring the identity into the live layout before correcting the viewport by its measured Y.
    /// A changed column count or a prepended row therefore never reuses an old absolute scroll offset.
    /// </summary>
    private void RestorePendingAnchor()
    {
        if (_released || _pendingAnchor is not { } anchor) return;
        var local = ResolveAnchorIndex(anchor);
        if (local < 0)
        {
            _anchorVersion++;
            _pendingAnchor = null;
            _restoringAnchor = false;
            _anchorAttempts = 0;
            return;
        }
        if (_scroll is not { } scroll) return;
        var identity = ViewModel.Cards[local].Item.IdentityKey;
        _restoringAnchor = true;
        var version = ++_anchorVersion;
        var navigation = _navigation;
        var token = ViewModel.QueryToken;
        CardWall.UpdateLayout();
        if (!AnchorContinuationCurrent(version, navigation, token) || !ReferenceEquals(_scroll, scroll)) return;
        CardWall.StartBringItemIntoView(local, new BringIntoViewOptions
        {
            AnimationDesired = false,
            HorizontalAlignmentRatio = 0,
            VerticalAlignmentRatio = 0
        });
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!AnchorContinuationCurrent(version, navigation, token)) return;
            CardWall.UpdateLayout();
            // UpdateLayout 可同步触发卸载或后续导航；旧滚动器不能借新访问的锚点继续执行。
            // 保留 pending，下一次 Loaded 取得当前滚动器后再恢复。
            if (!AnchorContinuationCurrent(version, navigation, token) || !ReferenceEquals(_scroll, scroll)) return;
            if (RealizedAnchor(identity) is not { } element)
            {
                if (++_anchorAttempts < 4) { RestorePendingAnchor(); return; }
                _pendingAnchor = null;
                _restoringAnchor = false;
                return;
            }
            var y = element.TransformToVisual(scroll).TransformPoint(new Point(0, 0)).Y;
            if (double.IsFinite(y))
                scroll.ScrollTo(0, Math.Max(0, scroll.VerticalOffset + y - anchor.Y),
                    new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!AnchorContinuationCurrent(version, navigation, token) || !ReferenceEquals(_scroll, scroll)) return;
                _pendingAnchor = null;
                _restoringAnchor = false;
                _anchorAttempts = 0;
                // 已请求的锚点在这里仍是权威值。ScrollTo 尚可能在合成线程排队，
                // 不把这一拍的中间位置写回；后续用户滚动/离页再捕获实际位置。
            });
        });
    }

    /// <summary>把暖缓存恢复后的滚动位置落下去，布局尚未就绪就等滚动器挂接。</summary>
    private void ApplyPendingScroll()
    {
        if (_pendingAnchor is not null)
        {
            RestorePendingAnchor();
            return;
        }
        if (_pendingScroll is not { } offset) return;
        var timing = _timing;
        timing?.Mark("library-scroll-layout-begin");
        CardWall.UpdateLayout();
        timing?.Mark("library-scroll-layout-end", 1);
        var scroll = CardWall.ScrollView ?? _scroll;
        if (scroll is null) return;

        scroll.ScrollTo(0, Math.Max(0, offset), new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
        _pendingScroll = null;
    }
}
