using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 单集列表与单集详情各自按需覆盖，未指定的路径继续走标准匿名应答。
    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> DetailReplies(
        EmbyItem[] items, Func<string, byte[]> image, EmbyItem? listedEpisode = null,
        (int Count, string Prefix)? similar = null, string? getOnlyMessage = null) => WithImages(image, (_, path) =>
    {
        foreach (var item in items)
            if (path.EndsWith("/Items/" + item.Id, StringComparison.Ordinal)) return Json(item);
        if (listedEpisode is not null && path.EndsWith("/Episodes", StringComparison.Ordinal))
            return Json(new { Items = new[] { listedEpisode } });
        if (similar is { } row && path.EndsWith("/Similar", StringComparison.Ordinal))
            return Items(row.Count, row.Count, row.Prefix);
        return null;
    }, getOnlyMessage);

    private static Func<string, byte[]> DetailImages(byte[] poster, byte[] backdrop) =>
        path => path.Contains("/Images/Primary", StringComparison.Ordinal) ? poster : backdrop;

    private static MediaSource ResponsiveSource(string? name = null) => new()
    {
        Id = "offline",
        Name = name,
        Container = "mkv",
        MediaStreams =
        [
            new() { Index = 0, Type = "Video", Codec = "h264", Width = 1920, Height = 1080 },
            new() { Index = 1, Type = "Audio", DisplayTitle = "国语 · AAC 2.0", IsDefault = true },
            new() { Index = 2, Type = "Subtitle", DisplayTitle = "简体中文", IsDefault = true }
        ]
    };

    /// <summary>
    /// 四页商店布局、单集紧凑档、封面下的文件选项与单音轨文字。
    /// 缩放、最大化与还原只改变排版，不在宽窗中切换背景模式；只使用匿名假传输。
    /// </summary>
    private async Task DetailResponsiveAsync()
    {
        using var fixture = await CreateFixture().SelectDefaultAsync();

        // 前一条用例若把窗口留在最大化上，ResizeProbeClient 会被忽略 —— 先还原再量，
        // 否则下面每一档量的都是最大化那一扇窗口，版面根本没跟着宽度走。
        if (_window!.IsMaximized) _window.ToggleMaximize();
        await SettleAsync();

        var poster = await FixtureImageAsync(400, 600);
        var backdrop = await FixtureImageAsync(1600, 900);
        var source = ResponsiveSource("离线版本 · 1080p");
        var series = Series();
        var season = Season("a");
        var movie = new EmbyItem
        {
            Id = "movie",
            Name = "离线测试电影 · 窄窗响应",
            Type = EmbyItemType.Movie,
            RunTimeTicks = TimeSpan.FromMinutes(45).Ticks,
            MediaSources = [source]
        };
        foreach (var item in new[] { series, season, movie })
        {
            item.Overview = ResponsiveOverview;
            item.People = [new() { Id = "person", Name = "离线导演", Type = "Director" }];
            item.BackdropImageTags.Add("fixture");
            item.ImageTags["Primary"] = "fixture";
            item.ImageTags["Art"] = "fixture";
        }

        var episode = Episode("a");
        episode.Name = "离线单集 · 窄窗响应";
        episode.SeriesName = series.Name;
        episode.ParentIndexNumber = 1;
        episode.MediaSources = [source];
        episode.Overview = ResponsiveOverview;
        episode.ImageTags["Primary"] = "fixture";
        episode.ParentBackdropItemId = series.Id;
        episode.ParentBackdropImageTags.Add("fixture");

        fixture.Transport.Reply = DetailReplies([movie, season, series, episode], DetailImages(poster, backdrop),
            episode, (2, "similar"));

        var readings = new List<string>();
        // 2026-12-21 沉浸模式退役：所有类型只剩商店版式（电影/剧/季恒宽版式，单集按断点紧凑）。
        // 819／820 是紧凑版式断点（DetailHero.CompactFloor = 819.2）两侧各一档。
        var widths = new[] { 1280, 1200, 1100, 820, 819, 760 };
        try
        {
            foreach (var item in new[] { movie, series, season, episode })
            {
                var host = new Grid { Margin = new Thickness(0, 68, 0, 0) };
                var frame = new Frame();
                host.Children.Add(frame);
                _root.Children.Add(host);
                try
                {
                    frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, item));
                    var page = (DetailPage)frame.Content;
                    page.AttachWindow(_window!);
                    await UntilAsync(() => page.IsReady && page.ViewModel.HeroImage is not null
                        && page.ViewModel.StillImage is not null);
                    var target = page.ViewModel.PlayTarget;
                    foreach (var width in widths)
                    {
                        await ResizeResponsiveAsync(page, width, 900);
                        await LayoutAsync(page);
                        await UntilAsync(() =>
                        {
                            page.UpdateLayout();
                            var view = page.ViewModel;
                            return Same(Get<Grid>(page, "HeroContent").Margin, view.HeroInset)
                                && Same(Get<StackPanel>(page, "TailContent").Padding, view.TailInset)
                                && Same(Get<StackPanel>(page, "PickerPanel").Padding, view.TailPanelPadding)
                                && Same(Get<StackPanel>(page, "OverviewPanel").Padding, view.OverviewPanelPadding);
                        });
                        var view = page.ViewModel;
                        var compact = item.Type == EmbyItemType.Episode && width < DetailHero.CompactFloor;
                        Require(view.StoreMode && !view.BackdropShown && view.IsCompact == compact && view.HeroCardShown == !compact,
                            $"{item.Type} {width}：商店版式宽窄或背景/卡面不符合固定档位");
                        if (item.Type == EmbyItemType.Episode) RequireEpisodeSubject(page, item);
                        RequireResponsiveBindings(page);
                        RequireDetailActionMode(page);
                        var details = Get<StackPanel>(page, "StoreHeroDetails");
                        var overview = Get<StackPanel>(page, "OverviewPanel");
                        var files = Get<StackPanel>(page, "FileOptions");
                        var actions = Get<StackPanel>(page, "ColumnActions");
                        var options = Get<StackPanel>(page, compact ? "PickerPanel" : "ColumnPickers");
                        var play = Get<Grid>(page, "StorePlaySlot");
                        Require(details.Children.IndexOf(overview) == 0 && details.Children.IndexOf(files) > 0
                            && details.Children.IndexOf(actions) > details.Children.IndexOf(files)
                            && options.Visibility == Visibility.Visible && options.ActualHeight > 0
                            && Bounds(options, page).Top >= Bounds(overview, page).Bottom - 1
                            && Bounds(overview, page).Top >= Bounds(play, page).Bottom - 1,
                            $"{item.Type} {width}：播放、剧情与文件选项错位，播放 {Bounds(play, page)}，剧情 {Bounds(overview, page)}，文件 {Bounds(options, page)}");
                        var audioPicker = Get<EgPicker>(page, compact ? "AudioPicker" : "ColumnAudioPicker");
                        if (compact)
                        {
                            Require(audioPicker.Visibility == Visibility.Visible && audioPicker.ActualWidth > 0,
                                $"{item.Type} {width} 紧凑版唯一音轨没有保留音频选择栏");
                        }
                        else
                        {
                            var audio = Get<TextBlock>(page, "ColumnAudioText");
                            Require(audioPicker.Visibility == Visibility.Collapsed && audio.Visibility == Visibility.Visible
                                && audio.ActualWidth > 0 && audio.Text == view.AudioText && !string.IsNullOrWhiteSpace(audio.Text),
                                $"{item.Type} {width} 唯一音轨没有显示完整轨道名");
                        }
                        Require(Get<Border>(page, "PosterStill").Visibility == view.StillVisibility,
                            $"{item.Type} {width} 封面显隐没有跟随宽窄排版");
                        // 右上角那张艺术图：2026-12-21 沉浸模式退役后，商店版式不再画它（宽版式改由 StoreArt 承载）。
                        var corner = Get<Image>(page, "CornerArt");
                        Require(corner.Visibility == Visibility.Collapsed,
                            $"{item.Type} {width} 商店版式仍显示右上角艺术图：{corner.Visibility}");
                        Require(ReferenceEquals(target, view.PlayTarget), "缩放窗口改变了播放目标");
                        if (width == 1280)
                        {
                            // 修改一个真实布局值，确认绑定检查仍能拒绝错误界面。
                            var hero = Get<Grid>(page, "HeroContent");
                            var inset = hero.Margin;
                            try
                            {
                                hero.Margin = new Thickness(inset.Left + 12, inset.Top, inset.Right, inset.Bottom);
                                var rejected = false;
                                try { RequireResponsiveBindings(page); }
                                catch (InvalidOperationException) { rejected = true; }
                                Require(rejected, "响应式绑定检查没有拒绝错误头部留白");
                            }
                            finally { hero.Margin = inset; }
                        }
                        readings.Add($"{item.Type} {width}：模式={(compact && item.Type == EmbyItemType.Episode ? "单集窄窗紧凑" : "商店宽版式")}，"
                            + $"带高={view.HeroHeight:0.##}、背景高={view.PictureHeight:0.##}、"
                            + $"尾部间距={view.TailSpacing:0.##}、正文间距={view.SheetSpacing:0.##}"
                            + (compact ? "" : $"，{HeroGapReading(page)}"));
                        await SaveProbeScreenAsync($"detail-responsive-{item.Type}-{width}.png");
                    }
                    await ResponsiveModesAsync(page, fixture.Settings.Ui);
                }
                finally
                {
                    (frame.Content as IShellContent)?.Release();
                    _root.Children.Remove(host);
                }
            }
            Require(fixture.Actions.Plays == 0, "布局检查意外请求播放");
        }
        finally
        {
            if (_window?.IsMaximized == true) _window.ToggleMaximize();
            try { File.WriteAllLines(Path.Combine(_options.Paths.LogDirectory, "detail-responsive.txt"), readings); }
            finally
            {
                ResizeInspect(1420, 980);
            }
        }
    }

    private static void RequireResponsiveBindings(DetailPage page)
    {
        var view = page.ViewModel;
        Require(Same(Get<Grid>(page, "HeroContent").Margin, view.HeroInset), "头部留白没有同步绑定");
        var tail = Get<StackPanel>(page, "TailContent");
        Require(Same(tail.Padding, view.TailInset) && Math.Abs(tail.Spacing - view.TailSpacing) < 0.01,
            "尾部留白或竖距没有同步绑定");
        Require(Same(Get<StackPanel>(page, "PickerPanel").Padding, view.TailPanelPadding)
            && Same(Get<StackPanel>(page, "OverviewPanel").Padding, view.OverviewPanelPadding), "文件选项或简介内边距没有同步绑定");
        var sheet = Get<StackPanel>(page, "BodySheet");
        Require(Same(sheet.Padding, view.SheetPadding) && Math.Abs(sheet.Spacing - view.SheetSpacing) < 0.01,
            "正文留白或竖距没有同步绑定");
        var band = Get<Grid>(page, "HeroBand");
        Require(Math.Abs(band.ActualHeight - view.HeroHeight) < 1.5,
            $"头部带高没有按实际排版更新：带 {band.ActualHeight:0.##} 对视图模型 {view.HeroHeight:0.##}"
                + $"（页宽 {view.PageWidth:0.##}、那一叠 {view.HeroContent:0.##}、紧凑 {view.IsCompact}）");
        Require((Get<Grid>(page, "Backdrop").Visibility == Visibility.Visible) == view.BackdropShown, "背景整层显隐没有同步绑定");
        if (view.BackdropShown)
            Require(Math.Abs(Get<Border>(page, "BackdropPicture").ActualHeight - view.PictureHeight) < 1.5,
                "实际背景盒高度没有同步绑定");
        Require(Get<StackPanel>(page, "ColumnPickers").Visibility == view.ColumnPickersVisibility
            && Get<StackPanel>(page, "PickerPanel").Visibility == view.PickersVisibility, "宽窄文件选项容器没有同步显隐");
    }

    private async Task ResponsiveModesAsync(DetailPage page, UiSettings ui)
    {
        var target = page.ViewModel.PlayTarget;
        foreach (var height in new[] { 620, 1120 })
        {
            await ResizeResponsiveAsync(page, 1080, height);
            await LayoutAsync(page);
            // 2026-12-21 沉浸模式退役：宽窗恒为商店版式，高度变化不切换显示模式。
            Require(page.ViewModel.StoreMode && !page.ViewModel.IsCompact && !page.ViewModel.BackdropShown,
                "改变宽窗高度切换了商店版式");
            RequireResponsiveBindings(page);
            RequireDetailBackdropFade(page);
            await SaveProbeScreenAsync($"detail-responsive-{page.ViewModel.ItemType}-height-{height}.png");
        }
        TraceLibraryForeground("detail-before-maximize");
        if (!_window!.IsMaximized) _window.ToggleMaximize();
        await UntilAsync(() => _window.IsMaximized && page.ViewModel.StoreMode);
        TraceLibraryForeground("detail-maximized");
        await LayoutAsync(page);
        RequireResponsiveBindings(page);
        RequireDetailBackdropFade(page);
        await SaveProbeScreenAsync($"detail-responsive-{page.ViewModel.ItemType}-maximized.png");
        _window.ToggleMaximize();
        await UntilAsync(() => !_window.IsMaximized && Math.Abs(page.ViewModel.PageWidth - 1080) < 1);
        TraceLibraryForeground("detail-restored");
        await LayoutAsync(page);
        Require(page.ViewModel.StoreMode, "还原宽窗退出了商店版式");
        RequireResponsiveBindings(page);
        foreach (var width in new[] { 1200, 760, 600, 819, 820 })
        {
            await ResizeResponsiveAsync(page, width, 900);
            ShellPrefs.ApplyAppearance(ui);
            await LayoutAsync(page);
            var view = page.ViewModel;
            var oldEpisodeCompact = view.ItemType == EmbyItemType.Episode && width < DetailHero.CompactFloor;
            Require(!view.BackdropShown && view.StoreMode
                && view.IsCompact == oldEpisodeCompact && view.HeroCardShown == !oldEpisodeCompact,
                "商店版式下电影剧季不带紧凑档，单集保持宽窄布局，卡面随紧凑档收起且不铺整页背景");
            var cover = Get<Border>(page, "PosterStill");
            // 这一支在方法开头就把显示模式改成简洁（商店），商店档四类详情都保留封面（2026-11-14 窄窗也保留），
            // 不随紧凑版式收起。2026-11-17 起封面高跟右栏「徽标上沿到主播放键下沿」的实测（StoreCoverRoom），
            // 宽按图比例、最宽 260，所以不再按固定的 180×270 判，改判「画的就是视图模型那一格」且不小于兜底。
            Require(view.StoreMode, $"{width} 这一档没有进入简洁商店模式");
            Require(cover.Visibility == Visibility.Visible,
                $"{width} 这一档商店封面不该收起：{cover.Visibility}");
            Require(Math.Abs(cover.ActualWidth - view.StillWidth) < 1 && Math.Abs(cover.ActualHeight - view.StillHeight) < 1,
                $"{width} 这一档商店封面没有按视图模型那一格画：{cover.ActualWidth:0.#}×{cover.ActualHeight:0.#}"
                    + $" 对 {view.StillWidth:0.#}×{view.StillHeight:0.#}（紧凑 {view.IsCompact}）");
            Require(view.StillWidth >= DetailHero.StoreStillWidth - 1
                    && view.StillHeight >= DetailHero.StoreStillHeight - 1,
                $"{width} 这一档商店封面缩到 180×270 兜底以下：{view.StillWidth:0.#}×{view.StillHeight:0.#}");
            // 悬停遮罩只在集页上（2026-11-08「集页面鼠标移到左上角的封面的时候要显示遮罩」）：其余三页的封面
            // 要么另有播放键，要么根本点不动，一层遮罩只会在那里说谎。
            Require(Get<Border>(page, "CoverShade").Visibility
                    == (view.ItemType == EmbyItemType.Episode && cover.Visibility == Visibility.Visible
                        ? Visibility.Visible : Visibility.Collapsed),
                "悬停遮罩没有按页面类型显隐");
            // 单集的IsCompact仍管背景与文件选项；商店操作四图标在封面下常驻，不沿用旧紧凑重复动作块。
            RequireDetailActionMode(page);
            var corner = Get<Image>(page, "CornerArt");
            // 2026-12-21 沉浸模式退役：商店版式不画右上角艺术图，所有类型都收起。
            Require(corner.Visibility == Visibility.Collapsed,
                "商店版式不应显示右上角艺术图");
            var prose = Get<TextBlock>(page, "Overview");
            // 门槛 100 而不是 120：紧凑断点 2026-11-08 从 1024 压到 819.2 之后，集页在 819／820 上仍走宽版式，
            // 简介那一栏按 StackLeft 对称收（819 上正文 111 宽，1024 时代是 131）—— 一百出头仍读得成行，
            // 100 是「没被内边距挤掉」的地板；右边那条「不超出页面」照旧。
            Require(prose.ActualWidth > 100 && Bounds(prose, page).Right <= view.PageWidth + 1,
                $"简洁模式窄窗简介被内边距挤掉或超出页面：{prose.ActualWidth:0.#} 宽");
            Require(Get<StackPanel>(page, "HeroStack").ActualWidth > 120, "简洁模式窄窗标题列不可用");
            var mediaTitle = Get<TextBlock>(page, "MediaInfoTitle");
            Require((mediaTitle.Visibility == Visibility.Visible) == (view.InfoRows.Count > 0)
                && mediaTitle.Text == "媒体信息", "媒体信息子标题未跟随文件表显隐");
            if (view.InfoRows.Count > 0)
                Require(Bounds(mediaTitle, page).Bottom <= Bounds(Get<ItemsRepeater>(page, "InfoTable"), page).Top,
                    "媒体信息子标题没有位于文件信息上方");
            RequireDisabledStoreTail(page);
            RequireResponsiveBindings(page);
            if (page.ViewModel.CurrentItem is { Type: EmbyItemType.Episode } episode) RequireEpisodeSubject(page, episode);
            await SaveProbeScreenAsync($"detail-responsive-{page.ViewModel.ItemType}-store-{width}.png");
            Require(ReferenceEquals(target, page.ViewModel.PlayTarget), "缩放窗口改变了播放目标");
        }
    }

    private static void RequireDisabledStoreTail(DetailPage page)
    {
        var view = page.ViewModel;
        Require(view.StoreMode, "详情没有进入商店版式");
        // 2026-11-15 起尾部合法补到剧照、预告控制和16DIP空隙之后，不能再把非零都当成背景占位。
        // 紧凑单集的TailContent仍可能有文件选项，按可见子项的实高计算内容；不把隐藏卡片当首卡。
        var canvas = Get<Grid>(page, "StoreScrollContent");
        var tail = Get<StackPanel>(page, "HeroTail");
        var content = tail.Children.OfType<FrameworkElement>()
            .Where(child => child.Visibility == Visibility.Visible).ToArray();
        var contentHeight = tail.Padding.Top + tail.Padding.Bottom
            + content.Sum(child => Math.Max(0, child.ActualHeight + child.Margin.Top + child.Margin.Bottom))
            + Math.Max(0, content.Length - 1) * tail.Spacing;
        var firstCard = Get<StackPanel>(page, "BodySheet").Children.OfType<StackPanel>()
            .FirstOrDefault(child => child.Visibility == Visibility.Visible);
        Require(firstCard is null || firstCard.ActualWidth > 0 && firstCard.ActualHeight > 0,
            "商店正文首个可见卡片没有实际尺寸");
        double? Bottom(string name)
        {
            var element = Get<FrameworkElement>(page, name);
            return element.Visibility == Visibility.Visible && element.ActualWidth > 0 && element.ActualHeight > 0
                ? Bounds(element, canvas).Bottom : null;
        }
        StoreDetailTailProbeEvidence.Require(new(
            view.StoreBackdropVisibility == Visibility.Visible,
            view.TrailerVisibility == Visibility.Visible && view.PageWidth >= DetailHero.StoreWideFloor,
            view.StoreBackdropHeight, view.HeroHeight, view.TailMinHeight, tail.MinHeight,
            contentHeight, tail.ActualHeight, Bottom("PosterStill"), Bottom("StoreHeroDetails"),
            Bottom("StoreBackdrop"), Bottom("StoreTrailerControls"),
            firstCard is null ? null : Bounds(firstCard, canvas).Top));
    }

    /// <summary>
    /// 改窗口客户区并等页宽跟上。这台桌面上窗口改宽偶尔要第二次才生效（第一次的消息落在最大化
    /// 切换或前台切换中间），所以重试两次；两次都不动就是真失败，把窗宽、客户区、最大化与缩放
    /// 一起写进异常，别只留一句「未等到预期状态」。
    /// </summary>
    private async Task ResizeResponsiveAsync(DetailPage page, int width, int height, double viewport = 0)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (_window!.IsMaximized) _window.ToggleMaximize();

            ResizeProbeClient(width, height);
            var deadline = Environment.TickCount64 + 2500;
            while (Environment.TickCount64 < deadline)
            {
                page.UpdateLayout();
                var widthOk = Math.Abs(page.ViewModel.PageWidth - width) < 0.6;
                var viewportOk = viewport <= 0 || Math.Abs(page.ViewModel.Viewport - viewport) < 1.5;
                if (widthOk && viewportOk) return;
                await Task.Delay(16);
            }
        }

        var appWindow = Microsoft.UI.Windowing.AppWindow.GetFromWindowId(
            Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_window!.Handle));
        var client = _window.ClientSize;
        throw new TimeoutException(
            $"窗口没到目标尺寸 {width}×{height}"
                + (viewport > 0 ? $"（视口 {viewport:0.#}）" : "")
                + $"：页宽 {page.ViewModel.PageWidth:0.#}、视口 {page.ViewModel.Viewport:0.#}、"
                + $"客户区 {client.Width:0.#}×{client.Height:0.#}、AppWindow {appWindow.Size.Width}×{appWindow.Size.Height}、"
                + $"最大化 {_window.IsMaximized}、缩放 {_root.XamlRoot?.RasterizationScale:0.##}");
    }

    /// <summary>
    /// 两个 <see cref="Thickness"/> 是不是同一个数（按 0.01 的容差）。2026-11-02 起窄窗的留白是插值出来的
    /// 小数（例如 23.68），绑到控件上会经过一次 float 转换，控件读回来是 23.68000030517578，而视图模型
    /// 手里是 23.68 —— 精确相等会把一条完全正常的绑定判红。
    /// </summary>
    private static bool Same(Thickness left, Thickness right) =>
        Math.Abs(left.Left - right.Left) < 0.01
        && Math.Abs(left.Top - right.Top) < 0.01
        && Math.Abs(left.Right - right.Right) < 0.01
        && Math.Abs(left.Bottom - right.Bottom) < 0.01;

    private static void RequireDetailActionMode(DetailPage page)
    {
        var row = Get<Grid>(page, "StoreCoverActions");
        var slot = Get<Grid>(page, "StorePlaySlot");
        var play = Get<Button>(page, "ColumnPlayButton");
        var rest = new[] { "ColumnWatchedButton", "ColumnFavoriteButton", "ColumnMoreButton" }
            .Select(name => Get<Button>(page, name)).ToArray();
        var context = $"page={page.ViewModel.ItemType} width={page.ViewModel.PageWidth:0.#} "
            + $"block={Get<StackPanel>(page, "StoreActionBlock").Visibility} row={row.Visibility} slot={slot.Visibility} "
            + $"playParent={(play.Parent as FrameworkElement)?.Name ?? play.Parent?.GetType().Name ?? "null"} "
            + $"rowChildren=[{string.Join(",", row.Children.OfType<FrameworkElement>().Select(child => child.Name + ":" + child.Visibility))}] "
            + $"column=[{string.Join(",", (Get<FrameworkElement>(page, "ColumnActionRow") as Panel)?.Children.OfType<FrameworkElement>()
                .Select(child => child.Name + ":" + child.Visibility) ?? [])}]";
        // 商店那四颗装在一块由 StoreMode 控制的容器里；退出商店时只收容器，内层两格自己的
        // Visibility 仍是 Visible。判「商店动作在不在」必须读容器，不能读内层局部值。
        var actionBlock = Get<StackPanel>(page, "StoreActionBlock");
        StoreDetailProbeEvidence.RequireActionMode(page.ViewModel.StoreMode, page.ViewModel.IsCompact,
            Get<StackPanel>(page, "CompactBlock").Visibility == Visibility.Visible,
            Get<StackPanel>(page, "ColumnActions").Visibility == Visibility.Visible,
            actionBlock.Visibility == Visibility.Visible
                && row.Visibility == Visibility.Visible && slot.Visibility == Visibility.Visible,
            ReferenceEquals(play.Parent, slot) && rest.SequenceEqual(row.Children.OfType<Button>()),
            context);
        if (page.ViewModel.StoreMode) RequireStoreCoverActionAppearance(page);
    }


    /// <summary>够长、够跨四行的简介 —— 窄窗下「剧情说明快掉出画面」那一条要的是一段真会折满的文字。</summary>
    private const string ResponsiveOverview =
        "为了查明充满谜团的有栖的真实身份，梅和绽决定偷偷观察她的日常生活。没想到两人趁机翻找有栖的随身物品时，"
        + "有栖竟然回来了！？这下该怎么办？两人慌忙躲进壁橱，却听见门外传来一段意料之外的对话。"
        + "第二天，学校里又多了一个知道秘密的人，而那个人的身份，恰恰是所有猜测里最不可能的那一个。";
}
