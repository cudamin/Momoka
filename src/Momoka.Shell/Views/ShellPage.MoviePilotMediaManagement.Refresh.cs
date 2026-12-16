using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.Playback;

namespace Momoka.Shell.Views;

public sealed partial class ShellPage
{
    /// <summary>
    /// 删除完成后的页面去处。删光主体：从详情页平滑回主页，等返回转场落定再走主页离场动画摘卡并记进
    /// <see cref="RemovedMedia"/>；仅删源文件：主体还在，平滑回首页但保留卡片；单集还有其他集时仍切到相邻集
    /// （用户确认 2026-12-16）。只删一版仍留在当前详情并重读（用户令 2026-11-05）。
    /// <para>
    /// 主页那一趟先不写 <see cref="RemovedMedia"/>：暖主页的后台核对若抢先按「已删」把正在飞／正在离场的卡片
    /// 撤掉，封面返回转场和离场动画都没有落点；摘卡由 <see cref="HomePage.RemoveAsync"/> 负责记住，之后的重读
    /// 才带走它。别的页面分支仍在重读前记住，服务器元数据晚一步消失也不会把它带回来；记忆只在进程内。
    /// </para>
    /// <para>
    /// 这一份单独成文件：<c>Momoka.TransferSubmissionTests</c> 只链接 <c>ShellPage.MoviePilotMediaManagement.cs</c>
    /// 来测提交与防重，那里没有主页、详情页和 Frame 的替身；刷新是真实页面的职责，由外壳探针验收。
    /// </para>
    /// </summary>
    private async Task RefreshAfterMoviePilotDeleteAsync(EmbyItem item,
        IReadOnlyCollection<string> removedPaths, bool subjectRemoved, bool sourceRemoved)
    {
        if (!subjectRemoved)
        {
            if (removedPaths.Count == 0)
            {
                if (sourceRemoved) await LeaveDetailAfterSourceDeleteAsync(item);
                return;
            }
            switch (ContentFrame.Content)
            {
                case DetailPage detail:
                    detail.ViewModel.RemoveLibraryFiles(item, removedPaths);
                    await detail.ViewModel.ReloadAsync();
                    break;
                case LibraryPage library:
                    await library.ViewModel.ReloadAsync();
                    break;
            }
            return;
        }
        var removed = _services?.GetRequiredService<RemovedMedia>();

        switch (ContentFrame.Content)
        {
            case HomePage home:
                await home.RemoveAsync(item);
                break;
            case DetailPage detail when detail.ViewModel.CurrentItem is { } current && RemovedMedia.Covers(item, current):
                if (item.IdentityKey == current.IdentityKey)
                {
                    var next = EpisodeNavigation.AfterRemoval(current, detail.ViewModel.Episodes
                        .Where(episode => episode.IdentityKey == current.IdentityKey || removed?.Hides(episode) != true).ToArray());
                    if (next is not null)
                    {
                        detail.ViewModel.Cancel();
                        removed?.Remember(item);
                        OpenItem(next);
                        break;
                    }
                }
                await ReturnHomeFromDetailAfterDeleteAsync(detail, item, removeCard: true);
                break;
            case DetailPage detail:
                removed?.Remember(item);
                await detail.ViewModel.ReloadAsync();
                break;
            case LibraryPage library:
                removed?.Remember(item);
                library.ViewModel.RememberRemoved(item);
                await library.ViewModel.ReloadAsync();
                break;
        }
    }

    /// <summary>仅删源文件：库文件仍在，主体不摘卡；单集有其他集时按既有规则切到相邻集，否则平滑回首页。</summary>
    private async Task LeaveDetailAfterSourceDeleteAsync(EmbyItem item)
    {
        if (ContentFrame.Content is not DetailPage detail) return;
        if (detail.ViewModel.CurrentItem is not { } current || !RemovedMedia.Covers(item, current)) return;
        if (item.Type == EmbyItemType.Episode && item.IdentityKey == current.IdentityKey)
        {
            var removed = _services?.GetRequiredService<RemovedMedia>();
            var next = EpisodeNavigation.AfterRemoval(current, detail.ViewModel.Episodes
                .Where(episode => episode.IdentityKey == current.IdentityKey || removed?.Hides(episode) != true).ToArray());
            if (next is not null)
            {
                detail.ViewModel.Cancel();
                OpenItem(next);
                return;
            }
        }
        await ReturnHomeFromDetailAfterDeleteAsync(detail, item, removeCard: false);
    }

    /// <summary>
    /// 详情页删除后回主页：历史里有主页就按返回走（暖恢复主页与滚动位置、可接封面返回转场），否则显式回主页
    /// 并抑制货架入场；两条路都推迟主页后台核对或冷重载，并把已经删掉的详情页从可返回／可前进的历史里清掉。
    /// 若未能落到主页且主体已删，仍兜底记进 <see cref="RemovedMedia"/>，避免已删条目被后续刷新带回。
    /// </summary>
    private async Task ReturnHomeFromDetailAfterDeleteAsync(DetailPage detail, EmbyItem item, bool removeCard)
    {
        var frame = ContentFrame;
        if (!ReferenceEquals(frame.Content, detail) || !ReturnToHome(frame) || frame.Content is not HomePage home)
        {
            if (removeCard) _services?.GetRequiredService<RemovedMedia>().Remember(item);
            return;
        }
        await home.AfterDeleteArrivalAsync(item, removeCard);
    }

    private bool ReturnToHome(Frame frame)
    {
        if (MoviePilotSearch.IsOpen) CloseMoviePilotSearch();
        for (var index = frame.BackStack.Count - 1; index >= 0; index--)
        {
            if (frame.BackStack[index].SourcePageType != typeof(HomePage)) continue;
            while (frame.BackStack.Count - 1 > index)
            {
                frame.BackStack.RemoveAt(frame.BackStack.Count - 1);
                if (_backTrails.Count > 0) _backTrails.RemoveAt(_backTrails.Count - 1);
            }
            var pending = frame.BackStack[index].Parameter as HomeRequest;
            if (pending is not null) pending.DeferRefresh = true;
            GoBack();
            if (frame.Content is not HomePage)
            {
                if (pending is not null) pending.DeferRefresh = false;
                return false;
            }
            // 返回把刚删掉的详情页放进了前进栈；它已经不存在，不能再让前进键翻回去。
            frame.ForwardStack.Clear();
            _forwardTrails.Clear();
            SyncChrome();
            return true;
        }
        OpenHome(suppressShelfEntrance: true, deferRefresh: true);
        if (frame.Content is not HomePage) return false;
        // 新走一趟主页会在返回栈顶压着刚删掉的详情页；摘掉它，返回键不回已删条目。
        if (frame.BackStack.Count > 0 && frame.BackStack[^1].SourcePageType == typeof(DetailPage))
        {
            frame.BackStack.RemoveAt(frame.BackStack.Count - 1);
            if (_backTrails.Count > 0) _backTrails.RemoveAt(_backTrails.Count - 1);
        }
        SyncChrome();
        return true;
    }
}
