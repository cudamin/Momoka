using CommunityToolkit.Mvvm.Input;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Shell.Services;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

// 命令：播放/从头播放、已观看、收藏、打开标题与卡片、删除后的重读。

public sealed partial class DetailViewModel : PageViewModel
{
    // ---------------------------------------------------------------- 命令

    [RelayCommand(CanExecute = nameof(CanPlay))]
    private Task PlayAsync() => StartAsync(fromStart: false);

    /// <summary>
    /// 从头开始. 2026-11-14 起它不再是一颗单独的键（用户令「把从头开始按钮折叠进更多按钮」）：
    /// 有断点时详情页的「更多」菜单把它摆到「继续播放」下面，动作仍是这一支。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPlay))]
    private Task RestartAsync() => StartAsync(fromStart: true);

    private async Task StartAsync(bool fromStart)
    {
        if (!CanPlay || _actions is null || PlayTarget is not { } target) return;
        if (SelectedSource is { } selected && !Sources.Contains(selected)) return;

        var version = _versions.FirstOrDefault(version => ReferenceEquals(version.Source, SelectedSource?.Source));
        target = version?.Item ?? target;
        var sameSource = target.Source?.Key == _scope?.Key;

        // Emby 的 Trailer channel 把整支预告存成 YouTube 地址；播放键走 Momoka 内的官方播放窗，
        // 走 mpv 只会拿到 YouTube 的网页字节。登录态与详情页右上角的预览共用。
        if (target.Type is EmbyItemType.Trailer or EmbyItemType.Video
            && TrailerPreview.YouTubeId(target.DefaultMediaSource?.Path) is { } youTubeId)
        {
            _actions.OpenYouTubeTrailer(youTubeId, string.IsNullOrWhiteSpace(target.Name) ? "YouTube 预告" : target.Name);
            return;
        }

        var parent = version?.Parent ?? (sameSource && target.Type == EmbyItemType.Episode
            && _detail is { Type: EmbyItemType.Series or EmbyItemType.Season }
            ? _detail
            : null);
        var episodes = sameSource ? _episodes : null;

        // No source at all is still playable: the player asks the server for one itself, and refusing
        // here would turn a server that reports its files late into a button that does nothing.
        if ((SelectedSource?.Source ?? target.DefaultMediaSource) is not { } source)
        {
            var intent = new PlaybackChoice(null, null, null, SelectedSubtitle?.Disable == true,
                fromStart || !Settings.Playback.ResumeFromSavedPosition ? 0 : target.ResumeTicks);
            await _actions.PlayAsync(target, parent, intent, episodes).ConfigureAwait(true);
            return;
        }

        var start = fromStart || !Settings.Playback.ResumeFromSavedPosition ? 0 : target.ResumeTicks;
        var choice = new PlaybackChoice(source, SelectedAudio?.Stream?.Index, SelectedSubtitle?.Stream?.Index,
            SelectedSubtitle?.Disable == true, start);

        await _actions.PlayAsync(target, parent, choice, episodes).ConfigureAwait(true);
    }

    // 只有本页按钮命令发出确认。菜单、初次加载和同条目副本都只会更新属性。
    internal event Action<CardAction, bool>? StateConfirmed;

    private Action CaptureStateFeedback(CardAction action, EmbyItem item)
    {
        var lifetime = _lifetime;
        var identity = item.IdentityKey;
        var account = _session?.Account;
        var compact = IsCompact;
        return () =>
        {
            if (Attached && lifetime == _lifetime && ReferenceEquals(item, _detail) && identity == item.IdentityKey
                && ReferenceEquals(account, _session?.Account) && compact == IsCompact)
                StateConfirmed?.Invoke(action, compact);
        };
    }

    private void StateWriteFailed(Exception error, string failure)
    {
        if (error is EmbyUnreachableException)
            _actions?.Notify(UiText.Translate("未能确认保存结果，请刷新后核对"), InfoBarSeverity.Warning);
        else
            _actions?.Notify($"{failure}：{Failure.Describe(error)}", InfoBarSeverity.Error);
    }

    [RelayCommand(CanExecute = nameof(CanToggleWatched))]
    private async Task ToggleWatchedAsync()
    {
        if (!CanAct || _detail is not { } item) return;
        var played = item.IsWatched;
        var feedback = CaptureStateFeedback(CardAction.Watched, item);
        var lifetime = _lifetime;
        var scope = _scope!;
        var card = _subjectStateCard!;
        var order = card.UserStateOrder;
        var change = order.BeginWatched(!played);

        try
        {
            var response = await scope.ExecuteAsync((client, token) => played
                    ? client.MarkUnplayedAsync(item.Id, token)
                    : client.MarkPlayedAsync(item.Id, token), CancellationToken.None)
                .ConfigureAwait(true);

            if (!scope.IsAvailable) return;
            if (order.Apply(change, card.Item.UserData, response) is not { } confirmed) return;
            var before = card.Watched;
            card.ApplyUserState(confirmed, watched: true);
            if (before != card.Watched && card.Watched != played) feedback();

            // 标记为已看（played 为 false 的那一次）还要替服务器补报一趟播放停止，位置按用户令报 100%，好让
            // 服务器上那条通知立刻把 playback.stop 转发出去（用户令 2026-10-09，见 IShellActions.ReportMarkedWatched）。
            // 反过来「标记未观看」不是「看完了」，不报。
            if (!played && card.Watched) _actions?.ReportMarkedWatched(item);

            // Re-read rather than flipped locally: marking a season watched moves every episode's tick
            // and the show's unplayed count with it, and only the server knows what it did.
            if (Attached && lifetime == _lifetime && ReferenceEquals(item, _detail) && scope.IsAvailable)
                await LoadAsync(scope.Connection.Capabilities.UsesNativeLayout || scope.Connection.Capabilities.UsesSectionCatalog
                    ? "观看状态已保存，但刷新详情失败" : null).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (Attached && lifetime == _lifetime) StateWriteFailed(error, "更新观看状态失败");
        }
        finally { order.Complete(change); }
    }

    [RelayCommand(CanExecute = nameof(CanFavorite))]
    private async Task ToggleFavoriteAsync()
    {
        // 旧命令可绕过 CanExecute；详情尚未换完时，也不能拿旧条目 ID 借新来源写入。
        if (!CanFavorite || _detail is not { } item) return;
        var favorite = item.UserData?.IsFavorite == true;
        var feedback = CaptureStateFeedback(CardAction.Favorite, item);
        var lifetime = _lifetime;
        var scope = _scope!;
        var card = _subjectStateCard!;
        var order = card.UserStateOrder;
        var change = order.BeginFavorite(!favorite);

        try
        {
            var response = await scope.ExecuteAsync(
                    (client, token) => client.SetFavoriteAsync(item.Id, !favorite, token), CancellationToken.None)
                .ConfigureAwait(true);

            // One flag, flipped where it is kept. 观看状态 above re-reads the item because the server moves
            // other things with it; 收藏 moves nothing — and a reload here cost the page its artwork, its
            // 演职人员 row and its 更多类似 row, all re-fetched to answer a question the click already
            // answered. The item's own copy is updated too, so the next click reads the current value.
            if (!scope.IsAvailable) return;
            if (order.Apply(change, card.Item.UserData, response) is not { } confirmed) return;
            var before = card.IsFavorite;
            card.ApplyUserState(confirmed, watched: false);
            _actions?.RefreshFavorites(item);
            if (!Attached || lifetime != _lifetime || !ReferenceEquals(item, _detail)) return;
            Favorite = confirmed.IsFavorite;
            if (before != Favorite && Favorite != favorite) feedback();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (Attached && lifetime == _lifetime) StateWriteFailed(error, "更新收藏失败");
        }
        finally { order.Complete(change); }
    }

    [RelayCommand]
    private void ToggleOverview() => Expanded = !Expanded;

    /// <summary>
    /// The headline on an episode page — 「99.9 刑事专业律师」 above 「S02E07 - …」 — opens 那部剧自己的页面.
    /// Where that goes is <see cref="ItemDetail.TitleTarget"/>'s decision; this only hands it to the
    /// shell, the same way a card click does. 季页面不从这儿进（见那边的注），它的入口是剧页面上
    /// 「全部剧季」那一格。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanOpenTitle))]
    private void OpenTitle()
    {
        if (TitleLink is { } link) _actions?.OpenItem(link);
    }

    // ---------------------------------------------------------------- 导航

    /// <summary>
    /// An episode card opens that episode's own page; a face opens what that person is in. Both go
    /// through the shell, which is the one place the 「detail page, person, or another grid」 choice is
    /// made — this page used to make the person half of that choice again for itself, and now that the
    /// shell knows a person is not a folder there is no reason for two copies of the answer.
    /// </summary>
    internal void OpenCard(CardItem card)
    {
        if (!Attached || card.Item.IsDisplayOnly) return;
        if (card.Scope?.Key != _scope!.Key) return;
        _actions?.OpenItem(card.Item);
    }

    /// <summary>
    /// Opens the first card in 单集, the same way a click on it would. For the startup self-check, whose
    /// walk arrives here off a library row — a show, on any TV library — while 媒体信息 only exists one page
    /// further in, on the episode's own. Null when this page has no episode strip to click.
    /// </summary>
    internal EmbyItem? OpenFirstEpisode()
    {
        if (!Attached || EpisodeShelf is not { } shelf) return null;
        var index = _shownEpisodes.FindIndex(item => item.Type == EmbyItemType.Episode);
        if (index < 0 || index >= shelf.Cards.Count) return null;
        var card = shelf.Cards[index];

        OpenCard(card);
        return card.Item;
    }

    /// <summary>
    /// A full-detail More menu owns a temporary card. Keep only that episode's shelf card alive so its
    /// confirmed state group still updates the deferred DTO after the menu and its card are released.
    /// </summary>
    internal void EnsureCurrentEpisodeCard()
    {
        if (!Attached || _detail?.Type != EmbyItemType.Episode || EpisodeShelf is not { } shelf) return;
        var identity = _detail.IdentityKey;
        var index = _shownEpisodes.FindIndex(item => item.IdentityKey == identity);
        if (index >= 0 && index < shelf.Cards.Count) _ = shelf.Cards[index];
    }

    /// <summary>What a context menu calls after it has changed something on the server.</summary>
    internal void Reload()
    {
        // The version command removes only a confirmed deleted file from its captured DTO. Refresh
        // local pickers immediately; a failed GET must not leave that vanished version executable.
        if (Attached && _scope!.Connection.Capabilities.UsesNativeLayout && PlayTarget is { } target
            && _versions.Any(version => ReferenceEquals(version.Item, target) && !target.MediaSources.Contains(version.Source)))
            ShowTarget(target);
        _ = LoadAsync();
    }

    /// <summary>Capture a successful delete callback for this visit, not whichever detail is open later.</summary>
    internal Action<CardItem> CaptureRemoval()
    {
        var lifetime = _lifetime;
        var source = _scope?.Key;
        var itemId = _seed?.Id;
        return removed =>
        {
            if (!Attached || lifetime != _lifetime || source != _scope?.Key
                || removed.Scope?.Key != source || !removed.IsCurrent) return;
            if (removed.Item.Id != itemId) { Remove(removed); return; }

            // A confirmed subject deletion is not an ordinary failed refresh. End all target/version
            // owners before clearing their data, so a late read cannot restore executable old media.
            _deletedItems.Add(removed.Item.Id);
            ClearDeletedSubject();
        };
    }

    private void ClearDeletedSubject()
    {
        Cancel();
        _detail = _seed = null;
        PlayTarget = null;
        ShowTarget(null);
        TitleLink = null;
        _episodes.Clear();
        _shownEpisodes.Clear();
        Seasons.Clear();
        SelectedSeason = _loadedSeason = null;
        EpisodeShelf?.Clear();
        SeasonShelf?.Clear();
        CastShelf?.Clear();
        SimilarShelf?.Clear();
        AnnounceShape();
        IsReady = true;
        Notify(UiText.Translate("条目已删除"),
            UiText.Translate("此条目已从服务器移除，请返回媒体库查看其它内容。"), InfoBarSeverity.Informational);
    }

    internal Action CaptureReload()
        => CaptureReloadFor(_detail);

    internal Action CaptureCardReload(EmbyItem item) => CaptureReloadFor(item);

    private Action CaptureReloadFor(EmbyItem? item)
    {
        var lifetime = _lifetime;
        var source = _scope?.Key;
        var beforeSources = item?.MediaSources.Select(media => media.Id).ToArray() ?? [];
        return () =>
        {
            if (!Attached || lifetime != _lifetime || source != _scope?.Key || item is null
                || item.Source?.Key != source) return;
            if (_detail?.Id != item.Id) { Reload(); return; }
            // A normal same-ID read may have replaced the DTO while the delete dialog was open.
            // Compare the captured source list to the confirmed command's edited DTO and apply only
            // removed file IDs to this still-owned subject, including late version/detail reads.
            if (_scope!.Connection.Capabilities.UsesNativeLayout)
            {
                foreach (var id in beforeSources.Except(item.MediaSources.Select(media => media.Id), StringComparer.Ordinal))
                    if (id.Length > 0) _deletedSourceIds.Add(id);
                _detail.MediaSources.RemoveAll(media => _deletedSourceIds.Contains(media.Id));
                // Menu entries belong to all discovered sources, not just the selected play target.
                // Remove only this subject's confirmed file IDs and preserve a selected valid copy.
                _versionLoad?.Cancel();
                _versionGeneration++;
                var discarded = _versions.Where(version => version.Item.Id == item.Id && version.Item.Source?.Key == source
                    && _deletedSourceIds.Contains(version.Source.Id)).ToArray();
                _versions = _versions.Except(discarded).ToArray();
                foreach (var row in Sources.Where(row => discarded.Any(version => ReferenceEquals(version.Source, row.Source))).ToArray())
                    Sources.Remove(row);
                if (SelectedSource is { } selected && !Sources.Contains(selected))
                    SelectedSource = Sources.FirstOrDefault();
                if (PlayTarget is { } target && target.Id == item.Id && target.Source?.Key == source)
                {
                    target.MediaSources.RemoveAll(media => _deletedSourceIds.Contains(media.Id));
                    if (_deletedSourceIds.Count > 0 && target.MediaSources.Count == 0) PlayTarget = null;
                }
                ShowSource(SelectedSource?.Source);
            }
            Reload();
        };
    }

    /// <summary>封面删除只移除受影响的卡片；播放目标若被删除，再读取剩余单集的目标。</summary>
    internal void Remove(CardItem removed) => _ = RemoveAsync(removed);

    private bool WasDeleted(EmbyItem item) => _removed?.Hides(item) == true || _deletedItems.Contains(item.Id)
        || item.ParentId is { } parent && _deletedItems.Contains(parent)
        || item.SeriesId is { } series && _deletedItems.Contains(series)
        || item.SeasonId is { } season && _deletedItems.Contains(season);

    private bool SourceWasDeleted(MediaSource source) => _deletedSourceIds.Contains(source.Id)
        || source.Path is { Length: > 0 } path && _deletedSourcePaths.Any(deleted => MoviePilotTransfer.SamePath(deleted, path));

    /// <summary>删除一个库文件版本时保留主体，只撤已确认路径及其旧下拉入口，晚到响应也不能恢复它。</summary>
    internal void RemoveLibraryFiles(EmbyItem item, IReadOnlyCollection<string> removedPaths)
    {
        if (!Attached || removedPaths.Count == 0 || item.Source?.Key != _scope?.Key
            || _detail is not { } detail || detail.Id != item.Id || detail.Source?.Key != _scope?.Key) return;
        foreach (var path in removedPaths.Where(path => !string.IsNullOrWhiteSpace(path))) _deletedSourcePaths.Add(path);
        if (_deletedSourcePaths.Count == 0) return;
        _versionLoad?.Cancel();
        _versionGeneration++;
        detail.MediaSources.RemoveAll(SourceWasDeleted);
        var discarded = _versions.Where(version => version.Item.Id == detail.Id && version.Item.Source?.Key == _scope?.Key
            && SourceWasDeleted(version.Source)).ToArray();
        _versions = _versions.Except(discarded).ToArray();
        foreach (var row in Sources.Where(row => discarded.Any(version => ReferenceEquals(version.Source, row.Source))).ToArray())
            Sources.Remove(row);
        if (PlayTarget is { } target && target.Id == detail.Id && target.Source?.Key == _scope?.Key)
        {
            target.MediaSources.RemoveAll(SourceWasDeleted);
            if (target.MediaSources.Count == 0) PlayTarget = null;
        }
        if (SelectedSource is { } selected && !Sources.Contains(selected)) SelectedSource = Sources.FirstOrDefault();
        ShowSource(SelectedSource?.Source);
        NotifyActionAvailability();
    }

    internal async Task RemoveAsync(CardItem removed)
    {
        if (!Attached || !removed.IsCurrent) return;
        if (_detail is { } subject && removed.Scope?.Key == _scope?.Key && RemovedMedia.Covers(removed.Item, subject))
        {
            _deletedItems.Add(removed.Item.Id);
            ClearDeletedSubject();
            return;
        }
        CardShelf?[] shelves = [EpisodeShelf, SeasonShelf, SimilarShelf];
        if (!shelves.Any(shelf => shelf?.Cards.Contains(removed) == true)) return;
        _deletedItems.Add(removed.Item.Id);
        // 推荐卡不参与单集或播放目标时，只移除推荐；不能撤销仍在读取的剧季或补选目标。
        if (!_episodes.Any(WasDeleted) && !Seasons.Any(WasDeleted) && (PlayTarget is null || !WasDeleted(PlayTarget)))
        {
            if (SimilarShelf is { } similar)
                similar.Cards.RemoveWhere(WasDeleted);
            return;
        }
        bool Deleted(EmbyItem item) => WasDeleted(item);
        var token = BeginLoad();
        try
        {
            if (!IsCurrent(token)) return;
            // Collection notifications can move the strip's leading index immediately. Publish the
            // matching business index first so that callback cannot read the deleted season's DTO.
            _episodes.RemoveAll(Deleted);
            _shownEpisodes.RemoveAll(Deleted);
            foreach (var shelf in shelves.OfType<CardShelf>())
            {
                shelf.Cards.RemoveWhere(Deleted);
                if (!IsCurrent(token)) return;
            }
            _syncingSeason = true;
            try
            {
                foreach (var season in Seasons.Where(Deleted).ToArray()) Seasons.Remove(season);
                if (SelectedSeason is { } selected && Deleted(selected)) SelectedSeason = ItemDetail.PickSeason(Seasons);
            }
            finally { _syncingSeason = false; }

            if (_loadedSeason is { } loaded && Deleted(loaded) || SelectedSeason is { } picked && !ReferenceEquals(picked, _loadedSeason))
            {
                _loadedSeason = null;
                PlayTarget = null;
                ShowTarget(null);
                if (SelectedSeason is { } next) await LoadEpisodesAsync(next, retarget: true, token).ConfigureAwait(true);
            }
            else
            {
                if (PlayTarget is { } target && Deleted(target))
                {
                    PlayTarget = null;
                    ShowTarget(null);
                }
                if (_detail?.Type is EmbyItemType.Series or EmbyItemType.Season
                    && PlayTarget is null
                    && ItemDetail.PickEpisode(
                        _episodes, _detail.Type == EmbyItemType.Series ? null : _loadedSeason) is { } next)
                    await ApplyPlayTargetAsync(next, token).ConfigureAwait(true);
            }
            if (IsCurrent(token) && _detail is { } detail && EpisodeShelf is { } episodes)
                episodes.Title = ItemDetail.EpisodeHeading(ItemDetail.EpisodeScope(detail, _loadedSeason).SeasonName);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (IsCurrent(token)) _actions?.Notify($"更新删除后的单集失败：{Failure.Describe(error)}", InfoBarSeverity.Error);
        }
        finally { EndLoad(token); }
    }
}
