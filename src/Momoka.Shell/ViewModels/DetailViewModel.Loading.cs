using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Services;
using Momoka.Shell.Localization;
using Momoka.Shell.Services;
using Momoka.Shell.Views;

namespace Momoka.Shell.ViewModels;

// 数据载入：把服务器条目写进页面、读取季/集/相似推荐与播放落点。

public sealed partial class DetailViewModel : PageViewModel
{
    /// <summary>
    /// 头两行：这一页最大的那行字，以及它底下那一行。
    /// <para>
    /// 季页自 2026-11-02 起和单集页反过来（用户令「把季页面的剧名和季度的字体大小还有位置互换」）：
    /// 大标题写剧名、点得回剧页面，第二行写季名；类型仍走第三行（图三那一条）。其余页面照旧 ——
    /// 单集页标题写剧名、第二行写集号与集名，电影和剧的标题写自己、第二行是类型。
    /// </para>
    /// </summary>
    private void ApplyHeading(EmbyItem item)
    {
        Title = item.Type == EmbyItemType.Season && item.SeriesName is { Length: > 0 } series
            ? series
            : ItemDetail.Title(item);
        TitleLink = ItemDetail.TitleTarget(item);
        Subline = item.Type == EmbyItemType.Season ? item.Name : ItemDetail.Subline(item);
        SublineGenres = ItemDetail.SublineGenres(item);
        HeaderFacts = ItemDetail.HeaderFacts(item);
    }

    /// <summary>
    /// 评分那几件（两格分数、自检读数）都在这一处写 —— 条目回来时写自己，季页的剧集那一层回来后再写一遍。
    /// </summary>
    private void ApplyScore(EmbyItem item)
    {
        var community = ItemScore.Community(item);
        var critic = ItemScore.Critic(item);
        CommunityScore = community.Text;
        CriticScore = critic.Text;
        CommunityBadge = community;
        CriticBadge = critic;
        ScoreFacts = $"CommunityRating={Describe(item.CommunityRating)}"
            + $"，CriticRating={Describe(item.CriticRating)}"
            + $"，ProviderIds={(item.ProviderIds.Count == 0 ? "空" : string.Join('/', item.ProviderIds.Keys))}";
    }

    /// <summary>
    /// 季页的剧集那一层到了：大标题、可点的剧名、类型和事实行改用剧的数据。季自己的类型、评分、年份
    /// 往往都是空的，而用户要的图三那一行说的正是这部剧（2026-11-02「给季页面补上图三哪些」）。
    /// <para>
    /// 只改这几样，季自己的简介、演职人员、单集和季号都不动 —— 这一页讲的仍是这一季。
    /// </para>
    /// </summary>
    private void ApplySeasonSeries(EmbyItem series)
    {
        if (!IsSeasonPage) return;

        Title = series.Name;
        TitleLink = new EmbyItem
        {
            Id = series.Id,
            Source = series.Source,
            Name = series.Name,
            Type = EmbyItemType.Series,
            IsStub = true
        };
        SublineGenres = ItemDetail.SublineGenres(series);
        ApplyScore(series);
        Facts = ItemDetail.Facts(series, includeStudio: false);
        // 悬浮栏那一行的前一段仍是季名（Subline），其余四样换用这部剧的 —— 季自己的类型、评分、年份常常是空的。
        HeaderFacts = ItemDetail.HeaderFacts(series, Subline);
    }

    /// <summary>
    /// 季页背后那部剧，为图三那一行和可点的剧名取一趟。剧集那一层可能已经在缓存里（从集页退回来、
    /// 或同一页重读）就直接用；取失败当没有，季页少一行事实，不影响这一页的其余内容。
    /// </summary>
    private async Task LoadSeasonSeriesAsync(EmbyItem season, CancellationToken token)
    {
        if (!Attached || season.Type != EmbyItemType.Season || season.SeriesId is not { Length: > 0 } seriesId)
            return;

        if (_show is { } cached && cached.Id == seriesId)
        {
            ApplySeasonSeries(cached);
            return;
        }

        try
        {
            var series = await _scope!
                .ExecuteAsync((client, ct) => client.GetItemAsync(seriesId, ct), token).ConfigureAwait(true);
            if (!IsCurrent(token) || !IsSeasonPage) return;

            _show = series;
            ApplySeasonSeries(series);
            RefreshOtherInfo();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"季页取剧集那一层失败（{season.Name}）：{error.Message}");
        }
    }

    /// <summary>
    /// Everything the item itself says, before anything else is fetched. Also the reset: every list and
    /// every string that belongs to the previous item is cleared here rather than left to whichever
    /// later step happens to overwrite it.
    /// </summary>
    private void Apply(EmbyItem item)
    {
        ObserveSubjectState(item);
        if (item.Id == _seed?.Id && item.Source?.Key == _scope?.Key)
            item.MediaSources.RemoveAll(SourceWasDeleted);
        // 这一趟要不要重取那四张图：<see cref="Preview"/> 刚用卡片那一份起过一次，而完整条目回来时那几个图片标签
        // 通常一个字都没变 —— 那时候整批留着。重取的代价不是一次下载（缓存都在），是屏上的图先被清空再回来，
        // 也就是点一张封面进来看见的那一次闪。
        // 封面另加一句：集页那一格借的是剧集那一层的海报，而「这部剧是谁」可能这一趟才问出来（见 SameCoverSource）。
        var keepArtwork = ItemArtwork.SamePictures(_detail, item) && ItemArtwork.SameCoverSource(_detail, item);

        // 上一页那部剧只在还是同一部剧时留着（同一页的重新读取省一趟）：单集和季都认同一个 SeriesId ——
        // 季页的头几行同样要这部剧（见 LoadSeasonSeriesAsync）。换集、换剧、回电影页都作废。
        if (_show is { } show
            && (item.Type is not (EmbyItemType.Episode or EmbyItemType.Season) || show.Id != item.SeriesId))
            _show = null;

        _detail = item;
        _loadedSeason = null;
        _episodes.Clear();
        _shownEpisodes.Clear();
        _infoEpisode = null;
        _infoSource = null;

        NavigationTiming.Mark("announce-begin");
        AnnounceShape();
        NavigationTiming.Mark("announce-end");

        EpisodeFocus = 0;

        EpisodeShelf?.Clear();
        CastShelf?.Clear();
        SeasonShelf?.Clear();
        SimilarShelf?.Clear();
        Seasons.Clear();

        Expanded = false;
        OverviewTrimmed = false;

        ApplyHeading(item);
        // 「显示的评分」直接画服务器给的那两个数（2026-10-16 起不再有「评分来源」可选）。规则在 Core（ItemScore）：
        // 两槽各画各的、各自怎么格式化、哪一槽没有分收哪一格，都是有唯一正确答案的判断，而错起来屏上只是一个
        // 看着挺正常的数。
        ApplyScore(item);
        Facts = ItemDetail.Facts(item, includeStudio: false);
        Directors = ItemDetail.Directors(item);
        Overview = ItemDetail.Prose(item.Overview) is { Length: > 0 } prose ? prose : UiText.Translate("暂无简介。");

        Watched = item.IsWatched;
        Favorite = item.UserData?.IsFavorite == true;

        // 图留着的那一档连这些一起留着：海报到手时 FitStill 已经把它们按图收窄过，写回上限就是把那一格重新
        // 撑开一次，屏上是海报周围凭空多出一条边再收回去。（上限盒本身是定值，所以这里不写死两个数，交给
        // FitStill 算 —— 集页那一页的盒子将来要改，改的也只是它自己那对常量。）
        if (!keepArtwork)
        {
            _stillPixels = null;
            _cornerPixels = null;
            _stillColorPixels = null;
            OnPropertyChanged(nameof(StillColorPixels));
            RefitArtwork();
        }

        // 再问一遍，因为完整条目才是权威的那一份 —— 列表上的条目偶尔比它少几个标签。多数时候两次的答案一样，
        // 于是这一句什么也不改：生成的 setter 只在值真变了的时候才通知。
        HeroArt = SpreadsBackdrop(item);

        // 图一样就整批留着，连正在飞的那一趟一起（Fresh 比的是「要画的还是这批图」而不是「还是同一个对象」，
        // 所以卡片那一份起的解码回来照样贴得上）。不一样才清空重取 —— 换季、翻页、或者服务器上换过图。
        if (!keepArtwork)
        {
            HeroImage = null;
            StillImage = null;
            PlateImage = null;
            CornerImage = null;
            CornerHeight = 0;
            FooterImage = null;
            FooterPick = null;

            // 裁切模糊的原料和档位跟着这一批图一起作废：在路上的重糊回来时生代号对不上，自己会扔。
            _heroPixels = null;
            _heroBlurRadius = -1;
            _heroBlurGeneration++;
            _heroRendering = false;

            _art?.Cancel();
            _art?.Dispose();
            _art = new CancellationTokenSource();
            _artStarts++;
            _ = LoadArtworkAsync(item, _art);
        }

        FillCast(item);

        var knownSourceRemoved = (_deletedSourceIds.Count > 0 || _deletedSourcePaths.Count > 0) && item.Id == _seed?.Id
            && item.Source?.Key == _scope?.Key && item.MediaSources.Count == 0;
        PlayTarget = item.IsPlayable && !knownSourceRemoved ? item : null;
        ShowTarget(PlayTarget);

        // 放在最后：它读的是刚写好的 _detail，而 _show 可能早在取图那一趟就已经回来了。
        RefreshOtherInfo();

        _actionsReady = true;
        _trailersReady = true;
        _extrasReady = true;
        OnPropertyChanged(nameof(TrailerVisibility));
        OnPropertyChanged(nameof(TailMinHeight));
        OnPropertyChanged(nameof(TrailerButtonVisibility));
        OnPropertyChanged(nameof(ExtraVisibility));
        NotifyActionAvailability();
        NavigationTiming.Mark("actions-ready");
    }

    /// <summary>
    /// 演职人员那一排：按「隐藏没有封面的演职人员」筛一遍再交给货架。设置现读，不留快照 —— 设置页在另一个
    /// 窗口里改完，这一页也要跟着变（<see cref="RefreshCast"/>）。
    /// </summary>
    private void FillCast(EmbyItem item)
    {
        _castPortraitsOnly = Settings.Ui.HideCastWithoutPortrait;
        CastShelf?.Fill(ItemDetail.Cast(item, portraitsOnly: _castPortraitsOnly)
            .Select(credit => (credit.Card, (string?)credit.Credit)));
    }

    /// <summary>
    /// 「隐藏没有封面的演职人员」改了之后重排那一排，不等退出重进。只在这一项真变了的时候动手：外壳把同一句
    /// 通知发给每一处订阅方，而改配色、改卡片次序都不该让四十张头像重新造一遍。条目还没回来时什么也不做 ——
    /// <see cref="Apply"/> 会按当时的值造好。
    /// </summary>
    internal void RefreshCast()
    {
        if (_detail is not { } item) return;
        if (_castPortraitsOnly == Settings.Ui.HideCastWithoutPortrait) return;
        FillCast(item);
    }

    /// <summary>
    /// Fills in everything that describes the file 播放 would start: the 媒体源 picker, the two track
    /// pickers, the video line and the 媒体信息 panel. Null clears all of it — a show is not a file.
    /// <para>
    /// The last two lines are what replaces the 「are we the ones assigning this?」 flag the page used to
    /// keep. <see cref="ShowSource"/> has to run exactly once, and the generated setter raises its
    /// changed handler only when the value actually differs; so assigning a row the picker already holds
    /// would silently skip the work, and assigning a different one would do it twice if this method did
    /// it as well. Asking which case this is settles both, and the comparison is the same
    /// <c>EqualityComparer&lt;T&gt;.Default</c> the generated setter itself uses.
    /// </para>
    /// </summary>
    private void ShowTarget(EmbyItem? target)
    {
        _versionLoad?.Cancel();
        var generation = ++_versionGeneration;
        _versions = MediaVersionDiscovery.Local(target);
        Sources.Clear();

        if (target is null)
        {
            SelectedSource = null;
            ShowSource(null);
            return;
        }

        foreach (var version in _versions) Sources.Add(new SourceRow(version.Source, version.LabelFor(MediaVersionDiscovery.HasMultipleServers(_session!.Sources))));

        // 默认预选哪一版：多版本时按视频文件名筛选规则挑（单版本／没规则时就是服务器第一版，同从前）。
        var rules = Attached ? Settings.Playback.VideoFileRules : null;
        var wanted = MediaVersionSwitch.Preferred(target, rules) ?? target.DefaultMediaSource ?? target.MediaSources.FirstOrDefault();
        var picked = ItemDetail.PickSource(Sources, wanted);

        if (Equals(SelectedSource, picked)) ShowSource(picked?.Source);
        else SelectedSource = picked;
        if (Attached) _ = LoadVersionsAsync(target, generation, _lifetime);
    }

    private async Task LoadVersionsAsync(EmbyItem target, int generation, int lifetime)
    {
        using var cancellation = new CancellationTokenSource();
        _versionLoad = cancellation;
        try
        {
            var result = await MediaVersionDiscovery.FindAsync(_session!, target,
                Settings.Playback.MediaSourceOrder, cancellation.Token).ConfigureAwait(true);
            if (!Attached || generation != _versionGeneration || lifetime != _lifetime) return;
            _versions = result.Versions.Where(version => version.Item.Id != _seed?.Id || version.Item.Source?.Key != _scope?.Key
                || !SourceWasDeleted(version.Source)).ToArray();
            foreach (var version in _versions.Skip(Sources.Count))
                Sources.Add(new SourceRow(version.Source, version.LabelFor(MediaVersionDiscovery.HasMultipleServers(_session!.Sources))));
            if (result.FailedSources.Count > 0)
                _actions?.Notify($"部分来源的版本读取失败：{string.Join("、", result.FailedSources)}", InfoBarSeverity.Warning);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (Attached && generation == _versionGeneration && lifetime == _lifetime)
                _actions?.Notify($"读取其他来源版本失败：{Failure.Describe(error)}", InfoBarSeverity.Warning);
        }
        finally
        {
            if (ReferenceEquals(_versionLoad, cancellation)) _versionLoad = null;
        }
    }

    /// <summary>
    /// Applies one media source: its tracks, its video line and its 媒体信息 panel. Runs for the source
    /// the page lands on by itself as well as for one the user picks, so the panel and the picker above
    /// it can never describe two different files.
    /// </summary>
    private void ShowSource(MediaSource? source)
    {
        VideoLine = ItemDetail.VideoLine(source);

        AudioTracks.Clear();
        SubtitleTracks.Clear();

        if (source is not null && Attached)
        {
            var playback = Settings.Playback;
            foreach (var row in ItemDetail.AudioRows(playback, source)) AudioTracks.Add(row);
            foreach (var row in ItemDetail.SubtitleRows(playback, source)) SubtitleTracks.Add(row);
        }

        // Assigned rather than left to the picker's own reset. A picker that has never been realised —
        // the page was navigated away from before it drew — writes nothing back, and the stale track it
        // would leave behind is one 播放 would then hand to mpv.
        SelectedAudio = AudioTracks.FirstOrDefault();
        SelectedSubtitle = SubtitleTracks.FirstOrDefault();

        // 媒体信息 describes a file: 电影与单集说自己这一版（当前媒体源），剧页说
        // _infoEpisode 那一集（2026-11-02 用户令「剧页面的更多信息卡片也加上媒体信息」）。季页没有这张表
        // （同日用户令「季页面不要媒体信息」）。三个答案都从 RefreshInfoRows 一处出，换媒体源和集列表回来
        // 不会各写一份。
        RefreshInfoRows(source);
    }

    /// <summary>
    /// 媒体信息表该说哪个文件 —— 文件页（电影、单集）说当前媒体源那一版；剧页说
    /// <see cref="_infoEpisode"/> 那一集，有续播取最近播放的续播集，没有就取当季第一集
    /// （<see cref="ItemDetail.MediaInfoEpisode"/>）。季页和其他页面什么都不填。
    /// <para>
    /// 剧页和播放键看的是两件事：播放键从第一集未看的开始，媒体信息表按用户的话跟着「播放记录」走。
    /// 两者指向同一集时（常态），表跟着媒体源下拉换版；指向不同集时，表始终说它自己那一集，不被另一个
    /// 文件的下拉带着跑。
    /// </para>
    /// </summary>
    private void RefreshInfoRows(MediaSource? source)
    {
        InfoRows.Clear();
        if (!Attached || _detail is null) return;

        if (_detail.IsPlayable)
        {
            var owner = _versions.FirstOrDefault(version => ReferenceEquals(version.Source, source))?.Item ?? _detail;
            foreach (var row in ItemDetail.MediaInfo(owner, source)) InfoRows.Add(row);
            return;
        }

        if (_detail.Type != EmbyItemType.Series || _infoEpisode is not { } episode) return;

        var described = PlayTarget is { } target && target.Id == episode.Id
            ? source ?? _infoSource
            : _infoSource;
        if (described is null) return;

        foreach (var row in ItemDetail.MediaInfo(episode, described)) InfoRows.Add(row);
    }

    /// <summary>
    /// 剧页那一段媒体信息要描述的那一集，从全剧集列表里挑
    /// （<see cref="ItemDetail.MediaInfoEpisode"/>；剧页的集列表现在是全季一条，所以这里传 null 表示整份），
    /// 再把它的媒体源取齐 —— 列表接口下发的媒体源常常不带轨道表（见 <see cref="ItemDetail.CarriesTracks"/>），
    /// 多数时候要按 id 补一趟。
    /// <para>
    /// 播放落点（<see cref="PlayTarget"/>）已经在同一趟里按需取过时直接复用，不再问一遍；补取失败退回列表
    /// 那一份（表里只剩说得清的几行），页面其余内容照旧（同取图那一头）。成功取到但服务器没给媒体源时也收起
    /// 这张表 —— 剧页上「服务器没有返回可播放的媒体源」那一行说的是另一个问题，摆在这里只会误导。
    /// </para>
    /// </summary>
    private async Task LoadInfoEpisodeAsync(
        IReadOnlyList<EmbyItem> episodes, EmbyItem? season, EmbyItem? playTarget, CancellationToken token)
    {
        if (!Attached || _detail?.Type != EmbyItemType.Series) return;

        _infoEpisode = null;
        _infoSource = null;

        if (ItemDetail.MediaInfoEpisode(episodes, season) is not { } picked) return;

        var detail = picked;
        if (playTarget is { } target && target.Id == picked.Id && target.MediaSources.Count > 0)
        {
            detail = target;
        }
        else if (!ItemDetail.CarriesTracks(detail))
        {
            detail = await FetchTracksAsync(detail, token).ConfigureAwait(true);
            if (!IsCurrent(token)) return;
        }

        var rules = Settings.Playback.VideoFileRules;
        _infoEpisode = detail;
        _infoSource = MediaVersionSwitch.Preferred(detail, rules) ?? detail.DefaultMediaSource;
        RefreshInfoRows(SelectedSource?.Source);
    }

    /// <summary>
    /// 列表那一份只有媒体源、没有轨道表时，按 id 补取整集详情（<see cref="ItemDetail.CarriesTracks"/>）。
    /// 补取是锦上添花，失败不能把页面弄坏：退回列表那一份，音轨、字幕下拉退回「自动（由 mpv 决定）」，
    /// 只在 Debug 里说明（用户 2026-11-02 那条报的就是这一行字，补不上时照实说，不编一条假轨道）。
    /// 取消照旧冒上去 —— 那是换页，不是失败。
    /// </summary>
    private async Task<EmbyItem> FetchTracksAsync(EmbyItem episode, CancellationToken token)
    {
        try
        {
            return await _scope!.ExecuteAsync((client, ct) => client.GetItemAsync(
                episode.Id, ct, order: Settings.Playback.MediaSourceOrder), token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"详情页补取轨道失败（{episode.Name}）：{error.Message}");
            return episode;
        }
    }

    /// <summary>
    /// Rebuilds the 其他信息 line. Called when a page is applied and again when the show behind an episode
    /// arrives — the series is fetched for artwork, and this line reads its genres, studio and scraper ids.
    /// <para>
    /// 哪些页有这一行、这一行说谁，全在 <see cref="ItemDetail.OtherInfo"/> 里（电影与剧说自己，集说剧集那一层，
    /// 季什么也不说）；这里不另判 —— 判据分两处写就会分叉，而分叉的那一版在屏上只是「剧页少一行」。
    /// </para>
    /// </summary>
    private void RefreshOtherInfo() =>
        OtherFacts = _detail is { } item
            ? ItemDetail.OtherInfo(item, item.Type == EmbyItemType.Episode ? _show : null)
            : [];

    private async Task LoadSeriesAsync(EmbyItem series, CancellationToken token)
    {
        if (!Attached) return;

        var seasons = await _scope!
            .ExecuteAsync((client, ct) => client.GetSeasonsAsync(series.Id, ct), token).ConfigureAwait(true);
        if (!IsCurrent(token)) return;

        seasons.RemoveAll(WasDeleted);
        var picked = ItemDetail.PickSeason(seasons);
        _syncingSeason = true;
        try
        {
            Seasons.Clear();
            foreach (var season in seasons) Seasons.Add(season);
            SelectedSeason = picked;
        }
        finally { _syncingSeason = false; }

        // 「全部剧季」列服务器给的全部季，第 0 季（特别篇）也在里面 —— 2026-11-03 晚用户令「全部剧集卡片要
        // 显示特别篇（S00季）的封面」，原先把第 0 季滤掉的那一刀因此撤掉。顺序照服务器给的那一份（第 0 季
        // 在最前），和集列表牌子上的季名同源。2026-11-04 删除重复的特别篇单集排后，季封面入口仍保留。
        SeasonShelf?.Fill(seasons, ItemDetail.SeasonSubtitle);

        await LoadEpisodesAsync(picked, retarget: true, token).ConfigureAwait(true);
    }

    /// <summary>
    /// 集页的季锚点与特别篇日期归季所需清单；不创建全部剧季卡片。
    /// 读取失败时保留当前集的季锚点，集列表仍可用已有字段收窄。
    /// </summary>
    private async Task LoadSeasonShelfAsync(EmbyItem item, CancellationToken token)
    {
        if (!Attached) return;

        // 只有集页要这一趟：剧页的季清单在 LoadSeriesAsync 里已经回来并填好了，季页、电影页不要这张卡
        // （用户点名的只有集页）。
        if (item.Type != EmbyItemType.Episode || item.SeriesId is not { Length: > 0 } series) return;

        try
        {
            var seasons = await _scope!
                .ExecuteAsync((client, ct) => client.GetSeasonsAsync(series, ct), token).ConfigureAwait(true);
            if (!IsCurrent(token)) return;

            // 同剧页：已经删掉的那一季不再摆一张通往空页面的卡（判据在 WasDeleted）；第 0 季照旧列进来 ——
            // 第 0 季的封面入口保留，和主集列表中的特别篇共用原有导航。
            seasons.RemoveAll(WasDeleted);

            // 集页的季清单和剧页同源；Seasons 填上之后，SelectedSeason 才能指向清单里的真季，
            // 而不是 LoadEpisodesAsync 用这一集自己的字段拼出来的临时锚点。
            _syncingSeason = true;
            try
            {
                Seasons.Clear();
                foreach (var season in seasons) Seasons.Add(season);
                AdoptEpisodeAnchor(ItemDetail.SeasonOf(seasons, item) ?? SeasonAnchor(item));
            }
            finally { _syncingSeason = false; }

            UpdateEpisodeHeading(SelectedSeason);
            OnPropertyChanged(nameof(CanPickEpisodeSeason));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"集页取剧季失败（{item.Name}）：{error.Message}");
        }
    }

    /// <param name="retarget">
    /// True when 播放 should follow the list — the first unwatched episode of the season just loaded.
    /// False on an episode's own page, where the target is the episode the reader opened.
    /// </param>
    private async Task LoadEpisodesAsync(EmbyItem? season, bool retarget, CancellationToken token)
    {
        if (!IsCurrent(token) || _detail is not { } page || EpisodeShelf is not { } shelf) return;
        var source = _scope!;
        var lifetime = _lifetime;
        var timing = NavigationTiming.Capture();
        bool Current() => IsCurrent(token) && lifetime == _lifetime && ReferenceEquals(source, _scope)
            && ReferenceEquals(page, _detail) && ReferenceEquals(shelf, EpisodeShelf);

        var scope = ItemDetail.EpisodeScope(page, season);

        // 剧页需要全剧列表；集页需要全剧日期来归入特别篇并保留连播队列，显示时再收窄为一个季。
        // 季页保留服务器按季给的清单。
        var allSeasons = page.Type is EmbyItemType.Series or EmbyItemType.Episode;
        var episodes = await source
            .ExecuteAsync((client, ct) => client.GetEpisodesAsync(
                scope.SeriesId, allSeasons ? null : scope.SeasonId, ct), token)
            .ConfigureAwait(true);
        if (!Current()) return;
        episodes.RemoveAll(WasDeleted);

        // 剧页、集页按播出时间排：特典落在它实际播出的位置，而不是因为记在第 0 季就永远排在最前。
        // 季页保留服务器按季给的顺序 —— 那一页的清单本身就是「这一季有哪些集」。
        timing?.Mark("episodes-sort-begin", episodes.Count);
        if (allSeasons)
        {
            // The response list is private until publication. AirOrder only reads immutable scalar
            // ordering fields; no CardItem, shared UserData or page-owned collection is touched here.
            var response = episodes;
            episodes = await Task.Run(() => ItemDetail.AirOrder(response).ToList(), token).ConfigureAwait(true);
            if (!Current()) return;
            // A confirmed deletion may have happened while sorting. Read the UI-owned set only here.
            episodes.RemoveAll(WasDeleted);
        }
        timing?.Mark("episodes-sort-end", episodes.Count);

        // 播放目标也要读齐才提交，不能把新列表与旧目标组合成可播放状态。剧页从全剧里挑播出时间最早的
        // 未看集；季页仍只从这一季里挑。两种都走 ItemDetail.PickEpisode，规则只写一份。
        EmbyItem? target = null;
        var picked = page.Type == EmbyItemType.Series
            ? ItemDetail.PickEpisode(episodes, null)
            : ItemDetail.PickEpisode(episodes, season);
        if (retarget && picked is { } choice)
        {
            // 列表接口下发的集常常有媒体源、没有轨道表（见 ItemDetail.CarriesTracks）：那一份建不出音轨和
            // 字幕下拉，自动那一行只剩「自动（由 mpv 决定）」。缺轨道表就按 id 补取整集详情；带完整轨道的
            // 列表条目照旧直接用，不多跑一趟。
            target = choice;
            if (!ItemDetail.CarriesTracks(choice))
            {
                // 一条媒体源都没有仍是老规矩：取不到就是这一页加载失败（那一档本来就没有东西可播）。
                // 只是缺轨道表时才走可失败的补取，取不到退回列表那一份，页面照常加载。
                target = choice.MediaSources.Count == 0
                    ? await source.ExecuteAsync((client, ct) => client.GetItemAsync(
                        choice.Id, ct, order: Settings.Playback.MediaSourceOrder), token).ConfigureAwait(true)
                    : await FetchTracksAsync(choice, token).ConfigureAwait(true);
            }
            if (!Current()) return;
        }

        // 剧页的锚点是挑中的那一季；集页先从这一集自己的字段拼一个临时锚点，季清单回来后换成真季。
        // 季页不参与季下拉，_loadedSeason 只是这一页加载的是哪一季这个事实。
        if (page.Type == EmbyItemType.Episode && !Seasons.Any(item => item.IndexNumber == 0)
            && episodes.FirstOrDefault(ItemDetail.IsSpecial) is { } special
            && ItemDetail.DisplaySeasonEpisodes(episodes, Seasons, SeasonAnchor(special)).FirstOrDefault() is { } unassigned)
        {
            var specialSeason = SeasonAnchor(unassigned);
            if (specialSeason.Name.Length == 0) specialSeason.Name = "特别篇";
            Seasons.Insert(0, specialSeason);
        }
        _loadedSeason = season;
        if (page.Type == EmbyItemType.Series) AdoptEpisodeAnchor(season);
        else if (page.Type == EmbyItemType.Episode)
            AdoptEpisodeAnchor(season ?? ItemDetail.DisplaySeasonOf(episodes, Seasons, page) ?? SeasonAnchor(page));
        if (!Current()) return;

        _episodes.Clear();
        _episodes.AddRange(episodes);
        _shownEpisodes.Clear();
        _shownEpisodes.AddRange(page.Type == EmbyItemType.Episode && SelectedSeason is { } displaySeason
            ? ItemDetail.DisplaySeasonEpisodes(episodes, Seasons, displaySeason) : episodes);

        // One shelf, two shapes. Rows on a season page — and the page itself goes in so the row that is this
        // page can mark itself, which on any other page matches nothing and marks nothing. Cards everywhere
        // else. Both read the same two lines the web client's 集列表 shows (2026-11-28 用户参考网页端):
        // the title carries 「1. 集名」 and the line under it is 「2025年7月8日  23分钟」 — no 「第 X 集」,
        // because the title has just said it, and no 「S02E09 · 剧名」, whose halves are already on the page.
        timing?.Mark("episodes-publish-begin", episodes.Count);
        shelf.FillDeferred(_shownEpisodes, EpisodesAsList ? null : ItemDetail.EpisodeListInfo, page,
            ItemDetail.EpisodeRowTitle, ItemDetail.EpisodeListInfo);
        if (!Current()) return;
        timing?.Mark("episodes-publish-end", episodes.Count);

        // 剧页、集页的标题用锚点那一季的名字；季页仍是这一季自己。数量与已看数不再写进标题
        // （2026-11-03 用户令「去掉后面的xx集，已观看到0集」）。
        var heading = page.Type is EmbyItemType.Series or EmbyItemType.Episode
            ? SelectedSeason?.Name ?? scope.SeasonName
            : scope.SeasonName;
        shelf.Title = ItemDetail.EpisodeHeading(heading);
        if (!Current()) return;

        // Assigned after the cards, so the strip has something to measure itself against; it keeps the
        // request until the first card is laid out either way. 剧页开在锚点那一季的第一张，集页开在
        // 正在看的那一集；季页是竖列表，这个数不参与排版。
        EpisodeFocus = page.Type == EmbyItemType.Series
            ? Math.Max(0, ItemDetail.FirstEpisodeIndex(episodes, season))
            : ItemDetail.EpisodeFocus(_shownEpisodes, page);
        if (!Current()) return;

        if (retarget)
        {
            PlayTarget = target;
            if (!Current()) return;
            ShowTarget(target);
            if (!Current()) return;
        }

        // 放在播放落点之后：剧/季页那张表可能复用同一趟取回来的目标集，而 ShowTarget 会先清一次表。
        await LoadInfoEpisodeAsync(episodes, allSeasons ? null : season, target, token).ConfigureAwait(true);
    }

    /// <summary>
    /// 把这一集自己的季字段拼成一个季对象，给集页在没有季清单时当临时锚点用。名字、季号、季 id 都照抄，
    /// 只把类型改成 Season —— <see cref="ItemDetail.EpisodeScope"/> 和标题都靠这三位认人。
    /// </summary>
    private static EmbyItem SeasonAnchor(EmbyItem episode) => new()
    {
        Id = episode.SeasonId ?? "",
        Name = episode.SeasonName ?? "",
        Type = EmbyItemType.Season,
        SeriesId = episode.SeriesId,
        SeriesName = episode.SeriesName,
        IndexNumber = episode.ParentIndexNumber
    };

    /// <summary>
    /// 把季锚点落到 <see cref="SelectedSeason"/> 上。清单里已经有这一季时用清单那一份（自检要求选择器
    /// 的值就在它自己的清单里），没有才用临时拼的那一份；清单晚到时会再叫一次，把它换掉。
    /// </summary>
    private void AdoptEpisodeAnchor(EmbyItem? candidate)
    {
        if (candidate is null) return;

        var anchor = ItemDetail.SeasonOf(Seasons, candidate) ?? candidate;
        _loadedSeason = anchor;

        _syncingSeason = true;
        try { SelectedSeason = anchor; }
        finally { _syncingSeason = false; }
    }

    /// <summary>
    /// 集列表牌子的标题跟着锚点走，只写锚点那一季的名字。
    /// </summary>
    private void UpdateEpisodeHeading(EmbyItem? anchor)
    {
        if (EpisodeShelf is not { } shelf) return;

        var name = anchor?.Name
            ?? (_detail is null ? null : ItemDetail.EpisodeScope(_detail, null).SeasonName);
        shelf.Title = ItemDetail.EpisodeHeading(name);
    }

    /// <summary>
    /// 集带翻页时，让标题跟着带子左沿那一集走 —— 2026-11-03 用户令「集列表翻页翻到第x季第1集或者最后一集时
    /// 上方要自动切换为对应季」。只改季锚点，不重读、不动播放落点；锚点没变时标题也不重写。
    /// </summary>
    internal void FollowEpisode(EmbyItem? episode)
    {
        if (episode is null || !Attached) return;
        if (_detail?.Type != EmbyItemType.Series) return;

        if (ItemDetail.SeasonOf(Seasons, episode) is { } season)
        {
            if (SelectedSeason?.Id == season.Id) return;
            SelectedSeason = season;
            return;
        }

        // 季清单里没有这一季（例如服务器没把特别篇列进季清单）：标题照这一集自己的字段走，
        // 但不把锚点写成清单外的一季 —— 季列表里没有它，选中标记也就无处可落。
        UpdateEpisodeHeading(SeasonAnchor(episode));
    }

    /// <summary>
    /// 更多类似. Not awaited-failed: a server with no recommendations, or one that refuses the Similar
    /// call, leaves an empty row hidden rather than an error on a page whose whole job was done. A
    /// person is not offered 「items like this person」 either — Emby skips it there too.
    /// </summary>
    private async Task LoadSimilarAsync(EmbyItem item, CancellationToken token)
    {
        if (!Attached || SimilarShelf is not { } shelf) return;
        // 集页不摆这一排（2026-11-09 用户令「Emby、飞牛、Jellyfin 的集页面统一不显示更多类似」）。判据就是版面
        // 目录本身（DetailLayout.EpisodeCards 里已经没有 similar），所以这一趟请求也跟着不发 —— 集页底下摆的是
        // 同一部剧的兄弟集，再拉一排别的片子只会把那一排挤下去。人物页同理，服务器那边也一样不返回推荐。
        if (item.Type == EmbyItemType.Person || !CardVisible(DetailLayout.Similar)) return;

        try
        {
            var similar = await _scope!
                .ExecuteAsync((client, ct) => client.GetSimilarAsync(item.Id, ItemDetail.SimilarLimit, ct), token)
                .ConfigureAwait(true);
            if (!IsCurrent(token)) return;

            shelf.Fill(similar.Where(item => !WasDeleted(item)));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Log.Debug(Category, $"加载更多类似失败（{item.Name}）：{error.Message}");
        }
    }

    /// <summary>
    /// Makes one episode the thing 播放 would start. Re-fetched when the list's copy carries no tracks —
    /// most of the time, since the fields a list asks for bring media sources without their stream table
    /// (<see cref="ItemDetail.CarriesTracks"/>) — and the pickers, the video line and 媒体信息 are all
    /// about the tracks. 补取失败时退回列表那一份（见 <see cref="FetchTracksAsync"/>）：这条路上一次
    /// 读失败不该变成一个报错，更不该让播放键没有落点。
    /// </summary>
    private async Task ApplyPlayTargetAsync(EmbyItem target, CancellationToken token)
    {
        if (!Attached) return;

        var detail = target;
        if (!ItemDetail.CarriesTracks(target))
        {
            // 同 LoadEpisodesAsync：无媒体源那一档照旧让失败冒上去（调用方还有自己的提示），只是缺轨道表
            // 的补取可以失败。
            detail = target.MediaSources.Count == 0
                ? await _scope!.ExecuteAsync((client, ct) => client.GetItemAsync(
                    target.Id, ct, order: Settings.Playback.MediaSourceOrder), token).ConfigureAwait(true)
                : await FetchTracksAsync(target, token).ConfigureAwait(true);
        }
        if (!IsCurrent(token)) return;

        PlayTarget = detail;
        ShowTarget(detail);
    }
}
