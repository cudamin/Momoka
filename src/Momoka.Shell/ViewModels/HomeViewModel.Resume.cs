using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Localization;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

public sealed partial class HomeViewModel
{
    // 聚合主页只重读命中账号。另一账号同时整理记录时，两趟核对不应互相取消。
    private readonly Dictionary<string, LoadGeneration> _resumeReads = new(StringComparer.Ordinal);

    private void CancelResumeReads()
    {
        foreach (var read in _resumeReads.Values) read.Dispose();
        _resumeReads.Clear();
    }

    internal async Task RefreshResumeAsync(CardItem command, Func<CardShelf, CardItem, CancellationToken, Task> leaving)
    {
        if (!Live || command.Scope is not { IsAvailable: true } source || ResumeShelf() is not { } shelf
            || !Visible(HomeLayout.Resume)) return;
        var target = shelf.Cards.FirstOrDefault(card => card.Item.IdentityKey == command.Item.IdentityKey
            && ReferenceEquals(card.Scope?.UserStateOwner, source.UserStateOwner));
        if (target is null) return;

        if (!_resumeReads.TryGetValue(source.Key, out var read)) _resumeReads.Add(source.Key, read = new());
        var token = read.Begin();
        bool Current() => read.IsCurrent(token) && Live && target.IsCurrent && ReferenceEquals(ResumeShelf(), shelf)
            && shelf.Cards.Contains(target);
        try
        {
            var result = await source.ExecuteAsync((client, ct) => client.GetResumeAsync(ShelfSize, ct), token).ConfigureAwait(true);
            if (!Current()) return;
            var fresh = WithoutMusic(Visible(HomeLayout.Resume, result));
            if (!fresh.Any(item => item.IdentityKey == target.Item.IdentityKey))
            {
                await leaving(shelf, target, token).ConfigureAwait(true);
                if (!Current()) return;
                // 先移走这一格，让后面的容器顺次前移。不能把每一张邻卡拆下再插回。
                target.AbandonPoster();
                shelf.Cards.Remove(target);
            }

            // 只替换该来源原有的槽位，其他账号维持相对位置。若服务器仍返回目标，照常更新其展示数据。
            var next = new List<EmbyItem>();
            var index = 0;
            foreach (var existing in shelf.Cards)
            {
                if (existing.Scope?.Key != source.Key) next.Add(existing.Item);
                else if (index < fresh.Count) next.Add(fresh[index++]);
            }
            next.AddRange(fresh.Skip(index));
            shelf.Apply(next, ShelfSubtitle(HomeLayout.Resume), ShelfTitle(HomeLayout.Resume));
            // 首次加载的其他来源可能仍在路上。让本次核对替换该分片，避免整排收尾复活旧记录。
            if (_readingResume is { } loading && ReferenceEquals(loading.Shelf, shelf))
                for (var i = 0; i < _sources.Count; i++)
                    if (ReferenceEquals(_sources[i].UserStateOwner, source.UserStateOwner)) loading.Parts[i] = fresh;
            ReconcileRows();
            Subheading = LoadedCount == 0 ? null : UiText.Format("{0} 项", LoadedCount);
            CaptureSnapshot();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (Current()) Report(UiText.Translate("继续观看"), error);
        }
    }

    private RowRead? _readingResume;
}
