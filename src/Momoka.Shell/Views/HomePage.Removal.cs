using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Momoka.Emby;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class HomePage
{
    // 删除后返回：封面返回与摘卡完成前不启动后台核对，交由 AfterDeleteArrivalAsync 收尾。
    private bool _refreshAfterDeleteReturn;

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
    /// 主页恢复出卡片后再走同一套离场动画把这一件摘掉；最后才启动被推迟的后台核对。已经离页或换了页时
    /// 只做安全清理，不再动卡片。
    /// </summary>
    internal async Task AfterDeleteArrivalAsync(EmbyItem removed, bool removeCard)
    {
        if (Frame is { } frame && CardDetailTransition.Returning(frame))
        {
            for (var waited = 0; waited < 1500 && CardDetailTransition.Returning(frame); waited += 16)
                await Task.Delay(16);
        }
        if (!IsLoaded)
        {
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            RoutedEventHandler? handler = null;
            handler = (_, _) => { Loaded -= handler; loaded.TrySetResult(); };
            Loaded += handler;
            if (IsLoaded) { Loaded -= handler; loaded.TrySetResult(); }
            await loaded.Task;
        }
        if (!_released && ReferenceEquals(Frame?.Content, this))
        {
            UpdateLayout();
            if (removeCard) await RemoveAsync(removed);
        }
        if (_refreshAfterDeleteReturn)
        {
            _refreshAfterDeleteReturn = false;
            if (!_released && ReferenceEquals(Frame?.Content, this)) _ = ViewModel.BackgroundRefreshAsync();
        }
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

        var posters = new List<PosterCard>();
        foreach (var card in ViewModel.CardsOf(removed))
            if (PosterOf(card) is { } poster) posters.Add(poster);
        if (posters.Count > 0) RemovalMotions++;

        // 同一件可能同时挂在两排上（继续观看和最近添加），一起走完再一起摘。
        if (posters.Count > 0)
        {
            var played = Task.WhenAll(posters.Select(poster => poster.PlayRemovalAsync()));
            await Task.WhenAny(played, Task.Delay(700));
        }

        // 动画把不透明度留在 0 上；容器会被回收给下一张卡，先还原再摘，免得下一张卡带着透明的底上来。
        foreach (var poster in posters) poster.ResetRemoval();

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
