using Microsoft.UI.Xaml;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Music;
using Momoka.Playback;

namespace Momoka.MusicViewModelTests;

internal static class Program
{
    private static async Task<int> Main()
    {
        var cases = new (string Name, Func<Task> Run)[]
        {
            ("停止拒绝迟到 metadata，原生后端从未启动", StopMetadataAsync),
            ("停止拒绝迟到队列载入，并清空播放栏与队列", StopLoaderAsync),
            ("队列未载完时切槽不能丢弃余页", QueueLoadingNavigationAsync),
            ("未提交搜索不能污染显示列表的分页与播放队列", DraftSearchAsync),
            ("旧视频事件排队不撤销新的音乐意图", QueuedVideoAsync),
            ("自动下一曲拒绝上一首迟到收藏", LateFavoriteAsync),
            ("音乐收藏按回执确认，同值不弹、重复不发、空正文保留成功语义", FavoriteConfirmationAsync),
            ("确认音量保存并用于下一曲启动", VolumeNextAsync),
            ("音乐音量上限100贯穿起播、滑杆、滚轮与保存", MusicVolumeCeilingAsync),
            ("相对音量连续输入累计，拒绝陈旧显示值", VolumeStepsAsync),
            ("相对音量上下界夹取，边界反向仍响应", VolumeStepBoundsAsync),
            ("音量命令拒绝、异常和读回失败不保存，恢复后继续", VolumeStepRecoveryAsync),
            ("停止后迟到音量读回不污染新歌曲", StoppedVolumeStepAsync),
            ("队列载入收齐 80 加 20 页，离页后仍归音乐拥有", CompleteQueueAsync),
            ("专辑队列第二页 HTTP 挂起时停止拒绝迟到余页", () => StopQueueLoadAsync(false)),
            ("整库歌曲队列 HTTP 挂起时停止拒绝迟到余页", () => StopQueueLoadAsync(true)),
            ("旧音频事件排队不覆盖新歌曲准备", QueuedAudioAsync),
            ("上一首拖动结束不能 seek 新歌曲", OldScrubAsync),
            ("音乐整页退场先撤命中与弹层，迟到按键不操作播放，重开恢复", MusicPlayerInputTests.ExitAsync),
            ("音乐整页拖动中收起恢复进度，迟到抬起不跳播，新拖动仍能提交", MusicPlayerInputTests.ScrubAsync),
            ("整页关闭与迟到取消不打断底栏接手的进度拖动", MusicPlayerInputTests.OtherOwnerAsync),
            ("底栏收起后的旧抬起不能跳播或打断整页拖动", () => MusicPlayerInputTests.LateBarAsync(false)),
            ("底栏收起后的旧取消不能打断整页拖动", () => MusicPlayerInputTests.LateBarAsync(true)),
            ("底栏淡出撤销拖动，旧输入无效，重开键盘可用", MusicPlayerInputTests.HiddenBarAsync),
            ("底栏卸载撤销拖动并拒绝旧输入", MusicPlayerInputTests.BarUnloadAsync),
            ("整页区分交叉指针，取消还原，编号复用仍可跳播", () => MusicPlayerInputTests.MixedPointersAsync(false)),
            ("底栏区分交叉指针，取消还原，编号复用仍可跳播", () => MusicPlayerInputTests.MixedPointersAsync(true)),
            ("整页重开后迟到的其他指针不能打断新拖动", () => MusicPlayerInputTests.ReopenAsync(false)),
            ("底栏重开后迟到的其他指针不能打断新拖动", () => MusicPlayerInputTests.ReopenAsync(true)),
            ("进度键忽略普通键、孤立抬起和没有实际调整的输入", MusicPlayerInputTests.StrayKeysAsync),
            ("进度键长按只提交最后值，回填按时恢复", MusicPlayerInputTests.RepeatKeyAsync),
            ("拖动时键盘不能越过指针跳播，Tab 仍可导航", MusicPlayerInputTests.DragKeyAsync),
            ("进度键失焦撤回，迟到抬起无效，重新调整可用", () => MusicPlayerInputTests.CancelKeyAsync(false)),
            ("进度键退场撤回，重开后旧抬起无效", () => MusicPlayerInputTests.CancelKeyAsync(true)),
            ("键盘调整中指针接手，仅提交新的指针目标", MusicPlayerInputTests.KeyToDragAsync),
            ("进度拖动丢失捕获且没有抬起，恢复后端进度", () => MusicPlayerInputTests.LostCaptureAsync(true)),
            ("进度拖动丢失捕获，调度队列关闭仍清理", () => MusicPlayerInputTests.LostCaptureAsync(false)),
            ("进度拖动先丢捕获再正常抬起，新拖动复用同编号", () => MusicPlayerInputTests.CaptureOrderAsync(true)),
            ("进度拖动先正常抬起再丢捕获，新拖动复用同编号", () => MusicPlayerInputTests.CaptureOrderAsync(false)),
            ("捕获丢失待处理时同一鼠标再次按下，仍可正常跳播", MusicPlayerInputTests.RecaptureAsync),
            ("换曲后迟到的键盘抬起不能给新歌跳播", MusicPlayerInputTests.TrackKeyAsync),
            ("自然换曲不等待旧指针松开，下一次调整立即可用", () => MusicPlayerInputTests.TrackPointerAsync(false)),
            ("单曲循环身份相同也不能沿用旧拖动", () => MusicPlayerInputTests.TrackPointerAsync(true)),
            ("底栏和整页交叠时旧抬起不提交或撤销新拖动", () => MusicPlayerInputTests.OverlapAsync(false)),
            ("底栏和整页交叠时旧取消不撤销新拖动", () => MusicPlayerInputTests.OverlapAsync(true)),
            ("换曲后继续按方向键使用新的进度和播放代次", MusicPlayerInputTests.TrackRepeatKeyAsync),
            ("页面释放后迟到列表不回填，重新附加能正常读取", ReleaseListAsync),
            ("分区决定曲目表与封面墙，读数与第二行跟着换", SectionShapeAsync),
            ("专辑容器里的曲目第二行不再重复专辑名", AlbumRowSubtitleAsync),
            ("正在播放的那一行跟着播放栏标记，重新载入仍保留", PlayingMarkAsync),
            ("正在播放的身份键跟着曲目走，停止后清空", CurrentKeyAsync),
            ("内嵌歌词：装好后读标签、进度高亮、停止清空", LyricsAsync),
            ("纯文本歌词提示：首次加载、时间轴与无歌词换曲及停止时刷新绑定", LyricsNoteAsync),
            ("服务器歌词：飞牛音乐先读 lyric/list，播放进度照常高亮", ServerLyricsAsync)
        }.Concat(MusicShuffleTests.Cases()).Concat(MusicPagingTests.Cases())
            .Concat(MusicVolumeCaptureTests.Cases()).ToArray();
        var failures = 0;
        foreach (var (name, run) in cases)
        {
            try { await run().WaitAsync(TimeSpan.FromSeconds(10)); Console.WriteLine("通过 " + name); }
            catch (Exception error) { failures++; Console.WriteLine("失败 " + name + "\n" + error); }
        }
        Console.WriteLine($"共 {cases.Length} 项，通过 {cases.Length - failures}，失败 {failures}，跳过 0");
        return failures == 0 ? 0 : 1;
    }

    private static async Task StopMetadataAsync()
    {
        await using var fixture = new Fixture();
        var entered = Signal();
        var release = Signal();
        CancellationToken received = default;
        fixture.Transport.Reply = async (request, token) =>
        {
            if (request.Path.EndsWith("/Items/a", StringComparison.Ordinal))
            { received = token; entered.TrySetResult(); await release.Task; }
            return fixture.Transport.Default(request);
        };
        var play = fixture.Music.PlayAsync(fixture.Track("a"));
        await entered.Task;
        await fixture.Music.StopAsync();
        Require(received.IsCancellationRequested, "metadata 的请求未取消");
        Require(!fixture.Music.Visible && fixture.Music.Queue.Count == 0, "停止未立即清空栏与队列");
        release.TrySetResult();
        await play;
        Require(fixture.Backend.Starts.Count == 0, "迟到 metadata 启动了后端");
    }

    private static async Task QueueLoadingNavigationAsync()
    {
        await using var fixture = new Fixture();
        var entered = Signal();
        var release = Signal();
        var a = fixture.Track("a");
        var b = fixture.Track("b");
        var c = fixture.Track("c");
        var play = fixture.Music.PlayAsync(a, [a, b], async _ => { entered.TrySetResult(); await release.Task; return new[] { a, b, c }; });
        await entered.Task;
        await fixture.Music.NextAsync();
        await fixture.Music.SelectAsync(1);
        Require(fixture.Backend.Starts.Count == 0, "余页未齐时从部分队列起播");
        release.TrySetResult();
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        Require(fixture.Music.Queue.Count == 3, "切槽丢失余页");
        await fixture.Music.StopAsync();
        await play;
    }

    private static async Task DraftSearchAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Page(fixture.Transport, request.Query));
        using var library = fixture.Library();
        await library.ReloadAsync();
        library.Search = "尚未提交";
        var queue = library.CaptureQueueLoader();
        await library.LoadMoreAsync();
        var loaded = await queue(default);
        Require(loaded.Count == 100 && fixture.Transport.Requests.Count == 3
            && fixture.Transport.Requests.All(request => !request.Query.Contains("SearchTerm", StringComparison.Ordinal)),
            "旧列表或点歌队列没有按已提交的搜索条件继续分页");
    }

    private static async Task StopLoaderAsync()
    {
        await using var fixture = new Fixture();
        var entered = Signal();
        var release = Signal();
        CancellationToken received = default;
        var play = fixture.Music.PlayAsync(fixture.Track("a"), loadQueue: async token =>
        { received = token; entered.TrySetResult(); await release.Task; return [fixture.Track("a"), fixture.Track("b")]; });
        await entered.Task;
        await fixture.Music.StopAsync();
        Require(received.IsCancellationRequested, "queue loader 未取消");
        release.TrySetResult();
        await play;
        Require(!fixture.Music.Visible && fixture.Music.Queue.Count == 0 && fixture.Backend.Starts.Count == 0,
            "迟到队列在停止后回填或起播");
    }

    private static async Task QueuedVideoAsync()
    {
        await using var fixture = new Fixture();
        var video = fixture.Track("video");
        video.Type = EmbyItemType.Movie;
        var videoPlay = fixture.Service.PlayAsync(new PlaybackTicket { Item = video, Source = video.DefaultMediaSource! }, fixture.Scope, default);
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        await fixture.Backend.Handles[0].Listening.Task;
        Require(fixture.Ui.Pending > 0, "没有捕获视频事件排队");
        var entered = Signal();
        var release = Signal();
        fixture.Transport.Reply = async (request, _) =>
        {
            if (request.Path.EndsWith("/Items/a", StringComparison.Ordinal)) { entered.TrySetResult(); await release.Task; }
            return fixture.Transport.Default(request);
        };
        fixture.Music.BeforeStart = () => fixture.Service.StopAsync();
        var play = fixture.Music.PlayAsync(fixture.Track("a"));
        await entered.Task;
        fixture.Ui.Drain();
        Require(fixture.Music.HasIntent && fixture.Music.Title == "a", "旧视频回调取消或污染音乐准备");
        release.TrySetResult();
        await UntilAsync(() => fixture.Backend.Handles.Length == 2);
        await fixture.Backend.Handles[1].Listening.Task;
        fixture.Ui.Drain();
        Require(fixture.Service.IsAudioOnly && fixture.Music.Title == "a", "音乐未在旧视频退出后启动");
        await fixture.Music.StopAsync();
        await Task.WhenAll(play, videoPlay);
    }

    private static async Task LateFavoriteAsync()
    {
        await using var fixture = new Fixture();
        var a = fixture.Track("a");
        var b = fixture.Track("b");
        var entered = Signal();
        var release = Signal();
        fixture.Transport.Reply = async (request, _) =>
        {
            if (request.Path.EndsWith("/FavoriteItems/a", StringComparison.Ordinal))
            { entered.TrySetResult(); await release.Task; return Transport.Json(new EmbyUserData { IsFavorite = true }); }
            return fixture.Transport.Default(request);
        };
        var play = fixture.Music.PlayAsync(a, [a, b]);
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        await fixture.Backend.Handles[0].Listening.Task;
        fixture.Ui.Drain();
        var favorite = fixture.Music.ToggleFavoriteAsync();
        await entered.Task;
        fixture.Backend.Handles[0].End();
        await UntilAsync(() => fixture.Backend.Handles.Length == 2);
        await fixture.Backend.Handles[1].Listening.Task;
        fixture.Ui.Drain();
        release.TrySetResult();
        Require(!await favorite && fixture.Music.Title == "b" && !fixture.Music.Favorite, "A 收藏回调污染 B");
        await fixture.Music.StopAsync();
        await play;
    }

    private static async Task FavoriteConfirmationAsync()
    {
        await using var fixture = new Fixture();
        var track = fixture.Track("a");
        var play = fixture.Music.PlayAsync(track);
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        await fixture.Backend.Handles[0].Listening.Task;
        fixture.Ui.Drain();
        var release = Signal();
        var entered = Signal();
        var writes = new List<HttpMethod>();
        fixture.Transport.Reply = async (request, _) =>
        {
            if (!request.Path.EndsWith("/FavoriteItems/a", StringComparison.Ordinal))
                return fixture.Transport.Default(request);
            writes.Add(request.Method);
            if (writes.Count == 1)
            {
                entered.TrySetResult();
                await release.Task;
                return Transport.Json(new EmbyUserData { IsFavorite = false });
            }
            return writes.Count == 2 ? new HttpResponseMessage(System.Net.HttpStatusCode.NoContent)
                : Transport.Json(new EmbyUserData { IsFavorite = false });
        };
        var first = fixture.Music.ToggleFavoriteAsync();
        try
        {
            await entered.Task;
            Require(!await fixture.Music.ToggleFavoriteAsync() && writes.Count == 1 && !fixture.Music.Favorite,
                "等待回执时发生重复写或提前确认");
        }
        finally { release.TrySetResult(); }
        Require(!await first && !fixture.Music.Favorite && track.UserData?.IsFavorite == false, "服务器维持原值却按请求更新了爱心");
        Require(await fixture.Music.ToggleFavoriteAsync() && fixture.Music.Favorite && track.UserData?.IsFavorite == true,
            "成功但无正文的收藏没有更新");
        Require(await fixture.Music.ToggleFavoriteAsync() && !fixture.Music.Favorite && track.UserData?.IsFavorite == false
            && writes.SequenceEqual([HttpMethod.Post, HttpMethod.Post, HttpMethod.Delete]), "取消收藏回执或请求次序错误");
        var warnings = 0;
        fixture.Music.Noticed += (message, severity) =>
        {
            if (severity == Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning && !string.IsNullOrWhiteSpace(message)) warnings++;
        };
        fixture.Transport.Reply = (request, _) =>
        {
            if (!request.Path.EndsWith("/FavoriteItems/a", StringComparison.Ordinal))
                return Task.FromResult(fixture.Transport.Default(request));
            writes.Add(request.Method);
            throw new TaskCanceledException("模拟网络超时");
        };
        Require(!await fixture.Music.ToggleFavoriteAsync() && !fixture.Music.Favorite && track.UserData?.IsFavorite == false
            && warnings == 1 && writes.Count == 4, "超时后缺少核对提示，误改状态或自动重发");
        await fixture.Music.StopAsync();
        await play;
    }

    private static async Task VolumeNextAsync()
    {
        await using var fixture = new Fixture();
        var a = fixture.Track("a");
        var play = fixture.Music.PlayAsync(a, [a, fixture.Track("b")]);
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        await fixture.Backend.Handles[0].Listening.Task;
        fixture.Ui.Drain();
        await fixture.Music.SetVolumeAsync(30);
        Require(fixture.Settings.Settings.Audio.Volume == 30 && fixture.Settings.Saves > 0, "确认音量未进入保存路径");
        fixture.Backend.Handles[0].End();
        await UntilAsync(() => fixture.Backend.Handles.Length == 2);
        await fixture.Backend.Handles[1].Listening.Task;
        Require(fixture.Backend.Handles[1].Status.Volume == 30, "下一曲仍以旧音量起播");
        await fixture.Music.StopAsync();
        await play;
    }

    private static async Task VolumeStepsAsync()
    {
        await using var fixture = new Fixture();
        var play = fixture.Music.PlayAsync(fixture.Track("a"));
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        var handle = fixture.Backend.Handles[0];
        await handle.Listening.Task;
        fixture.Ui.Drain();
        await fixture.Music.SetVolumeAsync(30);
        fixture.Ui.Drain();
        fixture.Music.Volume = 100;
        var entered = Signal();
        var release = Signal();
        handle.BeforeVolumeCommand = async () => { entered.TrySetResult(); await release.Task; };
        var first = fixture.Music.StepVolumeAsync(-2);
        try
        {
            await entered.Task;
            var second = fixture.Music.StepVolumeAsync(-2);
            var reverse = fixture.Music.StepVolumeAsync(2);
            release.TrySetResult();
            await Task.WhenAll(first, second, reverse);
            Require(handle.Status.Volume == 28 && fixture.Music.Volume == 28
                && fixture.Settings.Settings.Audio.Volume == 28, "连续步长没有从内核音量累计或被陈旧显示值覆盖");
            Require(handle.Commands.Where(command => command is ["add", "volume", _])
                .Select(command => command[2]).SequenceEqual(new[] { "-2", "-2", "2" }),
                "连续滚轮未保留原始步长和输入次序");
        }
        finally { release.TrySetResult(); }
        await fixture.Music.StopAsync();
        await play;
    }

    private static async Task MusicVolumeCeilingAsync()
    {
        await using var fixture = new Fixture();
        fixture.Settings.Settings.Audio.Volume = AudioSettings.MaxVolume;
        var play = fixture.Music.PlayAsync(fixture.Track("music-ceiling"));
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        var handle = fixture.Backend.Handles[0];
        await handle.Listening.Task;
        fixture.Ui.Drain();
        var options = fixture.Backend.Starts.Single().PlayerOptions.ToDictionary(pair => pair.Key, pair => pair.Value);
        Require(options["volume-max"] == "100" && !options.ContainsKey("volume"),
            "历史共享音量130启动音乐时没有被限制到mpv上限100");
        Require(fixture.Music.VolumeMaximum == AudioSettings.MusicVolumeMaximum
            && fixture.Music.Volume == AudioSettings.MusicVolumeMaximum, "音乐播放状态或控件上限不是100");
        handle.PublishVolume(130);
        fixture.Ui.Drain();
        Require(fixture.Music.Volume == AudioSettings.MusicVolumeMaximum, "音乐状态回填显示了超过100的读数");
        await fixture.Music.SetVolumeAsync(130);
        Require(handle.Status.Volume == AudioSettings.MusicVolumeMaximum
            && fixture.Music.Volume == AudioSettings.MusicVolumeMaximum
            && fixture.Settings.Settings.Audio.Volume == AudioSettings.MusicVolumeMaximum,
            "音乐滑杆输入未在100夹取并保存确认值");
        await fixture.Music.StepVolumeAsync(2);
        Require(handle.Status.Volume == AudioSettings.MusicVolumeMaximum
            && fixture.Music.Volume == AudioSettings.MusicVolumeMaximum
            && fixture.Settings.Settings.Audio.Volume == AudioSettings.MusicVolumeMaximum,
            "音乐滚轮突破100或保存了超限音量");
        await fixture.Music.StopAsync();
        await play;
    }

    private static async Task VolumeStepBoundsAsync()
    {
        await using var fixture = new Fixture();
        var play = fixture.Music.PlayAsync(fixture.Track("a"));
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        var handle = fixture.Backend.Handles[0];
        await handle.Listening.Task;
        fixture.Ui.Drain();
        await fixture.Music.SetVolumeAsync(1);
        await fixture.Music.StepVolumeAsync(-2);
        await fixture.Music.StepVolumeAsync(-2);
        Require(fixture.Music.Volume == 0 && fixture.Settings.Settings.Audio.Volume == 0, "向下越过边界后音量未夹到零");
        await fixture.Music.StepVolumeAsync(2);
        Require(fixture.Music.Volume == 2, "零音量后向上滚动没有响应");
        await fixture.Music.SetVolumeAsync(AudioSettings.MusicVolumeMaximum - 1);
        await fixture.Music.StepVolumeAsync(2);
        await fixture.Music.StepVolumeAsync(2);
        Require(fixture.Music.Volume == AudioSettings.MusicVolumeMaximum
            && fixture.Settings.Settings.Audio.Volume == AudioSettings.MusicVolumeMaximum, "向上越过100边界后音量未夹住");
        await fixture.Music.StepVolumeAsync(-2);
        Require(fixture.Music.Volume == AudioSettings.MusicVolumeMaximum - 2, "100上限后向下滚动没有响应");
        var commands = handle.Commands.Count;
        var saves = fixture.Settings.Saves;
        await fixture.Music.StepVolumeAsync(0);
        await fixture.Music.StepVolumeAsync(double.NaN);
        await fixture.Music.StepVolumeAsync(double.PositiveInfinity);
        Require(handle.Commands.Count == commands && fixture.Settings.Saves == saves, "无效步长仍发命令或保存");
        await fixture.Music.StopAsync();
        await play;
    }

    private static async Task VolumeStepRecoveryAsync()
    {
        await using var fixture = new Fixture();
        var play = fixture.Music.PlayAsync(fixture.Track("a"));
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        var handle = fixture.Backend.Handles[0];
        await handle.Listening.Task;
        fixture.Ui.Drain();
        await fixture.Music.SetVolumeAsync(30);
        fixture.Ui.Drain();
        var saves = fixture.Settings.Saves;
        handle.RejectVolumeCommands = true;
        await fixture.Music.StepVolumeAsync(2);
        Require(handle.Status.Volume == 30 && fixture.Music.Volume == 30
            && fixture.Settings.Saves == saves, "拒绝命令后仍显示或保存请求值");
        handle.RejectVolumeCommands = false;
        handle.ThrowVolumeCommands = true;
        await fixture.Music.StepVolumeAsync(2);
        Require(handle.Status.Volume == 30 && fixture.Music.Volume == 30
            && fixture.Settings.Saves == saves, "命令异常后仍显示或保存请求值");
        handle.ThrowVolumeCommands = false;
        handle.VolumeReadable = false;
        await fixture.Music.StepVolumeAsync(2);
        Require(handle.Status.Volume == 32 && fixture.Settings.Settings.Audio.Volume == 30
            && fixture.Settings.Saves == saves, "读回失败后仍保存未确认音量");
        handle.VolumeReadable = true;
        await fixture.Music.StepVolumeAsync(2);
        Require(fixture.Music.Volume == 34 && fixture.Settings.Settings.Audio.Volume == 34
            && fixture.Settings.Saves > saves, "失败恢复后没有从真实内核值继续调整并保存");
        await fixture.Music.StopAsync();
        await play;
    }

    private static async Task StoppedVolumeStepAsync()
    {
        await using var fixture = new Fixture();
        var firstPlay = fixture.Music.PlayAsync(fixture.Track("a"));
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        var oldHandle = fixture.Backend.Handles[0];
        await oldHandle.Listening.Task;
        fixture.Ui.Drain();
        await fixture.Music.SetVolumeAsync(30);
        fixture.Ui.Drain();
        var entered = Signal();
        var release = Signal();
        oldHandle.BeforeVolumeRead = async () => { entered.TrySetResult(); await release.Task; };
        var step = fixture.Music.StepVolumeAsync(2);
        try
        {
            await entered.Task;
            await fixture.Music.StopAsync();
            await firstPlay;
            var nextPlay = fixture.Music.PlayAsync(fixture.Track("b"));
            await UntilAsync(() => fixture.Backend.Handles.Length == 2);
            await fixture.Backend.Handles[1].Listening.Task;
            fixture.Ui.Drain();
            var saves = fixture.Settings.Saves;
            release.TrySetResult();
            await step;
            fixture.Ui.Drain();
            Require(fixture.Music.Title == "b" && fixture.Music.Volume == 30
                && fixture.Settings.Settings.Audio.Volume == 30 && fixture.Settings.Saves == saves,
                "上一首迟到的音量读回污染新歌曲或保存偏好");
            await fixture.Music.StopAsync();
            var commands = fixture.Backend.Handles[1].Commands.Count;
            await fixture.Music.StepVolumeAsync(2);
            Require(fixture.Backend.Handles[1].Commands.Count == commands, "停止音乐后仍可发送音量命令");
            await nextPlay;
        }
        finally { release.TrySetResult(); }
    }

    private static async Task CompleteQueueAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(request.Path.EndsWith("/Items", StringComparison.Ordinal)
            ? Page(fixture.Transport, request.Query) : fixture.Transport.Default(request));
        using var library = fixture.Library();
        await library.ReloadAsync();
        Require(library.Rows.Count == 80 && library.MoreAvailable, "首屏不是 80 首带后页");
        var selected = library.Rows[7].Item;
        var visible = library.Tracks;
        var loader = library.CaptureQueueLoader();
        library.Release();
        var play = fixture.Music.PlayAsync(selected, visible, loader);
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        await fixture.Backend.Handles[0].Listening.Task;
        Require(fixture.Music.Queue.Count == 100, "音乐队列缺少第 81-100 首");
        Require(fixture.Music.Queue.Take(visible.Count).Select(item => item.Id).SequenceEqual(visible.Select(item => item.Id))
            && fixture.Music.QueueIndex == 7 && fixture.Music.CurrentKey == selected.IdentityKey, "播放队列与点选时看到的歌曲顺序不一致");
        Require(fixture.Music.Queue.Select(item => item.Id).ToHashSet().SetEquals(Enumerable.Range(0, 100).Select(i => "t" + i)),
            "播放队列有重复或遗漏");
        Require(fixture.Transport.Requests.Any(request => request.Query.Contains("StartIndex=80", StringComparison.Ordinal)), "没有请求实际第二页");
        await fixture.Music.StopAsync();
        await play;
    }

    private static async Task ReleaseListAsync()
    {
        await using var fixture = new Fixture();
        var entered = Signal();
        var release = Signal();
        fixture.Transport.Reply = async (request, _) =>
        { entered.TrySetResult(); await release.Task; return Page(fixture.Transport, request.Query); };
        using var library = fixture.Library();
        var loading = library.ReloadAsync();
        await entered.Task;
        library.Release();
        release.TrySetResult();
        await loading;
        Require(library.Rows.Count == 0, "离页后旧列表回填");
        fixture.Transport.Reply = (request, _) => Task.FromResult(Page(fixture.Transport, request.Query));
        using var next = fixture.Library();
        await next.ReloadAsync();
        Require(next.Rows.Count == 80 && next.IsReady, "新页面未正常恢复");
    }

    private static async Task StopQueueLoadAsync(bool libraryRoot)
    {
        await using var fixture = new Fixture();
        var entered = Signal();
        var release = Signal();
        CancellationToken received = default;
        var preparing = false;
        fixture.Transport.Reply = async (request, token) =>
        {
            if (preparing && request.Query.Contains("StartIndex=", StringComparison.Ordinal) && !request.Query.Contains("StartIndex=0", StringComparison.Ordinal))
            { received = token; entered.TrySetResult(); await release.Task; }
            return request.Path.EndsWith("/Items", StringComparison.Ordinal)
                ? MusicPagingTests.Paged(fixture.Transport, request, libraryRoot ? 240 : 100) : fixture.Transport.Default(request);
        };
        using var library = libraryRoot ? fixture.Library() : fixture.Library(EmbyItemType.MusicAlbum, "album");
        await library.ReloadAsync();
        preparing = true;
        var play = fixture.Music.PlayAsync(library.Rows[0].Item, library.Tracks, library.CaptureQueueLoader());
        await entered.Task;
        await fixture.Music.StopAsync();
        Require(received.IsCancellationRequested, "真实余页 HTTP 没收到取消");
        release.TrySetResult();
        await play;
        Require(fixture.Music.Queue.Count == 0 && fixture.Backend.Starts.Count == 0 && !fixture.Music.Visible,
            "停止后余页填回音乐队列或开始播放");
    }

    private static async Task QueuedAudioAsync()
    {
        await using var fixture = new Fixture();
        var a = fixture.Track("a");
        var b = fixture.Track("b");
        var first = fixture.Music.PlayAsync(a);
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        await fixture.Backend.Handles[0].Listening.Task;
        fixture.Backend.Handles[0].Publish(90);
        var entered = Signal();
        var release = Signal();
        fixture.Transport.Reply = async (request, _) =>
        {
            if (request.Path.EndsWith("/Items/b", StringComparison.Ordinal)) { entered.TrySetResult(); await release.Task; }
            return fixture.Transport.Default(request);
        };
        var second = fixture.Music.PlayAsync(b);
        await entered.Task;
        fixture.Ui.Drain();
        Require(fixture.Music.Title == "b" && fixture.Music.Position == 0 && fixture.Music.Preparing,
            "旧音频标题/position回调覆盖 B 准备");
        release.TrySetResult();
        await UntilAsync(() => fixture.Backend.Handles.Length == 2);
        await fixture.Backend.Handles[1].Listening.Task;
        await fixture.Music.StopAsync();
        await Task.WhenAll(first, second);
    }

    private static async Task OldScrubAsync()
    {
        await using var fixture = new Fixture();
        var a = fixture.Track("a");
        var first = fixture.Music.PlayAsync(a);
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        await fixture.Backend.Handles[0].Listening.Task;
        fixture.Ui.Drain();
        var drag = fixture.Music.BeginScrub();
        var second = fixture.Music.PlayAsync(fixture.Track("b"));
        await UntilAsync(() => fixture.Backend.Handles.Length == 2);
        await fixture.Backend.Handles[1].Listening.Task;
        fixture.Ui.Drain();
        await fixture.Music.EndScrubAsync(drag, 75);
        Require(!fixture.Backend.Handles[1].Commands.Any(command => command[0] == "seek"),
            "A的拖动release对B发了seek");
        await fixture.Music.StopAsync();
        await Task.WhenAll(first, second);
    }

    private static System.Net.Http.HttpResponseMessage Page(Transport transport, string query)
    {
        var start = query.Contains("StartIndex=80", StringComparison.Ordinal) ? 80 : 0;
        return Transport.Json(new ItemsResult
        {
            Items = Enumerable.Range(start, start == 0 ? 80 : 20)
            .Select(index => transport.Track("t" + index)).ToList(),
            TotalRecordCount = 100
        });
    }

    /// <summary>按查询里要的类型造条目：曲目带艺术家与专辑，专辑带专辑艺术家。</summary>
    private static System.Net.Http.HttpResponseMessage TypedPage(Transport transport, string query)
    {
        var type = query.Contains("IncludeItemTypes=MusicAlbum", StringComparison.Ordinal) ? EmbyItemType.MusicAlbum
            : query.Contains("IncludeItemTypes=MusicArtist", StringComparison.Ordinal) ? EmbyItemType.MusicArtist
            : EmbyItemType.Audio;
        var items = Enumerable.Range(0, 6).Select(index =>
        {
            var item = transport.Track("t" + index);
            item.Type = type;
            if (type == EmbyItemType.Audio)
            {
                item.Artists = ["独立音乐人"];
                item.Album = "城市漫游";
            }
            else if (type == EmbyItemType.MusicAlbum)
            {
                item.AlbumArtists = [new EmbyNamedId { Id = "artist-1", Name = "独立音乐人" }];
            }
            return item;
        }).ToList();
        return Transport.Json(new ItemsResult { Items = items, TotalRecordCount = items.Count });
    }

    /// <summary>歌曲／收藏是一张 44 的曲目表，专辑／艺术家／歌单是一面 170 的方形封面墙。</summary>
    private static async Task SectionShapeAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(TypedPage(fixture.Transport, request.Query));
        using var library = fixture.Library();
        await library.ReloadAsync();
        Require(library.Rows.Count == 6 && library.TrackViewVisibility == Visibility.Visible
            && library.WallVisibility == Visibility.Collapsed, "歌曲分区没有用曲目表");
        Require(library.Rows[0].Width == 44 && !library.Rows[0].Indicators, "曲目行不是 44 的方图");
        Require(library.Rows[0].Subtitle == "独立音乐人 · 城市漫游",
            "整库列表第二行不是「艺术家 · 专辑」：" + library.Rows[0].Subtitle);
        Require(library.CountLabel == "6 首" && library.ColumnHeaderVisibility == Visibility.Visible,
            "歌曲读数或列头不对：" + library.CountLabel);

        await library.SelectAsync(MusicSection.Albums);
        Require(library.WallVisibility == Visibility.Visible && library.TrackViewVisibility == Visibility.Collapsed,
            "专辑分区没有换成封面墙");
        Require(library.ColumnHeaderVisibility == Visibility.Collapsed, "封面墙上还留着曲目表的列头");
        Require(library.Rows[0].Width == 170, "封面墙格子不是 170");
        Require(library.Rows[0].Subtitle == "独立音乐人", "专辑第二行不是艺术家：" + library.Rows[0].Subtitle);
        Require(library.CountLabel == "6 张", "专辑读数不是「6 张」：" + library.CountLabel);

        await library.SelectAsync(MusicSection.Artists);
        Require(library.CountLabel == "6 位", "艺术家读数不是「6 位」：" + library.CountLabel);
        Require(library.Rows[0].Subtitle == "", "艺术家第二行不该编一个数出来：" + library.Rows[0].Subtitle);
    }

    /// <summary>专辑容器里，第二行不再把专辑名写第二遍。</summary>
    private static async Task AlbumRowSubtitleAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(TypedPage(fixture.Transport, request.Query));
        using var library = fixture.Library(EmbyItemType.MusicAlbum, "album-1");
        await library.ReloadAsync();
        Require(library.Rows[0].Subtitle == "独立音乐人", "专辑页曲目第二行仍写着专辑名：" + library.Rows[0].Subtitle);
    }

    private static async Task PlayingMarkAsync()
    {
        await using var fixture = new Fixture();
        fixture.Transport.Reply = (request, _) => Task.FromResult(Page(fixture.Transport, request.Query));
        using var library = fixture.Library();
        await library.ReloadAsync();
        var key = library.Rows[3].Item.IdentityKey;
        library.MarkPlaying(key);
        Require(library.Rows[3].IsPlaying && library.Rows.Count(row => row.IsPlaying) == 1, "标记没有落到那一行");
        library.MarkPlaying("");
        Require(library.Rows.All(row => !row.IsPlaying), "停止后仍留着标记");
        library.MarkPlaying(key);
        await library.ReloadAsync();
        Require(library.Rows[3].IsPlaying, "重新载入后丢了正在播放标记");
    }

    /// <summary>曲目表那一行靠身份键认人：同一台服务器换曲要跟着换，停止要清空。</summary>
    private static async Task CurrentKeyAsync()
    {
        await using var fixture = new Fixture();
        var a = fixture.Track("a");
        var b = fixture.Track("b");
        var play = fixture.Music.PlayAsync(a, [a, b]);
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        await fixture.Backend.Handles[0].Listening.Task;
        Require(fixture.Music.CurrentKey == a.IdentityKey, "起播后没有记下正在播放的身份键");
        fixture.Backend.Handles[0].End();
        await UntilAsync(() => fixture.Backend.Handles.Length == 2);
        await fixture.Backend.Handles[1].Listening.Task;
        Require(fixture.Music.CurrentKey == b.IdentityKey, "自动下一曲后身份键没有跟着换");
        await fixture.Music.StopAsync();
        await play;
        Require(fixture.Music.CurrentKey.Length == 0, "停止后仍留着正在播放的身份键");
    }

    private static async Task LyricsAsync()
    {
        await using var fixture = new Fixture();
        var play = fixture.Music.PlayAsync(fixture.Track("lyrics"));
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        var handle = fixture.Backend.Handles[0];
        handle.DisplayTags.Add("Lyrics");
        handle.Metadata["Lyrics"] = "[00:01.00]第一句\n[00:05.00]第二句";
        handle.Publish(0);
        await UntilUiAsync(fixture, () => fixture.Music.HasLyrics);
        Require(fixture.Music.Lyrics.Count == 2 && fixture.Music.LyricsSynced, "内嵌歌词没有按时间轴装进列表");
        Require(fixture.Music.LyricsListVisibility == Visibility.Visible, "有歌词时列表仍收起");

        handle.Publish(6);
        await UntilUiAsync(fixture, () => ReferenceEquals(fixture.Music.ActiveLyric, fixture.Music.Lyrics[1]));
        Require(fixture.Music.Lyrics[0].ActiveOpacity < 1 && Math.Abs(fixture.Music.Lyrics[1].ActiveOpacity - 1) < 0.01,
            "高亮没有跟着播放进度走");

        await fixture.Music.StopAsync();
        await play;
        Require(!fixture.Music.HasLyrics && fixture.Music.Lyrics.Count == 0, "停止后仍留着上一首的歌词");
    }

    private static async Task LyricsNoteAsync()
    {
        await using var fixture = new Fixture();
        var music = fixture.Music;
        // 和播放页的单向绑定一样，只在收到提示的属性通知时重新读取可见性。
        var note = music.LyricsNoteVisibility;
        var shown = false;
        music.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(music.LyricsNoteVisibility)) return;
            note = music.LyricsNoteVisibility;
            shown |= note == Visibility.Visible;
        };
        var tracks = new[] { fixture.Track("plain"), fixture.Track("synced"), fixture.Track("plain-again"),
            fixture.Track("empty"), fixture.Track("plain-last") };
        var play = music.PlayAsync(tracks[0], tracks);
        try
        {
            await LoadAsync(0, "首句\n第二句", false);
            await LoadAsync(1, "[00:00]同步首句\n[00:05]同步第二句", true);
            await LoadAsync(2, "换曲首句\n换曲第二句", false);
            await LoadAsync(3, null, false);
            await LoadAsync(4, "末曲首句\n末曲第二句", false);
        }
        finally
        {
            await music.StopAsync();
            await play;
        }
        fixture.Ui.Drain();
        Require(note == Visibility.Collapsed && !music.HasLyrics && music.Lyrics.Count == 0,
            "停止后纯文本提示或歌词未清空");
        Require(fixture.Notices.IsEmpty && fixture.Transport.Requests.All(request => request.Method == HttpMethod.Get),
            "歌词换曲流程出现错误通知或服务端写入");

        async Task LoadAsync(int index, string? lyrics, bool synced)
        {
            shown = false;
            if (index > 0) fixture.Backend.Handles[index - 1].End();
            await UntilAsync(() => fixture.Backend.Handles.Length == index + 1);
            var handle = fixture.Backend.Handles[index];
            await handle.Listening.Task;
            var id = tracks[index].Id;
            Require(music.CurrentItem?.Id == id && music.LyricsLoading && music.Lyrics.Count == 0
                && note == Visibility.Collapsed, $"{id} 准备时未清空前曲歌词或提示");
            if (lyrics is not null)
            {
                handle.DisplayTags.Add("Lyrics");
                handle.Metadata["Lyrics"] = lyrics;
            }
            handle.Publish(0);
            await UntilUiAsync(fixture, () => !music.LyricsLoading);
            Require(music.Lyrics.Count == (lyrics is null ? 0 : 2) && music.LyricsSynced == synced
                && music.HasLyrics == (lyrics is not null), $"{id} 歌词加载结果不符");
            var expected = lyrics is not null && !synced ? Visibility.Visible : Visibility.Collapsed;
            Require(music.LyricsNoteVisibility == expected && note == expected && shown == (expected == Visibility.Visible),
                $"{id} 纯文本歌词提示通知不符，期望 {expected}，绑定读到 {note}，期间显示过 {shown}");
        }
    }

    private static async Task ServerLyricsAsync()
    {
        await using var fixture = new Fixture(MediaServerKind.FnMusic);
        fixture.Transport.ServerLyrics = "[00:01.00]服务器第一句\n[00:05.00]服务器第二句";
        var play = fixture.Music.PlayAsync(fixture.Track("lyrics"));
        await UntilAsync(() => fixture.Backend.Handles.Length == 1);
        fixture.Backend.Handles[0].Publish(0);
        await UntilUiAsync(fixture, () => fixture.Music.HasLyrics);
        Require(fixture.Music.Lyrics.Count == 2 && fixture.Music.LyricsSynced, "服务器歌词没有按时间轴装进列表");
        Require(fixture.Transport.Requests.Any(request => request.Path.EndsWith("/lyric/list", StringComparison.Ordinal)
            && request.Query.Contains("trackGUID=lyrics", StringComparison.Ordinal)), "没有向飞牛音乐请求 lyric/list");

        fixture.Backend.Handles[0].Publish(6);
        await UntilUiAsync(fixture, () => ReferenceEquals(fixture.Music.ActiveLyric, fixture.Music.Lyrics[1]));
        Require(fixture.Music.Lyrics[0].ActiveOpacity < 1 && Math.Abs(fixture.Music.Lyrics[1].ActiveOpacity - 1) < 0.01,
            "服务器歌词的高亮没有跟着播放进度走");

        await fixture.Music.StopAsync();
        await play;
        Require(!fixture.Music.HasLyrics && fixture.Music.Lyrics.Count == 0, "停止后仍留着服务器歌词");
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        { if (condition()) return; await Task.Delay(5); }
        throw new TimeoutException("未收到预期的真实控制流事件");
    }

    /// <summary>状态与歌词回填都排在 UI 队列里；等到条件成立前每轮把队列跑掉。</summary>
    private static async Task UntilUiAsync(Fixture fixture, Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            fixture.Ui.Drain();
            if (condition()) return;
            await Task.Delay(5);
        }
        throw new TimeoutException("未收到预期的界面回填");
    }
}
