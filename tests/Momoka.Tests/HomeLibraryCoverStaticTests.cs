using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

// Source contracts preserve the requested static presets; corner pixels still require window acceptance.
internal static class HomeLibraryCoverStaticTests
{
    internal static void Register()
    {
        Test("主页订阅封面：离页先停主页代次，订阅清行不能删除暖返回图片", () =>
        {
            var release = Block(Source("HomePage.xaml.cs"), "public void Release()");
            CheckOrder(release, "ViewModel.Cancel();", "Subscriptions.Release();");
            Assert.Throws<AssertionException>(() => CheckOrder(
                release.Replace("ViewModel.Cancel();", "", StringComparison.Ordinal),
                "ViewModel.Cancel();", "Subscriptions.Release();"));
        });
        Test("主页订阅封面探针：覆盖开启时真实进退，断图返回验原引用且恢复服务", () =>
        {
            var source = Read("src/Momoka.Shell/ShellNavigationProbe.HomeMoviePilotLibrary.cs");
            var check = Block(source, "Task HomeMoviePilotLibraryAsync()");
            VerifySubscriptionNavigation(check);
            foreach (var step in new[]
            {
                "ui.HomeLibraryCoverOverride = true;",
                "new ButtonAutomationPeer(open).GetPattern(PatternInterface.Invoke)).Invoke();",
                "await UntilAsync(() => subscriptions.ViewModel.IsReady && !subscriptions.ViewModel.Busy);",
                "if (unavailable)", "server.ImageReplies[url] = [];",
                "new ButtonAutomationPeer(back).GetPattern(PatternInterface.Invoke)).Invoke();",
                "navigation = NavigationCards();", "if (navigation.Length != 2) return false;",
                "if (!ScrollReady(strip)) return false;", "VisibleInStrip(strip, item)",
                "SubscriptionCoverReady(poster, preset)",
                "Require(!unavailable || navigation.All(item => item.HomeLibraryCoverImages.SequenceEqual(previousPictures[item.Item.Id]))",
                "foreach (var reply in savedReplies) server.ImageReplies[reply.Key] = reply.Value;",
                "holders.Length > 0", "poster.ActualWidth > 0 && rect.Left >= -1 && rect.Right <= strip.ActualWidth + 1",
                "host.Content is not Viewbox || host.Opacity != 1", "image.Source is BitmapImage bitmap",
                "entry.HomeLibraryCoverImages.Contains(bitmap) && image.Opacity == 1",
                "images.Select(image => image.Source).Distinct().Count() == PosterCount(entry)",
                "scroll.ViewportWidth > 0 && scroll.State == ScrollingInteractionState.Idle",
                "CardItem[] NavigationCards() => home.ViewModel.LibraryShelf?.Cards.Where(item => item.IsNavigation).ToArray() ?? [];"
            })
                Assert.Throws<AssertionException>(() => VerifySubscriptionNavigation(check.Replace(step, "", StringComparison.Ordinal)), step);

            const string restore = "foreach (var reply in savedReplies) server.ImageReplies[reply.Key] = reply.Value;";
            var earlyRestore = check.Replace(restore, "", StringComparison.Ordinal)
                .Replace("var restored = false;", restore + "\nvar restored = false;", StringComparison.Ordinal);
            Assert.Throws<AssertionException>(() => VerifySubscriptionNavigation(earlyRestore), "恢复服务必须放在 finally");
            const string back = "((IInvokeProvider)new ButtonAutomationPeer(back).GetPattern(PatternInterface.Invoke)).Invoke();";
            foreach (var repair in new[] { "home.ViewModel.ApplyLibraryCovers(ui);", "card.EnsurePoster();", "ui.HomeLibraryCoverOverride = false;" })
                Assert.Throws<AssertionException>(() => VerifySubscriptionNavigation(
                    check.Replace(back, back + "\n" + repair, StringComparison.Ordinal)), repair);

            static void VerifySubscriptionNavigation(string method)
            {
                var presets = Block(method, "foreach (var preset in new[] { HomeLibraryCoverPresets.Wall, HomeLibraryCoverPresets.FilmDrift, HomeLibraryCoverPresets.Stack })");
                CheckOrder(presets, "ui.HomeLibraryCoverOverride = true;", "home.ViewModel.ApplyLibraryCovers(ui);",
                    "foreach (var unavailable in preset == HomeLibraryCoverPresets.FilmDrift ? new[] { false, true } : new[] { false })",
                    "foreach (var libraryId in new[] { HomeLayout.MoviePilotMovies, HomeLayout.MoviePilotSeries })");
                var navigation = Block(presets, "foreach (var libraryId in new[] { HomeLayout.MoviePilotMovies, HomeLayout.MoviePilotSeries })");
                CheckOrder(navigation, "var previousPictures = navigation.ToDictionary",
                    "var open = Descendants(strip).OfType<Button>().Single", "ReferenceEquals(poster.Card, entry)",
                    "new ButtonAutomationPeer(open).GetPattern(PatternInterface.Invoke)).Invoke();",
                    "await UntilAsync(() => shell.Pages.Content is MoviePilotSubscriptionsPage);",
                    "await UntilAsync(() => subscriptions.ViewModel.IsReady && !subscriptions.ViewModel.Busy);",
                    "var savedReplies =", "try", "if (unavailable)", "server.ImageReplies[url] = [];",
                    "var back = Get<Button>(shell, \"BackButton\");", "Require(back.IsEnabled",
                    "new ButtonAutomationPeer(back).GetPattern(PatternInterface.Invoke)).Invoke();",
                    "await UntilAsync(() => shell.Pages.Content is HomePage returned && returned.IsReady);",
                    "home = (HomePage)shell.Pages.Content;", "Require(ReferenceEquals(home, previousHome)",
                    "await LayoutAsync(home);",
                    "Require(!unavailable || navigation.All(item => item.HomeLibraryCoverImages.SequenceEqual(previousPictures[item.Item.Id]))",
                    "finally");
                Assert.DoesNotContain("HomeLibraryCoverOverride = false", navigation);
                var returned = Block(navigation[navigation.IndexOf("var restored = false;", StringComparison.Ordinal)..], "try");
                returned = returned[(returned.IndexOf("var back = Get<Button>", StringComparison.Ordinal))..];
                foreach (var repair in new[] { ".Apply", ".Ensure", ".RestoreHomeLibraryCoverImages(" })
                    Assert.DoesNotContain(repair, returned);
                var wait = Block(returned[returned.IndexOf("await LayoutAsync(home);", StringComparison.Ordinal)..], "await UntilAsync(() =>");
                CheckOrder(wait, "navigation = NavigationCards();", "if (navigation.Length != 2) return false;",
                    "var currentStrip = Descendants(home).OfType<ShelfStrip>().FirstOrDefault",
                    "ReferenceEquals(candidate.ItemsSource, home.ViewModel.LibraryShelf!.Cards)",
                    "if (currentStrip is null) return false;", "strip = currentStrip;",
                    "if (!ScrollReady(strip)) return false;", "VisibleInStrip(strip, item)",
                    "navigation.All(item => Descendants(strip).OfType<PosterCard>()",
                    "ReferenceEquals(poster.Card, item)", "SubscriptionCoverReady(poster, preset)");
                Assert.Contains("foreach (var reply in savedReplies) server.ImageReplies[reply.Key] = reply.Value;",
                    Block(Block(navigation, "finally"), "finally"));
                Assert.Contains("CardItem[] NavigationCards() => home.ViewModel.LibraryShelf?.Cards.Where(item => item.IsNavigation).ToArray() ?? [];", method);
                Assert.Contains("scroll.ViewportWidth > 0 && scroll.State == ScrollingInteractionState.Idle", Block(method, "bool ScrollReady("));
                CheckOrder(Block(method, "bool VisibleInStrip("), "ReferenceEquals(poster.Card, entry)",
                    "holders.Length > 0", "Bounds(poster, strip)",
                    "poster.ActualWidth > 0 && rect.Left >= -1 && rect.Right <= strip.ActualWidth + 1");
                CheckOrder(Block(method, "bool SubscriptionCoverReady("), "entry.HomeLibraryCoverPreset != preset",
                    "entry.HomeLibraryCoverImages.Count != PosterCount(entry)",
                    "var host = Get<ContentPresenter>(poster, \"LibraryCoverHost\");",
                    "host.Content is not Viewbox || host.Opacity != 1",
                    "var images = Descendants(host).OfType<Image>().ToArray();",
                    "images.Length > 0", "image.Source is BitmapImage bitmap",
                    "entry.HomeLibraryCoverImages.Contains(bitmap) && image.Opacity == 1",
                    "images.Select(image => image.Source).Distinct().Count() == PosterCount(entry)");
            }
        });
        Test("主页 MP 断图返回失败时保留滚动、实际可见性与透明度读数", () =>
        {
            var method = Block(Read("src/Momoka.Shell/ShellNavigationProbe.HomeMoviePilotLibrary.cs"), "Task HomeMoviePilotLibraryAsync()");
            var returned = method[method.IndexOf("var restored = false;", StringComparison.Ordinal)..];
            var record = Block(returned, "finally");
            foreach (var evidence in new[] { "scroll={scroller.State}", "width={scroller.ViewportWidth}",
                "visible={VisibleInStrip(strip, item)}", "SubscriptionCoverReady(poster, preset)",
                "hosts.Select(host => host.Opacity)", "images.Select(image => image.Opacity)" })
                Assert.Contains(evidence, record);
            CheckOrder(record, "home-subscription-covers.txt", "if (!restored)", "return-failed-screen.png",
                "server.ImageReplies[reply.Key] = reply.Value");
        });
        Test("主页 MP 库卡验收：聚焦末卡后等横向滚动到位，再查两张订阅卡的可见边界", () =>
        {
            var source = Read("src/Momoka.Shell/ShellNavigationProbe.HomeMoviePilotLibrary.cs");
            var check = Block(source, "Task HomeMoviePilotLibraryAsync()");
            VerifySubscriptionBounds(check);
            foreach (var step in new[] { "!fitsPair && ", "CheckEntry(entry);", "CheckEntry(card);",
                "Math.Abs(scroll.HorizontalOffset - strip.Requested) < 1", "rect.Right <= strip.ActualWidth + 1" })
                Assert.Throws<AssertionException>(() => VerifySubscriptionBounds(check.Replace(step, "", StringComparison.Ordinal)), step);

            static void VerifySubscriptionBounds(string method)
            {
                var sizes = Block(method, "foreach (var width in new[] { 1280, 760 })");
                // 宽窗须在同一帧检查两卡。窄窗先查末卡，再等待电影卡滚动落定后单独检查。
                CheckOrder(sizes, "strip.FocusOn(home.ViewModel.LibraryShelf!.Cards.Count - 1)",
                    "await UntilAsync(", "scroll.State == ScrollingInteractionState.Idle",
                    "Math.Abs(scroll.HorizontalOffset - scroll.ScrollableWidth) < 1",
                    "var movieIndex = home.ViewModel.LibraryShelf!.Cards.IndexOf(card)",
                    "var fitsPair = scroll.ViewportWidth + 1 >= navigation.Sum(item => item.CardWidth) + strip.ItemSpacing",
                    "foreach (var entry in navigation)", "if (!fitsPair && ReferenceEquals(entry, card)) continue;",
                    "CheckEntry(entry);", "strip.FocusOn(movieIndex)", "await UntilAsync(",
                    "scroll.State == ScrollingInteractionState.Idle", "Math.Abs(scroll.HorizontalOffset - strip.Requested) < 1",
                    "CheckEntry(card);", "mp-library-{placement}-{width}-screen.png");
                CheckOrder(Block(sizes, "Task CheckEntry(CardItem entry)"), "ReferenceEquals(poster.Card, entry)",
                    "Bounds(poster, strip)", "poster.ActualWidth > 0", "rect.Left >= -1", "rect.Right <= strip.ActualWidth + 1");
            }
        });
        Test("主页媒体库封面文档：缺图时的分类插画、取图来源和实屏入口可查", () =>
        {
            foreach (var file in new[] { "前端一致性.md", "后端能力矩阵.md", "MoviePilot订阅.md" })
            {
                var text = Read("docs", file);
                Assert.Contains("本地分类插画", text);
                Assert.Contains("缺图时使用静态叠卡插画", text);
                if (file != "MoviePilot订阅.md") Assert.Contains("库内播放列表条目缺图时保留默认文件夹图标", text);
            }
            var verification = Read("docs", "开发与验证.md");
            Assert.Contains("隐藏播放列表近期排时保留库自带封面", verification);
            Assert.Contains("后台首次补齐近期排后使用条目海报", verification);
            Assert.Contains("mp-library-empty-covers-*-screen.png", verification);
            Assert.Contains("省略分类、封面返回 404 的播放列表", verification);
            Assert.Contains("library-playlists-*-screen.png", verification);
        });
        Test("主页订阅封面文档：暖返回保图与真正失效清理边界可查", () =>
        {
            foreach (var file in new[] { "开发与验证.md", "后端能力矩阵.md" })
            {
                var text = Read("docs", file);
                foreach (var boundary in new[] { "关闭失败提示仍保留", "成功空列表、断连或换图片来源", "清除旧图" })
                    Assert.Contains(boundary, text);
            }
            var verification = Read("docs", "开发与验证.md");
            foreach (var step in new[] { "Cancel → TryReactivate → UseMoviePilotLibrary", "InspectHomeMoviePilotLibrary",
                "图片服务不可用，必须复用原图引用", "home-subscription-covers.txt", "reusedImages", "extraImageReads",
                "mp-library-cover-*-return-screen.png", "回收卡片的检查不代替真实导航返回" })
                Assert.Contains(step, verification);
        });
        Test("主页媒体库悬停：覆盖封面共用绘制，换卡和收起释放监听", () =>
        {
            var preview = Source("CardPreview.xaml.cs");
            Assert.Contains("PosterCard.CreateLibraryCover(card)", preview);
            Assert.Contains("card.PropertyChanged += OnLibraryCoverCardChanged;", preview);
            Assert.Contains("_card.PropertyChanged -= OnLibraryCoverCardChanged;", preview);
            Assert.Contains("PreviewLibraryCoverHost.Content = null;", preview);
            Assert.Contains("ActualThemeChanged=\"OnPreviewLibraryCoverThemeChanged\"", Source("CardPreview.xaml"));
        });
        Test("主页媒体库悬停：先确认原弹窗和原卡仍在，再核对封面", () =>
        {
            var probe = Read("src/Momoka.Shell/ShellNavigationProbe.LibraryHover.cs");
            var guard = Block(probe, "void RequireCurrentPreview(");
            Assert.Contains("popup.IsOpen && Get<bool>(poster, \"_previewOpen\")", guard);
            Assert.Contains("ReferenceEquals(popup.Child, preview)", guard);
            Assert.Contains("ReferenceEquals(Get<CardItem?>(preview, \"_card\"), card)", guard);
            var same = Block(probe, "Task SameCoverAsync(");
            CheckOrder(same, "await LayoutAsync(preview)", "RequireCurrentPreview(poster, card, preview, scenario)", "var target = PreviewCover(preview)");
            CheckOrder(probe, "card.ApplyHomeLibraryCoverImages(null, [])", "RequireCurrentPreview(poster, card, preview, \"关闭覆盖后\")",
                "Require(PreviewCover(preview).Content is null", "SetValue(card, pictures[1])", "RequireCurrentPreview(poster, card, preview, \"普通封面到达后\")",
                "ReferenceEquals(Get<Image>(preview, \"PreviewImage\").Source, pictures[1])");
        });
        Test("主页媒体库悬停：订阅入口允许预览，详情动作交回主页导航", () =>
        {
            var source = Source("PosterCard.xaml.cs");
            Assert.Contains("!card.IsNavigation || card.IsSubscriptionLibrary", source);
            var home = Source("HomePage.xaml.cs");
            Assert.Contains("args.Action == CardAction.Details) ViewModel.Open(navigation)", home);
        });
        Test("主页媒体库静态封面：保留两种构图及无图、高对比和纯文字回退", () =>
        {
            var source = Source("PosterCard.LibraryCover.cs");
            Assert.Contains("var glyph = images.Count == 0 ? CategoryGlyph(card) : null;", source);
            Assert.Contains("var tileCount = glyph is null ? images.Count : 6;", source);
            Assert.Contains("highContrast || preset == HomeLibraryCoverPresets.Gradient || tileCount == 0 && !aurora", source);
            var pictures = Block(source, "if (!textOnly)");
            foreach (var preset in new[] { "Stack", "Wall" })
            {
                var marker = "case HomeLibraryCoverPresets." + preset + ":";
                Assert.Contains(marker, pictures);
            }
            Assert.DoesNotContain("case HomeLibraryCoverPresets.Gradient:", pictures);
            Assert.Contains("RenderTransform = new RotateTransform { Angle = rotation }", source);
            Assert.Contains("var cover = new Viewbox { Stretch = Stretch.Fill, Child = canvas }", source);
            Assert.Contains("return cover", source);
        });
        Test("主页媒体库静态封面：叠卡使用三张海报、直立前卡和静态柔影", () =>
        {
            var source = Source("PosterCard.LibraryCover.cs");
            var left = source.IndexOf("AddStackCard(StackPicture(1), 108, 22, 56, 82, -14, 0.52)", StringComparison.Ordinal);
            var right = source.IndexOf("AddStackCard(StackPicture(2), 145, 21, 56, 82, 14, 0.68)", StringComparison.Ordinal);
            var front = source.IndexOf("AddStackCard(StackPicture(0), 126, 13, 62, 92)", StringComparison.Ordinal);
            Assert.True(left >= 0 && left < right && right < front, "后卡先展开，前卡最后直立覆盖");
            Assert.Contains("StackPicture(int position) => Picture(Math.Min(position, tileCount - 1))", source);
            Assert.Contains("new Image { Source = images[index], Stretch = Stretch.UniformToFill }", source);
            var card = Block(source, "void AddStackCard(");
            Assert.Contains("RenderTransform = new RotateTransform { Angle = rotation }", card);
            Assert.Contains("Windows.UI.Color.FromArgb(22, 0, 0, 0)", card);
            Assert.Contains("Windows.UI.Color.FromArgb(42, 0, 0, 0)", card);
            Assert.Contains("canvas.Background = preset == HomeLibraryCoverPresets.Stack && !highContrast", source);
            Assert.Contains("? StackGradient(start, end, palette.Accent) : Gradient(start, end)", source);
        });
        Test("主页媒体库动态封面：仅新增两款动画，静态预设不创建动画对象", () =>
        {
            var source = Source("PosterCard.LibraryCover.cs");
            foreach (var animation in new[] { "DoubleAnimation", "DispatcherTimer", "PreferenceChanged +=", "AnimationsEnabledChanged +=" })
                Assert.DoesNotContain(animation, source);
            Assert.Equal(2, source.Split("new Storyboard()").Length - 1);
            foreach (var preset in new[] { "FilmDrift", "Aurora" })
                Assert.Contains("motion = new Storyboard()", source.Split("case HomeLibraryCoverPresets." + preset + ":")[1].Split("break;")[0]);
            Assert.Contains("if (motion is not null) _ = new LibraryCoverMotion(cover, motion)", source);
            var motion = Read("src/Momoka.Shell/Views/LibraryCoverMotion.cs");
            Assert.Contains("MotionPreferenceWatch", motion);
            Assert.Contains("new MotionViewport(owner, Refresh)", motion);
            var viewport = Read("src/Momoka.Shell/Views/MotionViewport.cs");
            Assert.Contains("EffectiveViewportChanged", viewport);
            Assert.Contains("IsHostVisible: true", viewport);
            Assert.Contains("HomeMotion.DecorativeAnimationsEnabled", motion);
            Assert.Contains("_preferences.AnimationsEnabled", motion);
            Assert.Contains("_preferences.Stop();", motion);
            Assert.Contains("_storyboard.Stop()", motion);
        });
        Test("主页媒体库胶片流影：两侧窄边过渡到胶片底色，海报中央保持透明", () =>
        {
            var strip = Block(Source("PosterCard.LibraryCover.cs"), "void FilmStrip(");
            Assert.Contains("Offset = (inset + 2d) / pitch, Color = Color(start.WithAlpha(0))", strip);
            Assert.Contains("Offset = (right - 2d) / pitch, Color = Color(start.WithAlpha(0))", strip);
            Assert.Contains("new Rectangle { Width = pitch, Height = frame.Height, Fill = edges }", strip);
            Assert.Contains("Canvas.SetLeft(shade, index * pitch)", strip);
            var picture = strip.IndexOf("strip.Children.Add(frame)", StringComparison.Ordinal);
            var overlay = strip.IndexOf("strip.Children.Add(shade)", StringComparison.Ordinal);
            Assert.True(picture >= 0 && overlay > picture, "边缘渐变应叠在海报上方");
        });
        Test("主页媒体库动态封面：前端、后端能力与实窗验证说明覆盖两款预设", () =>
        {
            foreach (var file in new[] { "前端一致性.md", "后端能力矩阵.md", "开发与验证.md" })
            {
                var text = Read("docs", file);
                Assert.Contains("胶片流影", text);
                Assert.Contains("极光山海", text);
                Assert.True(text.Split('\n').Any(line => line.Contains("胶片流影") && line.Contains("41 DIP")),
                    file + " 应说明胶片海报的逻辑宽度");
            }
            var instructions = Read("docs", "开发与验证.md");
            Assert.Contains("按显示宽度预缩小", instructions);
            Assert.Contains("-Section covers", instructions);
            Assert.Contains("MOMOKA_PROBE_COVER_FRAMES=1", instructions);
        });
        Test("主页媒体库静态封面：保留去白边修复，关闭覆盖恢复描边", () =>
        {
            var source = Source("PosterCard.LibraryCover.cs");
            Assert.Contains("if (preset is null) Art.ClearValue(Border.BorderThicknessProperty)", source);
            Assert.Contains("else Art.BorderThickness = new Thickness(0)", source);
            Assert.True(source.IndexOf("Art.ClearValue", StringComparison.Ordinal)
                < source.IndexOf("if (preset is null) return null", StringComparison.Ordinal));
            Assert.Contains("Clip = new RectangleGeometry { Rect = new Rect(0, 0, 208, 117) }", source);
        });
        Test("主页媒体库静态封面：九宫格图片取齐后一次发布", () =>
        {
            var source = PresentationSource("CardItem.HomeLibraryCover.cs");
            Assert.Contains("var arrived = new List<BitmapImage>();", source);
            Assert.Contains("先攒齐再一次性通知", source);
            var guard = source.IndexOf("if (!Current() || !_wanted || arrived.Count == 0) return;", StringComparison.Ordinal);
            var publish = source.IndexOf("Raise(nameof(HomeLibraryCoverImages));", Math.Max(guard, 0), StringComparison.Ordinal);
            var finish = source.IndexOf("finally", Math.Max(guard, 0), StringComparison.Ordinal);
            Assert.True(guard >= 0 && publish > guard && finish > publish, "整批图片落定后才通知一次");
            Assert.DoesNotContain("_homeLibraryCoverImages.Add(bitmap);\n                    Raise(nameof(HomeLibraryCoverImages));", source);
        });
        Test("主页媒体库静态封面：订阅入口改用各订阅海报并等库排落屏", () =>
        {
            var covers = ViewModelSource("HomeViewModel.LibraryCovers.cs");
            Assert.Contains("ApplySubscriptionLibraryCover(subscription, preset)", covers);
            Assert.Contains("ApplyHomeLibraryCoverImages(preset, tiles)", covers);
            Assert.Contains("!_settledLibraryRows.Contains(rowKey)", covers);
            var subscriptions = ViewModelSource("HomeViewModel.MoviePilotLibrary.cs");
            Assert.Contains("MoviePilotLibraryArtwork.WallPosters", subscriptions);
            Assert.Contains("MoviePilotLibraryArtwork.CoverPosters", subscriptions);
            Assert.Contains("MoviePilotLibraryEntry", subscriptions);
            var home = ViewModelSource("HomeViewModel.cs");
            CheckOrder(Block(home, "void ApplyShelf("), "shelf.Apply(items,", "_settledLibraryRows.Add(row.Key)");
            Assert.Contains("ApplyShelf(load.Row, load.Shelf, items)", Block(home, "void PublishRow("));
            Assert.Contains("RestoreHomeLibraryCoverImages();", PresentationSource("CardItem.cs"));
            Assert.Contains("LoadTilesAsync", Read("src/Momoka.Shell/Media/MoviePilotLibraryCoverLoader.cs"));
        });
    }

    private static string Source(string file) => Read("src/Momoka.Shell/Views", file);

    private static string PresentationSource(string file) => Read("src/Momoka.Shell/Presentation", file);

    private static string ViewModelSource(string file) => Read("src/Momoka.Shell/ViewModels", file);

    private static string Read(params string[] parts) => File.ReadAllText(PathOf(parts));

    private static string PathOf(params string[] parts)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                return Path.Combine([directory.FullName, .. parts]);
        throw new InvalidOperationException("本树源码缺失");
    }

    private static void CheckOrder(string source, params string[] steps)
    {
        var start = 0;
        foreach (var step in steps)
        {
            var index = source.IndexOf(step, start, StringComparison.Ordinal);
            Assert.True(index >= 0, "缺少或过早执行：" + step);
            start = index + step.Length;
        }
    }

    private static string Block(string source, string marker)
    {
        var markerIndex = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(markerIndex >= 0, marker);
        var start = source.IndexOf('{', markerIndex + marker.Length);
        Assert.True(start >= 0, marker);
        var depth = 0;
        for (var index = start; index < source.Length; index++)
        {
            if (source[index] == '{') depth++;
            else if (source[index] == '}' && --depth == 0) return source[(start + 1)..index];
        }
        throw new AssertionException("缺少完整代码块：" + marker);
    }
}
