using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Emby;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

public sealed partial class HomePage
{
    // 删除后返回：0=无推迟，1=推迟暖主页后台核对，2=推迟冷主页首次重载；
    // 封面返回与摘卡/记住完成前不启动核对或重载，交由 AfterDeleteArrivalAsync 收尾。
    private int _deferredDeleteRefresh;

    private Action<CardItem> CaptureResumeRemoval()
    {
        var navigation = _navigation;
        return card =>
        {
            if (!_released && navigation == _navigation) _ = RefreshResumeAsync(card, navigation);
        };
    }

    private async Task RefreshResumeAsync(CardItem card, int navigation)
    {
        ResumeRemoval? motion = null;
        var index = -1;
        await ViewModel.RefreshResumeAsync(card, LeaveAsync).ConfigureAwait(true);
        if (_released || navigation != _navigation || motion is null || !motion.TargetRemoved) return;
        motion.Complete(() =>
        {
            if (HomeRows.Count > 0 && ShelfRepeater.TryGetElement(Math.Clamp(index, 0, HomeRows.Count - 1)) is { } row
                && FocusManager.FindFirstFocusableElement(row) is Control next && next.Focus(FocusState.Keyboard)) return;
            FocusHeaderScroll();
        });

        Task LeaveAsync(CardShelf shelf, CardItem target, CancellationToken token)
        {
            index = HomeRows.IndexOf(shelf);
            if (index < 0 || ShelfRepeater.TryGetElement(index) is not FrameworkElement row
                || HomeFoldMotion.Find<ShelfStrip>(row) is not { } strip) return Task.CompletedTask;
            motion = new ResumeRemoval(Scroller, shelf.Cards, () =>
            {
                var views = new List<PosterCard>();
                strip.ForEachRealizedCard(views.Add);
                return views;
            });
            return motion.LeaveAsync(target, token);
        }
    }

    /// <summary>
    /// 从详情页删除后回到主页：等封面返回转场落定（返回还在飞时先不动目标卡，免得把落点一起淡掉、缩小），
    /// 主页恢复出卡片后再走同一套离场动画把这一件摘掉；最后才启动被推迟的后台核对或冷重载。已经离页、
    /// 换了页或进入新导航代次时仍先兜底记住已删条目，不再动卡片或泄漏等待。
    /// </summary>
    internal async Task AfterDeleteArrivalAsync(EmbyItem removed, bool removeCard)
    {
        var navigation = _navigation;
        bool StillHere() => !_released && navigation == _navigation && ReferenceEquals(Frame?.Content, this);

        if (StillHere() && Frame is { } frame && CardDetailTransition.Returning(frame))
        {
            for (var waited = 0; waited < 1500 && StillHere() && CardDetailTransition.Returning(frame); waited += 16)
                await Task.Delay(16);
        }
        if (!StillHere())
        {
            if (removeCard) ViewModel.Remember(removed);
            return;
        }
        if (!IsLoaded)
        {
            var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            RoutedEventHandler? onLoaded = null;
            RoutedEventHandler? onUnloaded = null;
            onLoaded = (_, _) => settled.TrySetResult();
            onUnloaded = (_, _) => settled.TrySetResult();
            Loaded += onLoaded;
            Unloaded += onUnloaded;
            try
            {
                if (IsLoaded || !StillHere()) settled.TrySetResult();
                await Task.WhenAny(settled.Task, Task.Delay(1500));
            }
            finally
            {
                Loaded -= onLoaded;
                Unloaded -= onUnloaded;
            }
        }
        if (!StillHere())
        {
            if (removeCard) ViewModel.Remember(removed);
            return;
        }
        UpdateLayout();
        if (removeCard) await RemoveAsync(removed);
        if (!StillHere()) return;
        var deferred = _deferredDeleteRefresh;
        _deferredDeleteRefresh = 0;
        if (deferred == 2) _ = ViewModel.ReloadAsync();
        else if (deferred == 1) _ = ViewModel.BackgroundRefreshAsync();
    }

    /// <summary>
    /// 删除确认之后把这一件从主页上摘掉。三个删除入口 —— 删记录和库文件、删除记录及两端、服务器删除 ——
    /// 都走这一条路，交互反馈才一致（用户令 2026-11-03）。
    /// <para>
    /// <b>不重读整页。</b>重读会换掉整页海报、把阅读位置推回顶上，一次删除看起来像翻了一页；这里只让屏上
    /// 那几张卡淡出收拢，再从集合里摘掉。之后任何一次重读（定时检查、从别的页面回来、用户手动刷新）由
    /// <see cref="HomeViewModel.Remember"/> 记住的这一件滤掉，服务器元数据晚一步消失也不会把它带回来。
    /// </para>
    /// </summary>
    internal async Task RemoveAsync(EmbyItem removed)
    {
        // 先记住再等动画：动画中途离开这一页，重读也不该把它带回来。
        ViewModel.Remember(removed);

        var holds = new List<FocusWatch.RemovalHold>();
        try
        {
            foreach (var card in ViewModel.CardsOf(removed))
                if (PosterOf(card) is { } poster) holds.Add(poster.BeginRemoval());

            // 同一件可能同时挂在两排上（继续观看和最近添加），一起走完再一起摘。
            if (holds.Count > 0)
            {
                RemovalMotions++;
                var played = Task.WhenAll(holds.Select(hold => hold.Completion));
                if (!played.IsCompleted) await Task.WhenAny(played, Task.Delay(700));
            }
        }
        finally
        {
            foreach (var hold in holds) hold.Dispose();
        }

        var offset = Scroller.VerticalOffset;
        ViewModel.Remove(removed);

        // 内容真的短了一截时 ScrollView 会自己把偏移夹回可滚范围；除此之外一个像素都不动 ——
        // 用户令：删除之后保持当前页与滚动位置。
        if (Math.Abs(Scroller.VerticalOffset - offset) > 0.5)
            Scroller.ScrollTo(0, offset, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
    }

    /// <summary>自检用：真正起过几趟离场动画。它没涨就说明这条路上只剩集合删除，看不到任何反馈。</summary>
    internal int RemovalMotions { get; private set; }

    /// <summary>某张卡此刻在屏上的元素；被虚拟化掉的那几张没有容器，返回 null。</summary>
    private PosterCard? PosterOf(CardItem card)
    {
        for (var index = 0; index < HomeRows.Count; index++)
        {
            if (ShelfRepeater.TryGetElement(index) is not FrameworkElement row) continue;
            if (HomeFoldMotion.Find<ShelfStrip>(row)?.CardElement(card) is { } poster) return poster;
        }

        return null;
    }
}
