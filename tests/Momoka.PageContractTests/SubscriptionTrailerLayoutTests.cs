using System.Xml.Linq;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 订阅详情的背景渐变、商店尾部避让与预告片入口。实际的尺寸、命中与自动播放由 Shell 原生探针核对；
/// 这里钉住 XAML 层级和几条生产接线，免得改版时入口或避让悄悄消失。
/// </summary>
internal static class SubscriptionTrailerLayoutTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    internal static void Register()
    {
        Test("订阅详情：文件统计重试与媒体通知各有独立入口，不串到同一个命令", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPage.xaml"));
            var buttons = page.Descendants().Where(element => element.Name.LocalName == "InfoBar.ActionButton")
                .Select(element => element.Elements().Single()).ToArray();
            var files = buttons.Single(button => (string?)button.Attribute(X + "Name") == "RetrySubscriptionFiles");
            var media = buttons.Single(button => (string?)button.Attribute(X + "Name") == "MediaNoticeAction");
            Assert.Equal("{x:Bind ViewModel.RefreshCommand}", (string?)files.Attribute("Command"));
            Assert.Equal("{x:Bind ViewModel.CanManage, Mode=OneWay}", (string?)files.Attribute("IsEnabled"));
            Assert.Equal("OnMediaNoticeActionClick", (string?)media.Attribute("Click"));
            Assert.Equal("{x:Bind MediaViewModel.NoticeActionVisibility, Mode=OneWay}", (string?)media.Attribute("Visibility"));
        });
        Test("双语详情在宽窄窗检查实际组卡、季行和所有资料，保留原文并拒绝截断", () =>
        {
            var probe = Source("ShellNavigationProbe.BrowseAccessibility.cs");
            var start = probe.IndexOf("async Task CheckDetailAsync(", StringComparison.Ordinal);
            var end = probe.IndexOf("async Task SidebarAsync(", StringComparison.Ordinal);
            Assert.True(start > 0 && end > start);
            var detail = probe[start..end];
            foreach (var item in new[] { "1200, 480", "EpisodeGroups", "GroupCounts", "MediaSeasonList", "SeasonHeaderStatus", "header.Children.OfType<StackPanel>().Single()",
                "SubscribeMediaSeason", "MediaFacts", "TryGetElement(", "IsTextTrimmed", "Bounds(", "CheckButton(",
                "4 seasons · 110 eps", "Production companies", "The Long Journey", "1,234 votes", "剧情", "富士电视台", "CaptureAsync(" })
                Assert.Contains(item, detail);
            Assert.DoesNotContain("GetOrCreateElement", detail);
            Assert.DoesNotContain("UiText.Translate(", detail);
        });
        Test("无图季列表：两张资料表按当前字段完成排版后才检查列数和拍屏", () =>
        {
            var probe = Source("ShellNavigationProbe.CompactSeasons.cs");
            var layout = probe.IndexOf("Trace(\"first layout\")", StringComparison.Ordinal);
            var wait = probe.IndexOf("await UntilAsync(() =>", layout, StringComparison.Ordinal);
            var check = probe.IndexOf("RequireSubscriptionBodyLayout(page,", layout, StringComparison.Ordinal);
            var photo = probe.IndexOf("mp-subscription-empty-library-screen.png", StringComparison.Ordinal);
            var scroll = probe.IndexOf("seasons.StartBringIntoView()", StringComparison.Ordinal);
            Assert.True(layout > 0 && wait > layout && check > wait && photo > check && scroll > photo);
            var ready = probe[wait..check];
            Assert.Contains("FactsArranged(mediaFacts, page.MediaViewModel.Facts)", ready);
            Assert.Contains("FactsArranged(subscriptionFacts, vm.DetailSummaryFacts)", ready);
            Assert.Contains("!FactsArranged(subscriptionFacts, outdated)", ready);
            Assert.DoesNotContain("GetOrCreateElement", probe[layout..photo]);
            var start = probe.IndexOf("static bool FactsArranged", StringComparison.Ordinal);
            Assert.True(start >= 0);
            var helper = probe[start..probe.IndexOf("private static void ValidateCompactEpisode", start, StringComparison.Ordinal)];
            Assert.Contains("Visibility.Visible", helper);
            Assert.Contains("expected.Count == 0", helper);
            Assert.Contains("view.Count != expected.Count", helper);
            Assert.Contains("Equals(view.GetAt(i), expected[i])", helper);
            Assert.Contains("table.TryGetElement(i)", helper);
            Assert.Contains("ActualWidth: > 0, ActualHeight: > 0", helper);
            Assert.DoesNotContain("GetOrCreateElement", helper);
            Assert.DoesNotContain("RequireSubscriptionBodyLayout", helper);
        });
        Test("订阅长货架探针等待末尾滚动和实际回收，再以窄窗新尺寸检查目标", () =>
        {
            var probe = Source("ShellNavigationProbe.MediaDetail.cs");
            var focus = probe.IndexOf("strip.FocusOn(19);", StringComparison.Ordinal);
            var settled = probe.IndexOf("await SettleSubscriptionShelfAsync(\"宽窗末尾\")", focus, StringComparison.Ordinal);
            var recycled = probe.IndexOf("await UntilAsync(() => repeater.TryGetElement(0) is null)", focus, StringComparison.Ordinal);
            var require = probe.IndexOf("Require(repeater.TryGetElement(0) is null", focus, StringComparison.Ordinal);
            var resize = probe.IndexOf("ResizeProbeClient(760, 1000);", focus, StringComparison.Ordinal);
            Assert.True(focus >= 0 && settled > focus && recycled > settled && require > recycled && resize > require,
                "首项回收判据必须在实际滚动稳定后执行，不能只等已有布局尺寸");
            Assert.Contains("strip.PendingFocus < 0", probe);
            Assert.Contains("Math.Abs(strip.Offset - strip.Requested) <= 1", probe);
            Assert.Contains("ProbeLayoutStability.WaitAsync", probe);
            Assert.Contains("scroller.ScrollableWidth, scroller.ViewportWidth", probe);
            Assert.Contains("repeater.HorizontalCacheLength", probe);
            Assert.Contains("subscription-shelf-observations.txt", probe);
            Assert.Contains("actualIndices=", probe);
            Assert.Contains("finally\n            {\n                RecordSubscriptionShelf(\"宽窗回收结果\");", probe);
            Assert.Contains("await SettleSubscriptionShelfAsync(\"窄窗目标\")", probe);
            Assert.Contains("finalPosition.X >= -1 && finalPosition.X + target.ActualWidth <= scroller.ViewportWidth + 1", probe);
        });
        Test("MP 剧情说明布局：无卡片外框，初始限宽 520，随图底调整并按详情模式折叠", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPage.xaml"));
            var overview = page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "HeroOverview");
            // 零内边距的正文不能再继承 EgBodyPanelStyle 的卡片圆角，否则首尾行左侧会被裁。
            Assert.Null(overview.Attribute("Style"));
            Assert.Null(overview.Attribute("CornerRadius"));
            Assert.Equal("Transparent", (string?)overview.Attribute("Background"));
            Assert.Equal("0", (string?)overview.Attribute("BorderThickness"));
            Assert.Equal("0", (string?)overview.Attribute("Padding"));
            var text = overview.Elements().Single(element => element.Name.LocalName == "TextBlock");
            Assert.Equal("{x:Bind MediaViewModel.Overview, Mode=OneWay}", (string?)text.Attribute("Text"));
            Assert.Equal("Wrap", (string?)text.Attribute("TextWrapping"));
            Assert.Equal("520", (string?)text.Attribute("MaxWidth"));
            Assert.Contains("StoreBackdropStyle.OverviewWidth(HeroOverviewText, StoreAmbient)", Source("Views/MoviePilotSubscriptionPage.Store.cs"));
            Assert.DoesNotContain("HeroOverviewText.MaxWidth =", Source("Views/MoviePilotSubscriptionPage.xaml.cs"));
            Assert.Equal("Left", (string?)text.Attribute("HorizontalAlignment"));
            Assert.Null(text.Attribute("Width"));
            Assert.Null(text.Attribute("Height"));
            Assert.Equal("{x:Bind MediaViewModel.OverviewMaxLines, Mode=OneWay}", (string?)text.Attribute("MaxLines"));
            Assert.Equal("{x:Bind MediaViewModel.OverviewTrimming, Mode=OneWay}", (string?)text.Attribute("TextTrimming"));
        });
        Test("订阅详情：商店尾部把正文纸面让到剧照和预告控制排下面", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPage.xaml"));
            XElement Named(string name) => page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == name);

            var tail = Named("StoreTail");
            Assert.Equal("{x:Bind MediaViewModel.StoreTailHeight, Mode=OneWay}", (string?)tail.Attribute("Height"));
            // 尾部必须在量高度的那一叠外面：量的是 HeroBlock，尾部挂在它下面才不回灌成布局回路。
            Assert.True(tail.Ancestors().Any(element => (string?)element.Attribute(X + "Name") == "HeroSection"));
            Assert.False(tail.Ancestors().Any(element => (string?)element.Attribute(X + "Name") == "HeroBlock"));
            var order = page.Descendants().ToList();
            Assert.True(order.IndexOf(tail) < order.IndexOf(Named("BodySheet")), "尾部没有排在正文纸面之前");

            var viewModel = Source("ViewModels/MoviePilotMediaViewModel.cs");
            Assert.Contains("public double StoreTailHeight => StoreWide && (BackdropPending || Backdrop is not null || TrailerSubject is not null)", viewModel);
            Assert.Contains("DetailHero.StoreTailHeight(StoreBackdropHeight, HeroBandHeight, DetailHero.StorePreviewGap)", viewModel);
            Assert.Contains("OnPropertyChanged(nameof(StoreTailHeight));", viewModel);
        });
        Test("订阅详情：商店剧照与媒体详情页同一套右边距、圆角和环境底", () =>
        {
            var store = Source("Views/MoviePilotSubscriptionPage.Store.cs");
            Assert.Contains("StoreBackdrop.Margin = MediaViewModel.StorePreviewMargin;", store);
            Assert.Contains("StoreBackdrop.Height = MediaViewModel.StoreBackdropHeight;", store);
            Assert.Contains("StoreBackdrop.Width = MediaViewModel.StoreBackdropWidth;", store);
            Assert.Contains("StoreAmbient.Height = MediaViewModel.StoreAmbientHeight;", store);
            Assert.Contains("StoreBackdropContent.CornerRadius = previewCorner;", store);
            Assert.Contains("StoreTrailerContent.CornerRadius = previewCorner;", store);

            var viewModel = Source("ViewModels/MoviePilotMediaViewModel.cs");
            // 2026-11-17 用户令「订阅详情页用到是跟媒体详情页一样的逻辑，记得一起改」：画面尺寸仍按 1860
            // 基准，右边缘那道缝随窗口变宽而加大；内容列与窗口同宽之后 margin 直接相对窗口右沿。
            Assert.Contains("StoreWide ? DetailHero.StoreBackdropWidth(StorePageWidth)", viewModel);
            Assert.Contains("if (StoreWide) return DetailHero.StoreBackdropHeight(StorePageWidth, HeroBandHeight);", viewModel);
            Assert.Contains("MediaViewModel.BackdropTransition", store);
            Assert.Contains("MediaViewModel.OverviewTransition", store);
            Assert.Contains("DetailHero.StorePreviewRightMargin(PageWidth, PageWidth)", viewModel);
            // 2026-12-03 用户令「收窄窗口时，背景图下方的渐变太亮了」：环境底不再跟着资料卡那一叠撑高，
            // 与剧照盒同高、在画面下沿收口（媒体详情页同一条）。
            Assert.Contains("public double StoreAmbientHeight => StoreBackdropHeight;", viewModel);

            var storeCode = Source("Views/MoviePilotSubscriptionPage.Store.cs");
            Assert.Contains("StoreAmbient.Margin = bleedMargin;", storeCode);
            Assert.Contains("StoreTrailerFoundation.Margin = bleedMargin;", storeCode);

            var trailer = Source("Views/MoviePilotSubscriptionPage.Trailer.cs");
            Assert.Contains("StoreTrailerHost.Margin = MediaViewModel.StorePreviewMargin;", trailer);
            Assert.Contains("StoreTrailer.Arrange(MediaViewModel.StorePageWidth, MediaViewModel.PageWidth, MediaViewModel.StorePreviewMargin.Right,", trailer);
            var controller = Source("Views/StoreTrailerController.cs");
            Assert.Contains("host.Width = TrailerPreview.BackgroundWidth(pageWidth);", controller);
            Assert.Contains("host.Height = TrailerPreview.BackgroundHeight(pageWidth);", controller);
            Assert.Contains("DetailHero.StorePreviewEdgeGap(window)", controller);
            Assert.Contains("DetailHero.StoreTrailerControlsOffset(host.Height, _controlsHeight, rightMargin)", controller);

            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPage.xaml"));
            var backdropElement = page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == "StoreBackdrop");
            var brushes = backdropElement.Descendants().Where(element => element.Name.LocalName == "ImageBrush").ToArray();
            Assert.True(brushes.Length > 0
                && brushes.All(brush => (string?)brush.Attribute("AlignmentX") == "Right"),
                "商店剧照没有和媒体详情页一样靠右上对齐");
        });
        Test("订阅详情：滚动层只显示一张靠右剧照，与媒体详情共用平滑渐隐遮罩", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPage.xaml"));
            XElement Named(string name) => page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == name);
            var layer = Named("StoreBackdrop");
            Assert.True(layer.Ancestors().Contains(Named("DetailScroll")) && layer.Ancestors().Contains(Named("StoreScrollContent")));
            Assert.True(ReferenceEquals(Named("StoreBackdropMask").Parent, layer));
            var image = layer.Descendants().Single(element => element.Name.LocalName == "ImageBrush");
            Assert.Equal("{x:Bind MediaViewModel.Backdrop, Mode=OneWay}", (string?)image.Attribute("ImageSource"));
            Assert.Equal("Right", (string?)image.Attribute("AlignmentX"));
            Assert.Equal("Top", (string?)image.Attribute("AlignmentY"));
            Assert.Contains("new StoreBackdropFade(StoreBackdropContent, StoreBackdrop, StoreBackdropMask)",
                Source("Views/MoviePilotSubscriptionPage.Appearance.cs"));
            var mask = Momoka.Shell.Views.StoreBackdropBlend.Mask(ambient: false);
            const int side = Momoka.Shell.Views.StoreBackdropBlend.Side;
            int Alpha(int y) => mask[4 * (y * side + side / 2) + 3];
            Assert.Equal(255, Alpha(0));
            Assert.Equal(0, Alpha(side - 1));
            for (var row = 1; row < side; row++)
                Assert.True(Alpha(row - 1) - Alpha(row) is >= 0 and < 10, "剧照下沿出现突变或反向加深");
        });
        Test("订阅详情：只有商店剧照使用背景图，正文外没有整页遮罩、渐变或旧背景占位", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPage.xaml"));
            XElement Named(string name) => page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == name);
            Assert.True(Named("DetailContent").Elements().SequenceEqual([Named("DetailScroll")]));
            Assert.False(page.Descendants().Any(element => ((string?)element.Attribute(X + "Name"))?.StartsWith("DetailBackdrop", StringComparison.Ordinal) == true));
            Assert.Equal(1, page.Descendants().Attributes().Count(a => a.Value == "{x:Bind MediaViewModel.Backdrop, Mode=OneWay}"));
            var code = Source("Views/MoviePilotSubscriptionPage.xaml.cs");
            Assert.DoesNotContain("PaintBackdropFade", code);
            Assert.DoesNotContain("LiftBackdrop", code);
            Assert.Contains("ThemeHost.Current.Colors.Window", Source("Views/MoviePilotSubscriptionPage.Store.cs"));
            Assert.DoesNotContain("BackdropFadeStops", code);
            Assert.DoesNotContain("BackdropFadeMargin", Source("ViewModels/MoviePilotMediaViewModel.cs"));
        });
        Test("订阅详情：预告片从当前媒体库条目取，保留自动预览及按身份显隐的手动选择", () =>
        {
            var subscription = Source("Views/MoviePilotSubscriptionPage.Trailer.cs");
            Assert.Contains("new(this, MediaViewModel, StoreTrailerHost, StoreTrailerContent,", subscription);
            Assert.Contains("Session = _ => _request?.YouTube,", subscription);
            Assert.Contains("CurrentItem = () => MediaViewModel.TrailerSubject,", subscription);
            Assert.Contains("TrailerPreview.YouTubeId(subject)", subscription);
            var trailer = Source("Views/StoreTrailerController.cs");
            Assert.Contains("StoreTrailerPreview.CreateAsync(subject, token)", trailer);
            Assert.Contains("TrailerPreview.YouTubeId(subject)", trailer);
            Assert.Contains("new StoreYouTubePreview(environment)", trailer);
            Assert.Contains("viewModel.NotifyTrailerLoadFailed(CloseStoreTrailer)", trailer);
            Assert.Contains("viewModel.NotifyTrailerSignInRequired(", trailer);
            Assert.Contains("YouTubeLoginDialog.ShowAsync(page, session)", trailer);
            Assert.Contains("internal void SetStorePreviewActive(bool active)", trailer);
            Assert.Contains("SetStorePreviewActive(bool active) => StoreTrailer.SetStorePreviewActive(active);", subscription);
            Assert.Contains("MediaViewModel.StoreWide", subscription);
            Assert.Contains("ScrollStoreTrailer();", trailer);

            var viewModel = Source("ViewModels/MoviePilotMediaViewModel.cs");
            Assert.Contains("internal void AttachPlayback(EmbySessionScope? scope)", viewModel);
            Assert.Contains("FindTrailerSubjectAsync(scope, primary, detail.Media.MediaId, series, lookup.Token)", viewModel);
            Assert.Contains("detail.Text(\"tmdb_id\")", viewModel);
            Assert.Contains("FindTrailerSubjectAsync(scope, \"Tmdb\", tmdb, series, lookup.Token)", viewModel);
            Assert.Contains("client.FindByProviderAsync(provider, mediaId, series, cancellationToken)", viewModel);
            Assert.Contains("scope.Connection.Capabilities.HasTrailers(item)", viewModel);
            Assert.Contains("Show(Live && TrailerSubject?.Source?.IsAvailable == true && _playbackScope?.IsCurrent == true)", viewModel);

            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPage.xaml"));
            XElement Named(string name) => page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == name);
            Assert.Equal("{x:Bind MediaViewModel.TrailerButtonVisibility, Mode=OneWay}",
                (string?)Named("PlaySubscriptionTrailer").Attribute("Visibility"));
            Assert.Equal("OnTrailerButtonClick", (string?)Named("PlaySubscriptionTrailer").Attribute("Click"));
            Assert.Contains("CreateLinkedTokenSource(lifetime, scope.Lifetime)", subscription);
            Assert.Contains("ReferenceEquals(request, _request)", subscription);
            Assert.Contains("ReferenceEquals(subject, MediaViewModel.TrailerSubject)", subscription);
            Assert.Contains("ItemTrailers.Remote(subject)", subscription);
            Assert.Contains("if (!CurrentMenu()) return;", subscription);
            var host = Named("StoreTrailerHost");
            Assert.True(host.Elements().Any(element => (string?)element.Attribute(X + "Name") == "StoreTrailerContent"));
            Assert.Equal("1", (string?)Named("StoreTrailerFade").Attribute("Canvas.ZIndex"));
            var content = Named("StoreScrollContent");
            var layers = content.Elements().Select(element => (string?)element.Attribute(X + "Name")).ToArray();
            Assert.True(Array.IndexOf(layers, "StoreTrailerFoundation") < Array.IndexOf(layers, "StoreAmbient")
                && Array.IndexOf(layers, "StoreAmbient") < Array.IndexOf(layers, "StoreBackdrop")
                && Array.IndexOf(layers, "StoreBackdrop") < Array.IndexOf(layers, "StoreTrailerHost"),
                "预告片局部底、环境底、剧照与视频的层级顺序不对");

            var shell = Source("Views/ShellPage.xaml.cs");
            Assert.Contains("(ContentFrame.Content as MoviePilotSubscriptionPage)?.SetStorePreviewActive(!playing);", shell);
            Assert.Contains("PlayTrailer: item => ((IShellActions)this).PlayAsync(item,", shell);
        });
        Test("订阅详情：离页与进播放都收预告片，滚动只暂停一次", () =>
        {
            var page = Source("Views/MoviePilotSubscriptionPage.xaml.cs");
            Assert.Contains("StopStoreTrailer();", page);
            var showcase = Source("Views/MoviePilotSubscriptionPage.Appearance.cs");
            Assert.Contains("ScrollStoreTrailer();", showcase);
            Assert.Contains("if (args.PropertyName is nameof(MoviePilotMediaViewModel.TrailerSubject))", showcase);
            var subscription = Source("Views/MoviePilotSubscriptionPage.Trailer.cs");
            Assert.Contains("ScrollStoreTrailer() => StoreTrailer.ScrollStoreTrailer();", subscription);
            Assert.Contains("StopStoreTrailer() => StoreTrailer.StopStoreTrailer();", subscription);
            var trailer = Source("Views/StoreTrailerController.cs");
            Assert.Contains("if (_storeTrailerScrollPaused) return;", trailer);
            Assert.Contains("_storeTrailerUserPaused || _storeTrailerScrollPaused", trailer);
        });
        Test("订阅详情：资料卡补订阅摘要，商店档复刻媒体详情页的左上角淡墨与左右铺满", () =>
        {
            var page = XDocument.Load(Path.Combine(FindRoot(), "src", "Momoka.Shell", "Views", "MoviePilotSubscriptionPage.xaml"));
            XElement Named(string name) => page.Descendants().Single(element => (string?)element.Attribute(X + "Name") == name);

            Assert.Equal("{x:Bind MediaViewModel.Rating, Mode=OneWay}", (string?)Named("MediaRating").Attribute("Text"));
            foreach (var name in new[] { "MediaRating", "MediaTagline", "OpenMediaSource" })
                Assert.Equal("{ThemeResource EgTextBrush}", (string?)Named(name).Attribute("Foreground"));
            Assert.Equal("{x:Bind Label}", (string?)Named("OpenMediaSource").Attribute("AutomationProperties.Name"));
            Assert.Equal("{x:Bind Url}", (string?)Named("OpenMediaSource").Attribute("NavigateUri"));
            Assert.True(ReferenceEquals(Named("NarrowReadingTint").Parent, Named("StoreBackdropAcrylicFill")));
            Assert.Equal("{ThemeResource EgWindowBrush}", (string?)Named("NarrowReadingTint").Attribute("Background"));
            Assert.Equal("{x:Bind local:MoviePilotSubscriptionPage.TextVisibility(MediaViewModel.Rating), Mode=OneWay}",
                (string?)Named("MediaRating").Attribute("Visibility"));
            // 订阅摘要接在媒体字段下面，同一张卡，纯媒体详情时整段收起。
            var summary = Named("SubscriptionFacts");
            Assert.Equal("ItemsRepeater", summary.Name.LocalName);
            Assert.Equal("{x:Bind ViewModel.DetailSummaryFacts, Mode=OneWay}", (string?)summary.Attribute("ItemsSource"));
            Assert.Equal("{x:Bind ViewModel.DetailSummaryVisibility, Mode=OneWay}", (string?)summary.Attribute("Visibility"));
            Assert.Equal("{StaticResource SubscriptionSummaryFactTemplate}", (string?)summary.Attribute("ItemTemplate"));
            var group = summary.Parent!;
            Assert.Equal("{x:Bind ViewModel.DetailSummaryVisibility, Mode=OneWay}", (string?)group.Attribute("Visibility"));
            Assert.True(ReferenceEquals(group.Parent, Named("FactList")));
            Assert.True(ReferenceEquals(Named("MediaFacts"), group.ElementsBeforeSelf().Last()));
            Assert.True(Named("MediaIdentity").Ancestors().Contains(Named("FactList")));
            Assert.Equal("SubscriptionSummaryFactTemplate", (string?)page.Descendants()
                .Single(element => (string?)element.Attribute(X + "Key") == "SubscriptionSummaryFactTemplate").Attribute(X + "Key"));

            // 商店档与媒体详情共用横向画刷，XAML 保留竖向初值；层仍夹在装饰背景与预告片之间。
            var shade = Named("StoreShade");
            Assert.True(shade.Attribute("Height") is null);
            Assert.Equal("Stretch", (string?)shade.Attribute("VerticalAlignment"));
            Assert.Equal("{x:Bind MediaViewModel.StoreAmbientHeight, Mode=OneWay}", (string?)Named("StoreShadeDown").Attribute("Height"));
            Assert.Equal("{x:Bind MediaViewModel.Viewport, Mode=OneWay}", (string?)Named("StoreShadeDown").Attribute("MinHeight"));
            Assert.Equal("{x:Bind MediaViewModel.Viewport, Mode=OneWay}", (string?)shade.Attribute("MinHeight"));
            Assert.Equal("Collapsed", (string?)shade.Attribute("Visibility"));
            Assert.Equal("False", (string?)shade.Attribute("IsHitTestVisible"));
            var before = shade.ElementsBeforeSelf().Select(element => (string?)element.Attribute(X + "Name")).ToArray();
            Assert.True(before.Contains("StoreBackdrop") && before.Contains("StoreAmbient"), "淡墨层没有压在装饰背景之上");
            Assert.True(shade.ElementsAfterSelf().Any(element => (string?)element.Attribute(X + "Name") == "StoreTrailerHost"),
                "淡墨层盖到了预告片上");
            var brushes = shade.Descendants().Where(element => element.Name.LocalName == "LinearGradientBrush").ToArray();
            Assert.Equal(1, brushes.Length);
            Assert.False(Named("StoreShadeAcross").HasElements);
            Assert.Equal("0.5,0", (string?)brushes[0].Attribute("StartPoint"));
            Assert.Equal("0.5,1", (string?)brushes[0].Attribute("EndPoint"));
            foreach (var brush in brushes)
            {
                var stops = brush.Elements().Where(element => element.Name.LocalName == "GradientStop").ToArray();
                Assert.True(stops.Length >= 3 && stops[^1].Attribute("Color")?.Value == "#000C0E11",
                    "渐变末端没有收成透明");
                Assert.True(stops.All(stop => stop.Attribute("Color")!.Value.EndsWith("0C0E11", StringComparison.Ordinal)),
                    "渐变没有用 #0C0E11 那一族墨色");
            }

            var store = Source("Views/MoviePilotSubscriptionPage.Store.cs");
            Assert.Contains("StoreShadeAcross.Background = StoreBackdropStyle.Shade.Across;", store);
            Assert.Contains("StoreShade.Visibility = storeShown ? Visibility.Visible : Visibility.Collapsed;", store);
            // 2026-11-17 卡片与窗口间距那条规则（master）把内容列改成铺满窗口，订阅页的装饰带与窗口同宽，
            // bleed 因此是 0；淡墨与环境底仍从同一处写边距（本批新增 StoreShade 的接线）。
            Assert.Contains("var bleed = 0d;", store);
            Assert.Contains("StoreAmbient.Margin = bleedMargin;", store);
            Assert.Contains("StoreShade.Margin = bleedMargin;", store);
            var model = Source("ViewModels/MoviePilotSubscriptionsViewModel.cs");
            Assert.Contains("MoviePilotSubscriptionFacts.Summary(Selected?.Subscription, SubscribedSeasons,", model);
            Assert.Contains("Deleted ? _lastLibraryBadge : LibraryBadge, Deleted, UiText.Translate)", model);
            Assert.Contains("DetailSummaryVisibility => Show(Selected is not null)", model);
        });
    }

    private static string Source(string relative) => File.ReadAllText(Path.Combine(
        FindRoot(), "src", "Momoka.Shell", relative.Replace('/', Path.DirectorySeparatorChar)));

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("找不到当前工作树");
    }
}
