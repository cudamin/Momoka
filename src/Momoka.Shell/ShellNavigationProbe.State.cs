using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.Diagnostics;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using Windows.Foundation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task ResumeQueryAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        fixture.Transport.Reply = (request, _) => Query(request, "StartIndex") is { } offset
            ? Task.FromResult(Items(20, 100, "page" + offset)) : Task.FromResult(FakeTransport.Standard(request));
        using var vm = fixture.Library();
        await vm.ReloadAsync();
        vm.Cancel();
        vm.Resume();
        await UntilAsync(() => !vm.Busy);
        await vm.LoadUntilAsync(25);
        Require(vm.Cards.Count == 40 && vm.Cards[20].Item.Id.StartsWith("page20", StringComparison.Ordinal),
            "切回 Emby 必须恢复查询并接收下一页");
    }

    /// <summary>
    /// 剧页的集列表是一条全季列表：一次问全剧（不带 SeasonId），按播出时间排；季锚点换一季只换标题和
    /// 集带起点，不再把别的季从列表里拿走。2026-11-03 用户令的第一、三、四条合在这里量。
    /// <para>
    /// 旧的三条切季用例（撤销旧请求／目标失败／空季）测的是「换季按季重读」那条已经不存在的路；它们随
    /// 2026-11-03 的改动一起退休，换成这条核对新契约的用例。
    /// </para>
    /// </summary>
    private async Task EpisodeSeasonAnchorAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();

        var first = Episode("a");
        first.PremiereDate = new DateTimeOffset(2014, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var second = Episode("b");
        second.PremiereDate = new DateTimeOffset(2014, 2, 1, 0, 0, 0, TimeSpan.Zero);

        fixture.Transport.Reply = (request, _) =>
        {
            // 剧页那一趟不带 SeasonId；回两季各一集，且第二季的日期晚于第一季。
            if (request.RequestUri!.AbsolutePath.EndsWith("/Episodes", StringComparison.Ordinal)
                && Query(request, "SeasonId") is null)
                return Task.FromResult(Json(new { Items = new[] { first, second } }));

            return Task.FromResult(FakeTransport.Standard(request));
        };

        using var vm = fixture.Detail();
        await vm.ReloadAsync();

        Require(vm.Episodes.Count == 2, $"剧页没有拿到全季集列表：{vm.Episodes.Count} 集");
        Require(vm.Seasons.Count == 2 && vm.CanPickEpisodeSeason, "两季的剧页季锚点不可切");
        Require(vm.SelectedSeason?.Id == "a", $"剧页锚点不是第一季：{vm.SelectedSeason?.Name}");
        Require(vm.PlayTarget?.Id == "ep-a", $"播放落点不是播出最早的集：{vm.PlayTarget?.Id}");
        Require(vm.EpisodeShelf?.Title.Contains(vm.SelectedSeason!.Name, StringComparison.Ordinal) == true
                && vm.EpisodeShelf.Title.Contains("更多来自", StringComparison.Ordinal)
                && !vm.EpisodeShelf.Title.Contains("集，已看", StringComparison.Ordinal),
            $"集列表标题没有写锚点季（或还带着集数）：{vm.EpisodeShelf?.Title}");

        var before = fixture.Transport.Requests.Count;
        vm.SelectedSeason = vm.Seasons.Last();
        await SettleAsync();

        Require(fixture.Transport.Requests.Count == before, "换季锚点又问了服务器");
        Require(vm.Episodes.Count == 2 && vm.PlayTarget?.Id == "ep-a",
            "换季锚点把全季列表或播放落点换掉了");
        Require(vm.EpisodeShelf?.Title.Contains(vm.SelectedSeason!.Name, StringComparison.Ordinal) == true,
            $"换季锚点后标题没跟着走：{vm.EpisodeShelf?.Title}");
        Require(vm.SelectEpisodeSeason(vm.Seasons.First()) == 0
                && vm.SelectEpisodeSeason(vm.Seasons.Last()) == 1,
            "换季没有给出正确的第一张卡位置");
    }

    private async Task NavigationRestoreRaceAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        var request = LibraryRequest.Search(fixture.Services, "old");
        request.LoadedCount = 60;
        request.ScrollOffset = 300;
        var page = new LibraryPage();
        page.ViewModel.Attach(request, fixture.Actions, fixture.SettingsService, fixture.Session, fixture.Images, fixture.Capabilities);
        Field(page, "_released", false);
        Field(page, "_navigation", 1);
        var reply = Pending<HttpResponseMessage>();
        var entered = Pending<bool>();
        var newRequests = 0;
        fixture.Transport.Reply = (message, _) =>
        {
            if (Query(message, "SearchTerm") == "old")
            {
                entered.TrySetResult(true);
                return reply.Task;
            }
            newRequests++;
            return Task.FromResult(Items(20, 200, "new"));
        };
        try
        {
            var restoring = (Task)Call(page, "LoadNavigationAsync", request, 1)!;
            await entered.Task;
            await page.ViewModel.SearchAsync("new");
            reply.SetResult(Items(20, 200, "old"));
            await restoring;
            Require(newRequests == 1 && page.ViewModel.Cards.Count == 20,
                "旧导航恢复给新搜索补页或恢复了旧位置");
        }
        finally
        {
            reply.TrySetResult(Items(20, 200));
            page.Release();
            page.ViewModel.Dispose();
        }
    }

    private async Task PagingFailureAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        var count = 0;
        fixture.Transport.Reply = (request, _) => Query(request, "StartIndex") is not { } offset ? Task.FromResult(FakeTransport.Standard(request))
            : Task.FromResult(offset == "0" ? Items(20, 200) : Fail());
        HttpResponseMessage Fail() { count++; return new HttpResponseMessage(HttpStatusCode.InternalServerError); }
        using var vm = fixture.Library();
        await vm.ReloadAsync();
        await vm.LoadUntilAsync(120);
        Require(count == 1 && vm.Cards.Count == 20 && !vm.Busy, "失败分页必须立即结束且保留已读卡片");
    }

    private async Task PagingCancelAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        var entered = Pending<bool>();
        var reply = Pending<HttpResponseMessage>();
        var count = 0;
        fixture.Transport.Reply = (request, _) =>
        {
            if (Query(request, "StartIndex") is not { } offset) return Task.FromResult(FakeTransport.Standard(request));
            if (offset == "0") return Task.FromResult(Items(20, 200));
            count++;
            entered.TrySetResult(true);
            return reply.Task;
        };
        using var vm = fixture.Library();
        await vm.ReloadAsync();
        var pending = vm.LoadUntilAsync(120);
        await entered.Task;
        vm.Cancel();
        reply.SetResult(Items(20, 200, "late"));
        await pending;
        await SettleAsync();
        Require(count == 1 && vm.Cards.Count == 20 && !vm.Busy, "离页后补页不能重新启动");
    }

    private async Task QueryFailureAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        fixture.Transport.Reply = (request, _) => Query(request, "SearchTerm") is not { } term ? Task.FromResult(FakeTransport.Standard(request))
            : Task.FromResult(term == "first" ? Items(20, 200, "first") : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var vm = fixture.Library();
        await vm.ReloadAsync();
        await vm.SearchAsync("second");
        var count = fixture.Transport.Requests.Count;
        vm.LoadMore();
        await SettleAsync();
        Require(count == fixture.Transport.Requests.Count && vm.Cards.All(card => card.Item.Id.StartsWith("first", StringComparison.Ordinal)),
            "新查询失败后不允许旧数量作为新偏移");
    }

    private async Task SearchStateAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        var calls = 0;
        fixture.Transport.Reply = (request, _) => Query(request, "SearchTerm") is null ? Task.FromResult(FakeTransport.Standard(request))
            : Task.FromResult(++calls == 1 ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : Items(1, 1));
        var request = LibraryRequest.Search(fixture.Services);
        using var vm = new LibraryViewModel();
        vm.Attach(request, fixture.Actions, fixture.SettingsService, fixture.Session, fixture.Images, fixture.Capabilities);
        await vm.SearchAsync("submitted");
        await vm.SearchAsync("submitted");
        Require(calls == 2 && vm.Cards.Count == 1 && request.SearchTerm == "submitted", "同词必须可重试且原导航载荷保存新词");
        using var returned = new LibraryViewModel();
        returned.Attach(request, fixture.Actions, fixture.SettingsService, fixture.Session, fixture.Images, fixture.Capabilities);
        Require(returned.SearchText == "submitted" && returned.Heading.Contains("submitted", StringComparison.Ordinal), "返回重建丢失搜索词");
        var oldResponse = Pending<HttpResponseMessage>();
        var repeatCalls = 0;
        fixture.Transport.Reply = (_, _) => ++repeatCalls == 1 ? oldResponse.Task
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var oldSearch = vm.SearchAsync("repeat");
        await vm.SearchAsync("repeat");
        oldResponse.TrySetResult(Items(1, 1));
        await oldSearch;
        Require(fixture.Settings.Ui.RecentSearches.Values.SelectMany(entries => entries).All(entry => entry.Term != "repeat"),
            "同词旧查询在取消后仍写入最近搜索");
    }

    private async Task PlaybackBusyAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        using var vm = fixture.Library();
        await vm.ReloadAsync();
        var reply = Pending<HttpResponseMessage>();
        fixture.Transport.Reply = (request, _) => Query(request, "SearchTerm") is null ? Task.FromResult(FakeTransport.Standard(request)) : reply.Task;
        var loading = vm.SearchAsync("second");
        try
        {
            Require(vm.Busy && !vm.PlayAllCommand.CanExecute(null) && !vm.PlayRandomCommand.CanExecute(null), "新查询中旧卡片不能组成播放列表");
            await vm.PlayAllAsync();
            Require(fixture.Actions.Plays == 0, "播放入口未守忙碌状态");
        }
        finally { reply.TrySetResult(Items(1, 1)); await loading; }
    }

    private async Task JumpCancelAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        using var vm = fixture.Library();
        await vm.ReloadAsync();
        var reply = Pending<HttpResponseMessage>();
        var entered = Pending<bool>();
        var counts = 0;
        fixture.Transport.Reply = (request, _) =>
        {
            if (Query(request, "Limit") != "0") return Task.FromResult(FakeTransport.Standard(request));
            counts++;
            entered.TrySetResult(true);
            return reply.Task;
        };
        var jump = vm.JumpToAsync("Z");
        await entered.Task;
        await vm.SearchAsync("new");
        reply.SetResult(Items(0, 100));
        Require(await jump is null && counts == 1, "已过期字母跳转不允许发第二次计数或补页");
    }

    private async Task DetailWriteAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        using var vm = fixture.Detail();
        await vm.ReloadAsync();
        var reply = Pending<HttpResponseMessage>();
        var entered = Pending<bool>();
        fixture.Transport.Reply = (request, _) =>
        {
            if (!request.RequestUri!.AbsolutePath.Contains("PlayedItems", StringComparison.Ordinal)) return Task.FromResult(FakeTransport.Standard(request));
            entered.TrySetResult(true);
            return reply.Task;
        };
        var writing = vm.ToggleWatchedCommand.ExecuteAsync(null);
        await entered.Task;
        vm.Cancel();
        await fixture.SelectAsync("b.invalid");
        var count = fixture.Transport.Requests.Count;
        reply.SetResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        await writing;
        Require(fixture.Transport.Requests.Count == count, "旧写入完成后重新读取了详情");
    }

    /// <summary>元素在根坐标里的矩形；树内弹层的孩子也在这套坐标里（<c>null</c> 就是视觉树根）。</summary>
    private static Rect Box(FrameworkElement element) =>
        element.TransformToVisual(null).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    /// <summary>
    /// 电影／剧／季三页尾部那一份文件选项（<c>PickerPanel</c>）展开态的宽度与位置 —— 用户 2026-10-16
    /// 两条令：「选择栏展开后会触发自动收缩导致选择栏与右侧的组件重叠」、「展开后自动调整选择框长度适配
    /// 选择项中最长的那一条」。
    /// <para>
    /// 框架在弹层打开那一拍会把选中项的文本收掉（模板的 DropDownOpened 态把 <c>ContentPresenter</c> 置零），
    /// 框的期望宽度随即塌回 <see cref="FrameworkElement.MinWidth"/>；而弹层是按<em>最宽</em>那条轨道名撑的。
    /// 整排跟着重排，右边那一颗往左挪进弹层底下 —— 屏上就是那句「与右侧的组件重叠」。这一条钉的就是展开态
    /// 那两个数：**框不许比闭合时窄**，**弹层不许探出框的右沿**（探出去多少就压住右邻多少）。宽版式那一档
    /// 还要在这一排被撑宽之后仍然没人出界（<see cref="DetailPage.PickerFit"/> 那一条的老判据）。
    /// </para>
    /// <para>
    /// 三条轨道名长短分明，是为了让「塌回 MinWidth」和「按最宽那条撑开」在读数里分得开；窗口取 1280 DIP
    /// 那一档，尾部那一份在四种页面上都画得出来。读数落在 <c>detail-picker-open.txt</c>。
    /// </para>
    /// </summary>
    private async Task PickerDropDownAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        var image = await FixtureImageAsync();
        var movie = Movie("movie-picker");
        movie.Name = "离线电影 · 文件选项下拉";
        movie.ImageTags["Primary"] = "fixture";
        movie.ImageTags["Art"] = "fixture";
        movie.MediaSources =
        [
            new()
            {
                Id = "source-a",
                Name = "离线版本 · 2160p",
                Container = "mkv",
                MediaStreams =
                [
                    new() { Index = 0, Type = "Video", Codec = "hevc", Width = 3840, Height = 2160 },
                    new() { Index = 1, Type = "Audio", DisplayTitle = "English · DTS-HD Master Audio 7.1 · 导演评论及制作团队特别解说完整音轨", IsDefault = true },
                new() { Index = 3, Type = "Audio", DisplayTitle = "中文 · AAC 2.0" },
                    new() { Index = 2, Type = "Subtitle", DisplayTitle = "简体中文／English · 双语特效字幕", IsDefault = true },
                    new() { Index = 3, Type = "Audio", DisplayTitle = "Chinese · FLAC stereo · 默认" },
                    new() { Index = 4, Type = "Audio", DisplayTitle = "Chinese · DTS-HD MA 5.1" },
                    new() { Index = 5, Type = "Audio", DisplayTitle = "Chinese · AC3 stereo" },
                    new() { Index = 6, Type = "Audio", DisplayTitle = "Chinese · AC3 5.1" },
                    new() { Index = 7, Type = "Audio", DisplayTitle = "Japanese · AAC stereo" },
                    new() { Index = 8, Type = "Audio", DisplayTitle = "English · AC3 stereo" }
                ]
            }
        ];
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image) });
            if (path.EndsWith("/Items/movie-picker", StringComparison.Ordinal)) return Task.FromResult(Json(movie));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        var frame = new Frame();
        var readings = new List<string>();
        _root.Children.Add(frame);
        try
        {
            frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, movie));
            var page = (DetailPage)frame.Content;
            var vm = page.ViewModel;
            await UntilAsync(() => page.IsReady && vm.AudioTracks.Count > 3 && vm.SelectedAudio is not null);
            await ResizeResponsiveAsync(page, 1280, 900);
            await LayoutAsync(page);
            // 角标艺术图是异步解码的：先让它进树并布完，否则第一次量到的是还没让出右栏的旧宽度，
            // 快速开关后右栏才收到图片宽度，看起来就像展开把选择框压窄了。
            try { await UntilAsync(() => Get<Image>(page, "CornerArt") is { Visibility: Visibility.Visible, ActualWidth: > 0 }, 80); }
            catch (TimeoutException) { Log.Info("文件选项", "角标艺术图未在等待窗口内就绪，按当前布局继续量取"); }
            await LayoutAsync(page);
            var audio = Get<EgPicker>(page, vm.IsCompact ? "AudioPicker" : "ColumnAudioPicker");
            void RecordPicker(string stage)
            {
                var box = Box(audio);
                var parent = (FrameworkElement)audio.Parent;
                var parentBox = Box(parent);
                var presenter = Descendants(audio).OfType<ContentPresenter>()
                    .FirstOrDefault(element => element.Name == "ContentPresenter");
                var selected = audio.SelectedItem as TrackRow;
                var expected = audio.SelectionTextMemberPath == nameof(TrackRow.ShortText) ? selected?.ShortText : selected?.Text;
                var type = presenter?.Content?.GetType().Name ?? "null";
                readings.Add($"正文 {stage}：成员 {audio.SelectionTextMemberPath ?? "无"}，索引 {audio.SelectedIndex}，"
                    + $"同一选中项 {ReferenceEquals(audio.SelectedItem, vm.SelectedAudio)}，正文类型 {type}，"
                    + $"正文等于成员 {presenter?.Content is string text && text == expected}，"
                    + $"ContentTemplate为空 {presenter?.ContentTemplate is null}，"
                    + $"Selector为空 {presenter?.ContentTemplateSelector is null}，"
                    + $"正文 {(presenter?.Content as string) ?? "<非字符串>"}；"
                    + $"框 {box.Width:0.00}×{box.Height:0.00}/Width={audio.Width}，"
                    + $"正文尺寸 {presenter?.ActualWidth:0.00}×{presenter?.ActualHeight:0.00}、"
                    + $"期望 {presenter?.DesiredSize.Width:0.00}×{presenter?.DesiredSize.Height:0.00}，"
                    + $"父宽 {parentBox.Width:0.00}、剩余 {parentBox.Right - box.Left:0.00}");
            }
            Task SettlePickerAsync() => ProbeLayoutStability.WaitAsync(() =>
            {
                page.UpdateLayout();
                var box = Box(audio);
                var parent = (FrameworkElement)audio.Parent;
                var parentBox = Box(parent);
                var open = audio.IsDropDownOpen;
                return new(page.IsReady && audio.XamlRoot is not null && box.Width > 0 && box.Height > 0
                    && Math.Abs(vm.PageWidth - 1280) < 0.6
                    && (open || double.IsNaN(audio.Width)),
                    [box.Left, box.Top, box.Width, box.Height, parentBox.Left, parentBox.Width,
                        vm.PageWidth, Get<Grid>(page, "HeroContent").ActualHeight]);
            }, () => Task.Delay(25), "文件选项");
            // 第 0 条是最长的（它自己就比 MinWidth 宽）、第 5 条是最短的（闭合时正好贴在 MinWidth 上）——
            // 用户那张实拍里塌下去的正是后一种。
            foreach (var index in new[] { 0, 5 })
            {
                if (index >= vm.AudioTracks.Count) continue;
                vm.SelectedAudio = vm.AudioTracks[index];
                await SettlePickerAsync();
                var closed = Box(audio);
                RecordPicker($"选中{index}开前");
                // Close and reopen in the same dispatcher turn: the first queued sizing
                // callback must not acquire the next dropdown's width/event ownership.
                audio.IsDropDownOpen = true;
                audio.IsDropDownOpen = false;
                await SettlePickerAsync();
                RecordPicker($"选中{index}快速开关后");
                Require(double.IsNaN(audio.Width), "快速开关后旧回调仍钉住闭合框宽度");
                audio.IsDropDownOpen = true;
                await SettleAsync();
                await SettleAsync();
                var open = Box(audio);
                var list = audio.PopupPart?.Child is FrameworkElement panel ? Box(panel) : default;
                var fit = page.PickerFit();
                readings.Add($"选中 {index}：闭合 {closed.Left:0}–{closed.Right:0}"
                    + $" → 展开 {open.Left:0}–{open.Right:0}（宽 {open.Width:0}）"
                    + $"，弹层 {list.Left:0}–{list.Right:0}（上 {list.Top:0} 下 {list.Bottom:0}）"
                    + $"，根 {_root.XamlRoot.Size.Width:0}×{_root.XamlRoot.Size.Height:0}"
                    + $"，选中项 {vm.SelectedAudio?.Text}；{fit.Detail}");
                Require(open.Width >= closed.Width - 0.5,
                    $"展开后选择框反而窄了：{closed.Width:0} → {open.Width:0}");
                Require(list.Right <= open.Right + 0.5,
                    $"弹层探出选择框右沿 {list.Right - open.Right:0} 像素，压住了右边那一颗");
                // 封顶不能把弹层收没了（2026-11-08 那条 MaxWidth 的第一版就是这样：读数 366–366，右沿那条
                // 断言反而绿了）。框架保证弹层至少和框一样宽，这里就按那一条量。
                Require(list.Width >= open.Width - 0.5,
                    $"弹层比选择框还窄：{list.Width:0} 对 {open.Width:0}");
                Require(fit.Ok, fit.Detail);
                if (index == 0) await SaveProbeScreenAsync("detail-picker-open-screen.png", audio.PopupPart!);
                audio.IsDropDownOpen = false;
                await SettlePickerAsync();
                RecordPicker($"选中{index}最终关闭后");
                // 收起之后要回到内容撑出来的宽度：展开态那个数不许留在身上。
                Require(Math.Abs(Box(audio).Width - closed.Width) < 0.5,
                    $"收起后选择框没有回到原来的宽度：{Box(audio).Width:0} 对 {closed.Width:0}");
                Require(double.IsNaN(audio.Width), "关闭后仍保留展开态Width");
            }
            Require(fixture.Actions.Plays == 0, "文件选项展开检查意外请求播放");
        }
        finally
        {
            try { File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "detail-picker-open.txt"), readings); }
            finally
            {
                (frame.Content as IShellContent)?.Release();
                _root.Children.Remove(frame);
                ResizeInspect(1420, 980);
            }
        }
    }

    private async Task DetailPickerLayoutAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        // 前一条用例可能把窗口留在最大化上；先恢复普通窗口，再按真实客户区 DIP 缩放，
        // 避免要求 1280 却仍读到整块工作区。和 DetailResponsive 使用同一恢复流程。
        if (_window!.IsMaximized) _window.ToggleMaximize();
        await SettleAsync();
        var image = await FixtureImageAsync();
        var series = Series();
        series.ImageTags["Primary"] = "fixture";
        series.ImageTags["Art"] = "fixture";
        var source = new MediaSource
        {
            Id = "source-a",
            Name = "离线版本 · Extended.Directors.Cut.2160p.UHD.BluRay.REMUX.Dolby.Vision.HDR10.HEVC.TrueHD.Atmos",
            Size = (long)(64.5 * 1024 * 1024 * 1024),
            Container = "mkv",
            MediaStreams =
            [
                new() { Index = 0, Type = "Video", Codec = "hevc", Width = 3840, Height = 2160 },
                new() { Index = 1, Type = "Audio", DisplayTitle = "English · DTS-HD Master Audio 7.1 · 导演评论及制作团队特别解说完整音轨", IsDefault = true },
                new() { Index = 3, Type = "Audio", DisplayTitle = "中文 · AAC 2.0" },
                new() { Index = 2, Type = "Subtitle", DisplayTitle = "简体中文／English · 双语特效字幕 · 完整对白、歌曲翻译及制作人员说明", IsDefault = true }
            ]
        };
        var episode = Episode("a");
        episode.Name = "离线单集 · 文件选项宽度验证";
        episode.SeriesName = series.Name;
        episode.ParentIndexNumber = 1;
        episode.MediaSources = [source, new() { Id = "source-b", Name = "离线版本 · 1080p", Size = 512L * 1024 * 1024, Container = "mkv", MediaStreams = source.MediaStreams }];
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image) });
            if (path.EndsWith("/Items/show", StringComparison.Ordinal)) return Task.FromResult(Json(series));
            if (path.EndsWith("/Items/ep-a", StringComparison.Ordinal)) return Task.FromResult(Json(episode));
            if (path.EndsWith("/Episodes", StringComparison.Ordinal)) return Task.FromResult(Json(new { Items = new[] { episode } }));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        var frame = new Frame();
        var readings = new List<string>();
        _root.Children.Add(frame);
        try
        {
            frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, episode));
            var page = (DetailPage)frame.Content;
            var vm = page.ViewModel;
            await UntilAsync(() => page.IsReady && vm.StillImage is not null && vm.CornerImage is not null);
            foreach (var all in new[] { true, false })
            {
                if (!all)
                {
                    // 同一页隐藏已量过的行，覆盖隐藏控件仍保留旧尺寸的情况。
                    episode.MediaSources.RemoveAt(1);
                    source.MediaStreams.RemoveAll(stream => stream.Type == "Subtitle");
                    await vm.ReloadAsync();
                }
                Require(vm.Sources.Count == (all ? 2 : 1) && vm.AudioVisibility == Visibility.Visible
                    && vm.SourceVisibility == (all ? Visibility.Visible : Visibility.Collapsed)
                    && vm.SubtitleVisibility == (all ? Visibility.Visible : Visibility.Collapsed), "文件选项夹具显隐状态不符");
                Require(vm.Sources[0].Text == $"64.5 GB · {source.Name}"
                    && (!all || vm.Sources[1].Text == "512 MB · 离线版本 · 1080p"),
                    "版本选择没有在文件名前显示各自体积");
                vm.SelectedAudio = vm.AudioTracks[1];
                if (all) vm.SelectedSubtitle = vm.SubtitleTracks[2];
                foreach (var width in new[] { 760, 819, 820, 1064, 1280 })
                {
                    // 客户区目标先经过真实窗框差值换算；页、Body 和 VM 全部跟上后才读取文件选项布局。
                    await ResizeResponsiveAsync(page, width, 900);
                    await WaitDetailPageSizeAsync(page, width, $"文件选项布局/{(all ? "all" : "audio")}");
                    await LayoutAsync(page);
                    Require(Math.Abs(vm.PageWidth - width) < 0.6 && vm.IsCompact == (width < DetailHero.CompactFloor),
                        $"没有到达指定页面宽度：要求 {width}×900 DIP，实际 {vm.PageWidth:0.00}，"
                        + $"紧凑 {vm.IsCompact}（要求 {width < DetailHero.CompactFloor}）");
                    var fit = page.PickerFit();
                    var label = all ? "all" : "audio";
                    readings.Add($"{label} {width} DIP：{fit.Ok}；{fit.Detail}");
                    Require(fit.Ok, fit.Detail);
                    Require(fit.Detail.Contains("音频", StringComparison.Ordinal)
                        && fit.Detail.Contains("媒体源", StringComparison.Ordinal) == all
                        && fit.Detail.Contains("字幕", StringComparison.Ordinal) == all, "读入隐藏行或漏掉可见行：" + fit.Detail);
                    if (!vm.IsCompact || !all)
                        Require(fit.Detail.Contains($"摆成 {(all ? 3 : 1)} 行", StringComparison.Ordinal), "文件选项行数不符：" + fit.Detail);
                    await SaveProbeScreenAsync($"detail-pickers-{label}-{width}-screen.png");
                    if (all && width is 760 or 1280)
                    {
                        var sourcePicker = Get<EgPicker>(page, vm.ColumnPickersVisibility == Visibility.Visible
                            ? "ColumnSourcePicker" : "SourcePicker");
                        Require(ReferenceEquals(sourcePicker.SelectedItem, vm.SelectedSource)
                            && Descendants(sourcePicker).OfType<TextBlock>().Any(text => text.Text == vm.SelectedSource?.Text),
                            "收起态版本选择没有显示带体积的选中项");
                        sourcePicker.IsDropDownOpen = true;
                        try
                        {
                            await SettleAsync();
                            await SettleAsync();
                            Require(sourcePicker.PopupPart is { IsOpen: true, Child: FrameworkElement popup }
                                && vm.Sources.All(row => Descendants(popup).OfType<TextBlock>().Any(text => text.Text == row.Text)),
                                "展开态版本列表没有显示每版的体积与名称");
                            await SaveProbeScreenAsync($"detail-version-sizes-{width}-screen.png", sourcePicker.PopupPart!);
                        }
                        finally { sourcePicker.IsDropDownOpen = false; }
                    }
                    if (width != 1064) continue;
                    var picker = Get<EgPicker>(page, "ColumnAudioPicker");
                    try
                    {
                        picker.Width = vm.PageWidth + 400;
                        await LayoutAsync(page);
                        var overflow = page.PickerFit();
                        readings.Add($"{label} 超宽负对照：{overflow.Ok}；{overflow.Detail}");
                        Require(!overflow.Ok, "下拉超过本栏，PickerFit 却通过");
                    }
                    finally
                    {
                        picker.ClearValue(FrameworkElement.WidthProperty);
                        await LayoutAsync(page);
                    }
                    Require(page.PickerFit().Ok, "恢复下拉宽度后仍失败");
                }
            }
            Require(fixture.Actions.Plays == 0, "文件选项布局检查意外请求播放");
        }
        finally
        {
            try { File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "detail-picker-layout.txt"), readings); }
            finally
            {
                (frame.Content as IShellContent)?.Release();
                _root.Children.Remove(frame);
                ResizeInspect(1420, 980);
            }
        }
    }

    /// <summary>
    /// 文件选项那三行的竖距 —— 用户 2026-11-08：「调整媒体页面这三个选项的间距、让它们不管有没有选择框间距都
    /// 一致」。同一部片子上，音轨只有一条时音频那一行仍保留选择栏，加两条音轨也是同一颗；
    /// 三行的行高与行间空隙在两种状态下要是同一套数，否则换个文件就换一种节奏。
    /// <para>
    /// 量的是沉浸版式（<c>EnableImmersive = true</c>，运行时先打开再导航）：商店模式 2026-11-16 起只有一条
    /// 音轨时整行收起（用户令「只有一条音轨你弄什么选择栏」），单音轨那一半读数在那边不再成立。
    /// </para>
    /// <para>
    /// 量的都是根坐标里的矩形：视频那一行（纯文字）、音频那一行（外置标签 + 下拉）、字幕那一行（外置标签 + 下拉）。
    /// 两处空隙要彼此相等、均为收紧后的 6 DIP，纯文字那一行的高要
    /// 等于真下拉的高 —— <c>EgPickerRowHeight</c> 一旦和框架的 ComboBox 漂开，最后那一条就会红。
    /// 2026-11-15 用户令「加高选择框的高度」：行高从 28 到 36，间距仍是 6，四行一起抬。
    /// 2026-11-16 用户令「这个选择框弄扁一点」：36 收到 32，间距与四行一致的口径不变。
    /// </para>
    /// <para>
    /// 读数落在 <c>detail-picker-rhythm.txt</c>，两种状态各拍一张实屏
    /// （<c>detail-picker-rhythm-text-screen.png</c>／<c>-picker-screen.png</c>）。宽版式那一份才在片名栏里，
    /// 窗口取 1280 DIP 那一档；紧凑版式另有 <see cref="DetailPickerLayoutAsync"/> 检查。
    /// </para>
    /// </summary>
    private async Task PickerRowRhythmAsync()
    {
        using var fixture = CreateFixture();
        // 这一条量的是沉浸版式那三行的竖距；商店档单音轨会收起音频行，不在这条用例的范围里。
        fixture.Settings.Ui.EnableImmersive = true;
        await fixture.SelectAsync();
        // 前一条用例可能把窗口留在最大化上；先恢复普通窗口，再按真实客户区 DIP 缩放。
        if (_window!.IsMaximized) _window.ToggleMaximize();
        await SettleAsync();
        var image = await FixtureImageAsync();
        var movie = Movie("movie-rhythm");
        movie.Name = "离线电影 · 文件选项竖距";
        movie.ImageTags["Primary"] = "fixture";
        movie.ImageTags["Art"] = "fixture";
        var source = new MediaSource
        {
            Id = "source-a",
            Name = "离线版本 · 1080p",
            Size = 403L * 1024 * 1024,
            Container = "mkv",
            MediaStreams =
            [
                new() { Index = 0, Type = "Video", Codec = "av1", Width = 1920, Height = 1080 },
                new() { Index = 1, Type = "Audio", DisplayTitle = "OPUS stereo", IsDefault = true },
                new() { Index = 2, Type = "Subtitle", DisplayTitle = "简体中文", IsDefault = true },
                new() { Index = 3, Type = "Subtitle", DisplayTitle = "English" }
            ]
        };
        movie.MediaSources = [source];
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/Images/", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image) });
            if (path.EndsWith("/Items/movie-rhythm", StringComparison.Ordinal)) return Task.FromResult(Json(movie));
            return Task.FromResult(FakeTransport.Standard(request));
        };
        var frame = new Frame();
        var readings = new List<string>();
        _root.Children.Add(frame);
        try
        {
            frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, movie));
            var page = (DetailPage)frame.Content;
            var vm = page.ViewModel;
            await UntilAsync(() => page.IsReady && vm.AudioTracks.Count > 1 && vm.SubtitleTracks.Count > 2);
            await ResizeResponsiveAsync(page, 1280, 900);
            await WaitDetailPageSizeAsync(page, 1280, "文件选项竖距/初始宽窗");
            await LayoutAsync(page);
            Require(Math.Abs(vm.PageWidth - 1280) < 0.6 && !vm.IsCompact,
                $"1280×900 DIP 没有到达宽版式，片名栏那一份文件选项没有画出来："
                + $"实际页宽 {vm.PageWidth:0.00}，紧凑 {vm.IsCompact}");

            // 电影页上「视频：…」是片名栏里独立的一份（DetailVideoText），不是 ColumnPickers 里那条
            // （那条只给集页的宽版式）。它和下面那排在独立文件组里，所以视频与音频之间的空隙
            // 由 FileOptions.Spacing 给、音频与字幕之间由 ColumnPickers.Spacing 给 —— 两处都得是同一个数。
            // 单音轨和多音轨都保留音频选择栏，两处空隙都得保持同一套数。
            var stack = Get<StackPanel>(page, "FileOptions");
            var panel = Get<StackPanel>(page, "ColumnPickers");
            var videoText = Get<TextBlock>(page, "DetailVideoText");
            Require(videoText.Visibility == Visibility.Visible && videoText.ActualHeight > 0,
                "电影页上没有画「视频：…」那一行，量不到三行里的第一行");
            var video = (FrameworkElement)videoText.Parent;
            var audioPicker = Get<EgPicker>(page, "ColumnAudioPicker");
            var audio = (FrameworkElement)audioPicker.Parent;
            var subtitle = (FrameworkElement)Get<EgPicker>(page, "ColumnSubtitlePicker").Parent;
            var box = Get<EgPicker>(page, "ColumnSubtitlePicker");

            void Rhythm(string state)
            {
                var (v, a, s) = (Box(video), Box(audio), Box(subtitle));
                var first = a.Top - v.Bottom;
                var second = s.Top - a.Bottom;
                var height = Box(box).Height;
                readings.Add($"{state}：视频行 {v.Top:0.#}–{v.Bottom:0.#}（高 {v.Height:0.#}）、"
                    + $"音频行 {a.Top:0.#}–{a.Bottom:0.#}（高 {a.Height:0.#}）、"
                    + $"字幕行 {s.Top:0.#}–{s.Bottom:0.#}（高 {s.Height:0.#}），"
                    + $"空隙 {first:0.#}／{second:0.#}，选择框高 {height:0.#}，"
                    + $"Spacing {stack.Spacing:0.#}／{panel.Spacing:0.#}");
                Require(Math.Abs(first - second) < 0.5, $"{state}：两处空隙不一样：{first:0.#} 对 {second:0.#}");
                Require(Math.Abs(first - 6) < 0.5 && Math.Abs(height - 32) < 0.5,
                    $"{state}：不是 32 高、6 间距：高 {height:0.#}，间距 {first:0.#}");
                Require(Math.Abs(first - stack.Spacing) < 0.5,
                    $"{state}：视频与音频之间 {first:0.#}，片名栏的 Spacing 是 {stack.Spacing:0.#}");
                Require(Math.Abs(second - panel.Spacing) < 0.5,
                    $"{state}：音频与字幕之间 {second:0.#}，文件选项的 Spacing 是 {panel.Spacing:0.#}");
                Require(Math.Abs(v.Height - height) < 0.5,
                    $"{state}：纯文字那一行 {v.Height:0.#} 高，选择框是 {height:0.#} —— 有没有框会换竖距");
                Require(Math.Abs(a.Height - height) < 0.5,
                    $"{state}：音频那一行 {a.Height:0.#} 高，选择框是 {height:0.#}");
            }

            // 2026-11-16 用户令「只有一个能选你弄什么选择栏，直接显示就好」：单音轨这一行不再摆选择框，
            // 行本身和它的高（EgPickerRowHeight）还在，改由 ColumnAudioText 读出完整轨道名。
            Require(vm.AudioVisibility == Visibility.Visible && audioPicker.Visibility == Visibility.Collapsed
                && Get<TextBlock>(page, "ColumnAudioText").Visibility == Visibility.Visible
                && audio.ActualHeight > 0, "单音轨没有收成一行文字");
            Rhythm("单音轨（音频是文字）");
            await SaveProbeScreenAsync("detail-picker-rhythm-text-screen.png");

            source.MediaStreams.Add(new() { Index = 4, Type = "Audio", DisplayTitle = "国语 · AAC 2.0" });
            source.MediaStreams.Add(new() { Index = 5, Type = "Audio", DisplayTitle = "英语 · AAC 5.1" });
            await vm.ReloadAsync();
            await UntilAsync(() => page.IsReady && vm.AudioTracks.Count > 3);
            await LayoutAsync(page);
            Require(audioPicker.Visibility == Visibility.Visible && audioPicker.Items.Count == vm.AudioTracks.Count,
                "加了音轨之后音频选择栏没有同步全部选项");

            Rhythm("多音轨（音频是选择栏）");
            await SaveProbeScreenAsync("detail-picker-rhythm-picker-screen.png");
            var rejected = false;
            try
            {
                stack.Spacing = 10;
                await LayoutAsync(page);
                try { Rhythm("旧间距反例"); }
                catch (InvalidOperationException) { rejected = true; }
            }
            finally
            {
                stack.Spacing = 6;
                await LayoutAsync(page);
            }
            Require(rejected, "旧间距未被紧凑检查拒绝");
            Rhythm("恢复紧凑间距");
            foreach (var width in new[] { 1064, 760 })
            {
                await ResizeResponsiveAsync(page, width, 900);
                await WaitDetailPageSizeAsync(page, width, "文件选项竖距/切换宽度");
                await LayoutAsync(page);
                Require(Math.Abs(vm.PageWidth - width) < 0.6 && vm.IsCompact == (width < DetailHero.CompactFloor),
                    $"文件选项竖距没有到达指定页面宽度：要求 {width}×900 DIP，实际 {vm.PageWidth:0.00}，"
                    + $"紧凑 {vm.IsCompact}（要求 {width < DetailHero.CompactFloor}）");
                var fit = page.PickerFit();
                Require(fit.Ok, fit.Detail);
                readings.Add($"{width} DIP：{fit.Detail}");
                if (!vm.IsCompact) Rhythm($"{width} DIP");
                await SaveProbeScreenAsync($"detail-picker-rhythm-{width}-screen.png");
            }
            foreach (var visibility in new[] { Visibility.Visible, Visibility.Collapsed })
            {
                Require(DetailPage.FileOptionsVisibility(visibility, Visibility.Visible) == Visibility.Visible
                    && DetailPage.FileOptionsVisibility(Visibility.Visible, visibility) == Visibility.Visible,
                    "仍有内容时文件组被隐藏");
            }
            Require(DetailPage.FileOptionsVisibility(Visibility.Collapsed, Visibility.Collapsed) == Visibility.Collapsed,
                "空文件组留下间距");
            Require(fixture.Actions.Plays == 0, "文件选项竖距检查意外请求播放");
        }
        finally
        {
            try { File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "detail-picker-rhythm.txt"), readings); }
            finally
            {
                (frame.Content as IShellContent)?.Release();
                _root.Children.Remove(frame);
                ResizeInspect(1420, 980);
            }
        }
    }

    private async Task HiddenHomeAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        fixture.Settings.Ui.HomeRows = [new() { Key = HomeLayout.Resume, Visible = false }, new() { Key = HomeLayout.NextUp, Visible = false }];
        using var vm = new HomeViewModel();
        vm.Attach(fixture.Actions, [], fixture.SettingsService, fixture.Session, fixture.Images, fixture.Dispatcher);
        var count = fixture.Transport.Requests.Count;
        await vm.ReloadAsync();
        var extra = fixture.Transport.Requests.Skip(count).ToArray();
        Require(extra.Length == 0 && !vm.NoticeOpen,
            $"隐藏行和关闭轮播不应联网或报错（多出 {extra.Length} 条请求：{string.Join(" | ", extra)}；提示条「{vm.NoticeMessage}」）");

        // 定时检查那一拍（2026-10-16「有新媒体入库时主页不会自动刷新」加的）问的也是服务器：这一页上什么
        // 都没有的时候它同样不该问 —— 2026-10-18 之前它无条件问了一次 Items/Latest，就是这条检查抓到的。
        await vm.AutoRefreshAsync();
        var later = fixture.Transport.Requests.Skip(count).ToArray();
        Require(later.Length == 0, $"隐藏行和关闭轮播时定时检查还在问服务器（{string.Join(" | ", later)}）");
    }

    /// <summary>
    /// 「主页的继续观看标记已看之后要自动切换为下一集，如果没有下一集或者是电影标记已看后要移出继续观看」
    /// （用户令 2026-10-15）。走的是真那条路：卡片菜单那条命令 → 服务器写已看 → 那一格换掉或者撤掉。
    /// <para>
    /// 两个面子各走一遍 —— 主页那一排（<see cref="HomeViewModel"/>）和它点进去的那一页
    /// （<see cref="LibraryViewModel"/> 的继续观看那一页）。两处同源是 2026-09-22「一排 1 项、进去 9 项」
    /// 那次留下的规矩，所以这两条断言也必须一起钉。
    /// </para>
    /// </summary>
    private async Task WatchedResumeSlotAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        fixture.Transport.Reply = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/Items/Resume", StringComparison.Ordinal))
                return Task.FromResult(Json(new
                {
                    Items = new[] { Movie("movie"), ResumeEpisode("ep-3", "show"), ResumeEpisode("ep-12", "show-b") },
                    TotalRecordCount = 3
                }));
            if (path.EndsWith("/Shows/NextUp", StringComparison.Ordinal))
                return Task.FromResult(Query(request, "SeriesId") == "show"
                    ? Json(new { Items = new[] { ResumeEpisode("ep-4", "show") }, TotalRecordCount = 1 })
                    : Json(new { Items = Array.Empty<EmbyItem>(), TotalRecordCount = 0 }));
            return Task.FromResult(FakeTransport.Standard(request));
        };

        using var home = new HomeViewModel();
        home.Attach(fixture.Actions, [], fixture.SettingsService, fixture.Session, fixture.Images, fixture.Dispatcher);
        await home.ReloadAsync();
        await UntilAsync(() => home.Shelves.Count == 1 && home.Shelves[0].Cards.Count == 3);
        var shelf = home.Shelves[0];
        Require(shelf.Title == "继续观看", $"主页第一排该是继续观看，实际是「{shelf.Title}」");

        Require(shelf.Cards[1].Title == "剧名-show" && shelf.Cards[1].Subtitle == "S01E03 - ep-3",
            "首页继续观看初次加载没有互换剧名与集名");

        // 单集：那一格换成本剧的下一集，位置不动、总数不变。
        ItemCommands.ToggleWatched(fixture.Session, fixture.Actions, Card(shelf, "ep-3"), home.MarkedWatched);
        await UntilAsync(() => shelf.Cards.Any(card => card.Item.Id == "ep-4"));
        Require(shelf.Cards.Count == 3 && shelf.Cards[1].Item.Id == "ep-4",
            $"主页那一排：单集标记已看后该在原位换成下一集，实际 {Ids(shelf.Cards)}");

        Require(shelf.Cards[1].Title == "剧名-show" && shelf.Cards[1].Subtitle == "S01E04 - ep-4",
            "首页继续观看换集后丢失剧名与短横线格式");

        // 电影：整格撤掉。
        ItemCommands.ToggleWatched(fixture.Session, fixture.Actions, Card(shelf, "movie"), home.MarkedWatched);
        await UntilAsync(() => shelf.Cards.All(card => card.Item.Id != "movie"));
        Require(shelf.Cards.Count == 2 && shelf.Cards[0].Item.Id == "ep-4",
            $"主页那一排：电影标记已看后该移出继续观看，实际 {Ids(shelf.Cards)}");

        // 最后一集：这部剧没有下一集（NextUp 空），同样撤掉。
        ItemCommands.ToggleWatched(fixture.Session, fixture.Actions, Card(shelf, "ep-12"), home.MarkedWatched);
        await UntilAsync(() => shelf.Cards.All(card => card.Item.Id != "ep-12"));
        Require(shelf.Cards.Count == 1 && shelf.Cards[0].Item.Id == "ep-4",
            $"主页那一排：没有下一集该移出继续观看，实际 {Ids(shelf.Cards)}");
        home.Cancel();

        // 点进去的那一页：同一份判据、同一段收尾。
        using var page = new LibraryViewModel();
        page.Attach(
            LibraryRequest.ForRow(fixture.Services, HomeLayout.HomeRowTarget.Resume),
            fixture.Actions, fixture.SettingsService, fixture.Session, fixture.Images, fixture.Capabilities);
        await page.ReloadAsync();
        await UntilAsync(() => page.Cards.Count == 3);

        var first = page.Cards.First(card => card.Item.Id == "ep-3");
        ItemCommands.ToggleWatched(fixture.Session, fixture.Actions, first, page.MarkedWatched);
        await UntilAsync(() => page.Cards.Any(card => card.Item.Id == "ep-4"));
        Require(page.Cards.Count == 3 && page.Cards[1].Item.Id == "ep-4",
            $"继续观看那一页：单集标记已看后该在原位换成下一集，实际 {Ids(page.Cards)}");

        var movie = page.Cards.First(card => card.Item.Id == "movie");
        ItemCommands.ToggleWatched(fixture.Session, fixture.Actions, movie, page.MarkedWatched);
        await UntilAsync(() => page.Cards.All(card => card.Item.Id != "movie"));
        Require(page.Cards.Count == 2, $"继续观看那一页：电影标记已看后该移出，实际 {Ids(page.Cards)}");
        page.Cancel();
        static EmbyItem ResumeEpisode(string id, string series)
        {
            var item = Episode(id, series);
            item.SeriesName = "剧名-" + series;
            item.ParentIndexNumber = 1;
            item.IndexNumber = int.Parse(id[3..], System.Globalization.CultureInfo.InvariantCulture);
            return item;
        }
    }

    private static CardItem Card(CardShelf shelf, string id) =>
        shelf.Cards.FirstOrDefault(card => card.Item.Id == id)
            ?? throw new InvalidOperationException($"那一排上没有 {id}");

    private static string Ids(IEnumerable<CardItem> cards) => string.Join('、', cards.Select(card => card.Item.Id));

    private static EmbyItem Movie(string id) => new() { Id = id, Name = id, Type = EmbyItemType.Movie };

    private static EmbyItem Episode(string id, string series) => new()
    {
        Id = id,
        Name = id,
        Type = EmbyItemType.Episode,
        SeriesId = series,
        SeasonId = series + "-s1"
    };

    private static Task NotificationEmptyAsync()
    {
        using var vm = new NotificationsViewModel();
        var changed = false;
        vm.PropertyChanged += (_, args) => changed |= args.PropertyName == nameof(vm.EmptyVisibility);
        vm.ShowEmpty = true;
        Require(changed && vm.EmptyVisibility == Visibility.Visible, "空态派生属性漏通知");
        return Task.CompletedTask;
    }

    private async Task NotificationCancelAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        var reply = Pending<HttpResponseMessage>();
        var entered = Pending<bool>();
        fixture.Transport.Reply = (_, _) => { entered.TrySetResult(true); return reply.Task; };
        using var vm = new NotificationsViewModel();
        vm.Attach(fixture.Session, fixture.SettingsService);
        var shown = 0;
        vm.ShowEditor = _ => { shown++; return Task.CompletedTask; };
        var task = vm.AddNotificationCommand.ExecuteAsync(null);
        await entered.Task;
        vm.Cancel();
        reply.SetResult(Json(new[] { new { Id = "fake", Name = "fake" } }));
        await task;
        Require(shown == 0 && !vm.NoticeOpen, "离页后弹出通知编辑器或写入旧错误");
    }

    private async Task StaleCardAsync()
    {
        using var fixture = CreateFixture();
        await fixture.SelectAsync();
        var server = fixture.Session.Server!;
        var account = fixture.Session.Account!;
        var card = new CardItem(new EmbyItem { Id = "same", Name = "旧身份", Type = EmbyItemType.Movie }, fixture.Images, 170);
        await fixture.SelectAsync("b.invalid");
        fixture.Session.SignOut(server, account);
        var count = fixture.Transport.Requests.Count;
        ItemCommands.ToggleWatched(fixture.Session, fixture.Actions, card);
        ItemCommands.ToggleFavorite(fixture.Session, fixture.Actions, card);
        await SettleAsync();
        Require(count == fixture.Transport.Requests.Count, "旧卡片向新身份发送了命令");
    }
}
