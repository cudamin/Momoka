using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

public sealed partial class LibraryPage
{
    private sealed record ScrollAnchor(string IdentityKey, int AbsoluteIndex, double Y, CancellationToken? ReturnQuery = null);
    private ScrollAnchor? _pendingAnchor;
    private readonly LibraryCardReturn _cardReturn = new();
    private bool _restoringAnchor;
    private int _anchorVersion;
    private int _anchorAttempts;

    private double _lastPagingOffset;
    private (ScrollView Scroll, int Navigation, CancellationToken Query, int Anchor)? _queuedPaging;

    // ViewChanged 可能发生在排版内。同步返回的分页会立即改集合，先等这一轮滚动通知结束。
    private void OnViewChanged(ScrollView sender, object args)
    {
        if (!CanPage(sender))
        {
            if (ReferenceEquals(sender, _scroll)) _lastPagingOffset = sender.VerticalOffset;
            return;
        }
        var owner = (sender, Navigation: _navigation, Query: ViewModel.QueryToken, Anchor: _anchorVersion);
        if (_queuedPaging == owner) return;
        _queuedPaging = owner;
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_queuedPaging != owner) return;
            _queuedPaging = null;
            if (!CanPage(sender) || owner.Navigation != _navigation || owner.Anchor != _anchorVersion
                || !ViewModel.QueryCurrent(owner.Query)) return;
            var height = sender.ViewportHeight;
            var offset = sender.VerticalOffset;
            var remaining = sender.ExtentHeight - (offset + height);
            if (height <= 0 || offset < 0 || remaining < -1) return;
            // 短窗口可能同时靠近两端。向下定位时不要前插一页、再把用户拉回旧位置。
            var towardTop = offset == 0 || offset < _lastPagingOffset;
            _lastPagingOffset = offset;
            if (towardTop && ViewModel.HasPrevious && offset < height) _ = ViewModel.LoadPreviousAsync();
            else if (remaining < height) ViewModel.LoadMore();
        })) _queuedPaging = null;
    }

    private bool CanPage(ScrollView sender) => ReferenceEquals(_scroll, sender)
        && !_removingCard && !_restoringAnchor && _pendingAnchor is null && !_released;

    private long? _wallScrollToken;

    private void ConnectWallScroll()
    {
        // 收起的卡片墙可能在页面 Loaded 后才创建模板，切换模板也会换掉滚动器。
        _cardReturn.ObserveFocus(CardWall);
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
        _cardReturn.StopWatching();
        if (_scroll is not null) _scroll.ViewChanged -= OnViewChanged;
        _queuedPaging = null;
        _scroll = scroll;
        _lastPagingOffset = scroll?.VerticalOffset ?? 0;
        if (_scroll is null) return;
        // ItemsView 默认忽略横坐标，同一行的末张卡可能在缩窄时换行，带着视口一起跳。
        // 让原生滚动器按左上角选锚点，保留深分页自己的身份恢复。
        _scroll.HorizontalAnchorRatio = 0;
        _scroll.ViewChanged += OnViewChanged;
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

    private bool AnchorContinuationCurrent(int version, int navigation, CancellationToken query)
    {
        // 新访问可能仍在等滚动器，还没开始下一次定位。旧访问不能清空它的目标。
        if (version != _anchorVersion || navigation != _navigation) return false;
        if (!_released && ViewModel.QueryCurrent(query)) return true;
        CancelPendingAnchor();
        return false;
    }

    private void CancelPendingAnchor()
    {
        _anchorVersion++;
        _cardReturn.Begin(null);
        _pendingAnchor = null;
        _restoringAnchor = false;
        _anchorAttempts = 0;
    }

    private ScrollAnchor? SavedScrollAnchor() => ViewModel.HasSavedAnchor && _request is { } request
        ? new(request.AnchorIdentityKey!, request.AnchorIndex, request.AnchorY, _cardReturn.Pending ? ViewModel.QueryToken : null) : null;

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
        if (!allowReleased && _pendingAnchor is not null && ViewModel.HasSavedAnchor) return;
        if (allowReleased && _request is { } request
            && _cardReturn.TrySave(request, ViewModel.Cards, ViewModel.GridColumns, ViewModel.CaptureAnchor)) return;
        if (ReadScrollAnchor(allowReleased) is not { } anchor) return;
        ViewModel.CaptureAnchor(anchor.AbsoluteIndex - ViewModel.WindowStart, anchor.Y, ViewModel.GridColumns);
    }

    // 上翻插入后，旧列数下的滚动校正可能仍在排队。沿用原卡和偏移，由新布局的版本淘汰旧回调。
    private ScrollAnchor? AnchorForColumnChange() => _pendingAnchor ?? ReadScrollAnchor();

    private void BeforeWindowChange()
    {
        if (_released) return;
        if (_pendingAnchor is null || !ViewModel.HasSavedAnchor) _pendingAnchor = ReadScrollAnchor() ?? SavedScrollAnchor();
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
        // 断开滚动器会暂停帧监听。重挂时即使新查询仍含同一张卡，也不能用新查询接管旧返回。
        if (ViewModel.Cards.Count == 0 || anchor.ReturnQuery is { } query && !ViewModel.QueryCurrent(query))
        {
            CancelPendingAnchor();
            return;
        }
        if (_scroll is not { } scroll) return;
        _restoringAnchor = true;
        var version = ++_anchorVersion;
        var navigation = _navigation;
        var token = ViewModel.QueryToken;
        CardWall.UpdateLayout();
        // 布局可能同步换项、重排或交给新访问。只在归属确认后，按当前窗口找一次目标。
        if (!ReferenceEquals(_pendingAnchor, anchor) || !AnchorContinuationCurrent(version, navigation, token)
            || !ReferenceEquals(_scroll, scroll)) return;
        var local = ResolveAnchorIndex(anchor);
        if (local < 0) { CancelPendingAnchor(); return; }
        var identity = ViewModel.Cards[local].Item.IdentityKey;
        if (_cardReturn.Pending && _cardReturn.TryRestore(ViewModel.Cards, local, anchor.Y, CardWall, scroll, () => ViewModel.GridColumns, () => Find<ItemsRepeater>(CardWall),
            () => AnchorContinuationCurrent(version, navigation, token) && ReferenceEquals(_scroll, scroll),
            () => { _pendingAnchor = null; _restoringAnchor = false; _anchorAttempts = 0; })) return;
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

    private bool _resumingWall = false;

    /// <summary>把暖缓存恢复后的滚动位置落下去，布局尚未就绪就等滚动器挂接。</summary>
    private void ApplyPendingScroll()
    {
        if (_resumingWall && _scroll is null) return;
        if (_pendingAnchor is not null)
        {
            RestorePendingAnchor();
            return;
        }
        if (_pendingScroll is not { } offset) return;
        // 原点已落稳时，让新卡片随下一帧统一排版。滚动中、旧偏移及深返回仍须测量后校正。
        if (offset == 0 && _scroll is { HorizontalOffset: 0, VerticalOffset: 0, State: ScrollingInteractionState.Idle }
            && ReferenceEquals(CardWall.ScrollView, _scroll)
            && (!_resumingWall || CardWall.TryGetItemIndex(0, 0, out var first) && first == 0))
        {
            _pendingScroll = null;
            _timing?.Mark("library-scroll-layout-skip");
            return;
        }
        var timing = _timing;
        timing?.Mark("library-scroll-layout-begin");
        CardWall.UpdateLayout();
        timing?.Mark("library-scroll-layout-end", 1);
        var scroll = CardWall.ScrollView ?? _scroll;
        if (scroll is null) return;

        if (_resumingWall && offset == 0 && ViewModel.Cards.Count > 0 && ReferenceEquals(scroll, _scroll)
            && (!CardWall.TryGetItemIndex(0, 0, out var index) || index != 0))
            CardWall.StartBringItemIntoView(0, new BringIntoViewOptions
            {
                AnimationDesired = false,
                HorizontalAlignmentRatio = 0,
                VerticalAlignmentRatio = 0
            });
        scroll.ScrollTo(0, Math.Max(0, offset), new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
        _pendingScroll = null;
    }
}
