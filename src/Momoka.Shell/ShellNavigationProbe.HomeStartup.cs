using System.Diagnostics;
using System.Runtime;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 只读普通进程的初次显示。不调用页面命令，不触发取图，不读取或记录媒体身份。
    internal static void ObserveHomeStartup(ShellPage shell, IServiceProvider services)
    {
        try { StartHomeObservation(shell, services.GetRequiredService<EmbySession>(), services.GetRequiredService<AppSettings>()); }
        catch (Exception error) { Log.Info("首页实帧", $"初始化失败 {error.GetType().Name}"); }
    }

    private static void StartHomeObservation(ShellPage shell, EmbySession session, AppSettings settings)
    {
        using var process = Process.GetCurrentProcess();
        var age = (DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalMilliseconds;
        var clock = Stopwatch.StartNew();
        var uiJitAtStartMs = JitInfo.GetCompilationTime(currentThread: true).TotalMilliseconds;
        var timing = new JourneyProbeFrames();
        var cover = Get<Grid>(shell, "StartupCover");
        var content = Get<Grid>(shell, "ShellContent");
        var search = Get<AutoSuggestBox>(shell, "TitleSearchBox");
        var count = 0;
        var pictures = 0;
        var pending = 0;
        var slides = 0;
        var loaded = 0;
        var tiles = 0;
        var nextCheck = 0d;
        var bannerReady = false;
        var finished = false;
        long checkTicks = 0;
        try
        {
            CompositionTarget.Rendering += Rendering;
            CompositionTarget.Rendered += Rendered;
            shell.Unloaded += Unloaded;
        }
        catch (Exception error) { Finish(error.GetType().Name); }

        void Rendering(object? sender, object args)
        {
            if (finished) return;
            var start = Stopwatch.GetTimestamp();
            try
            {
                if (clock.Elapsed.TotalSeconds > 25) { Finish("timeout"); return; }
                if (shell.XamlRoot is not { IsHostVisible: true } root || cover.Visibility != Visibility.Collapsed
                    || content.Opacity < 0.99 || !content.IsHitTestVisible || shell.SignInVisible
                    || shell.Pages.Content is not HomePage { IsLoaded: true } page || shell.Pages.Opacity < 0.99
                    || !search.IsEnabled || !search.IsHitTestVisible || search.ActualWidth <= 0)
                {
                    timing.Rendering(age + clock.Elapsed.TotalMilliseconds, null, false, false);
                    return;
                }
                slides = page.ViewModel.Slides.Count;
                loaded = page.LoadedCount;
                var banner = Get<HomeBanner>(page, "Banner");
                bannerReady = slides == 0 || banner.Visibility == Visibility.Collapsed ||
                    (banner.FrontPicture is BitmapSource { PixelWidth: > 0 } && banner.FrontLayer.ActualHeight > 0
                        && !banner.ImageArrivalRunning && StoreCarouselPainted(banner));
                var elapsed = clock.Elapsed.TotalMilliseconds;
                if (loaded == 0 || timing.FirstSignal is not null && (!page.IsReady || !bannerReady || elapsed < nextCheck))
                {
                    timing.Rendering(age + elapsed, page, false, false);
                    return;
                }
                var point = search.TransformToVisual(shell).TransformPoint(new(search.ActualWidth / 2, search.ActualHeight / 2));
                if (!VisualTreeHelper.FindElementsInHostCoordinates(point, shell).Contains(search))
                {
                    timing.Rendering(age + clock.Elapsed.TotalMilliseconds, page, false, false);
                    return;
                }
                var bounds = new Windows.Foundation.Rect(0, 0, root.Size.Width, root.Size.Height);
                var posters = VisualTreeHelper.FindElementsInHostCoordinates(bounds, page).OfType<PosterCard>()
                    .Where(card => card.IsLoaded && card.Card is not null && card.ActualWidth > 0 && card.ActualHeight > 0).ToArray();
                count = posters.Length;
                pending = posters.Count(card => card.Card!.ImagePending || card.PosterArrivalRunning);
                tiles = 0;
                pictures = posters.Count(HasArtwork);
                var first = count > 0 && loaded > 0;
                var full = first && page.IsReady && pending == 0 && pictures == count && bannerReady;
                if (!full && first) nextCheck = elapsed + 25;
                timing.Rendering(age + clock.Elapsed.TotalMilliseconds, page, first, full);
            }
            catch (Exception error) { Finish(error.GetType().Name); }
            finally { checkTicks += Stopwatch.GetTimestamp() - start; }
            if (timing.FullSignal is not null) Finish("full");
        }

        bool HasArtwork(PosterCard card)
        {
            var model = card.Card!;
            if (model.HomeLibraryCoverPreset is { } preset)
            {
                var host = Get<ContentPresenter>(card, "LibraryCoverHost");
                if (host.Content is not FrameworkElement { IsLoaded: true, ActualHeight: > 0 } coverArt) return false;
                if (!HomeLibraryCoverPresets.RequiresArtwork(preset)) return true;
                var images = Descendants(coverArt).OfType<Image>().ToArray();
                tiles += images.Length;
                return images.Length > 0 && images.All(Decoded);
            }
            int pieces = model.FolderTileCount + model.LibraryTileCount;
            if (pieces == 0) return Decoded(card.ConnectedPoster);
            tiles += pieces;
            var name = model.LibraryWall ? "LibraryPoster" : "FolderPoster";
            return Enumerable.Range(0, pieces).All(i => Decoded(Get<Image>(card, name + i)));
        }

        static bool Decoded(Image image) => image is { ActualWidth: > 0, Source: BitmapSource { PixelWidth: > 0 } };

        void Rendered(object? sender, RenderedEventArgs args)
        {
            if (finished) return;
            try { timing.Rendered(age + clock.Elapsed.TotalMilliseconds, shell.Pages.Content); }
            catch (Exception error) { Finish(error.GetType().Name); }
            if (timing.FullSignal is not null) Finish("full");
        }

        void Unloaded(object sender, RoutedEventArgs args) => Finish("unloaded");

        void Finish(string status)
        {
            if (finished) return;
            finished = true;
            try { Record(status); }
            catch (Exception error) { Log.Info("首页实帧", $"记录失败 {error.GetType().Name}"); }
        }

        void Record(string status)
        {
            CompositionTarget.Rendering -= Rendering;
            CompositionTarget.Rendered -= Rendered;
            shell.Unloaded -= Unloaded;
            using var current = Process.GetCurrentProcess();
            var sources = PerformanceProbeRules.SourceCounts(session.Sources.Select(scope => scope.Key),
                shell.LibraryViews.Select(view => view.Source?.Key));
            Log.Info("首页实帧", JsonSerializer.Serialize(new
            {
                status,
                pid = Environment.ProcessId,
                runtime = Environment.Version.ToString(),
                age,
                aggregate = settings.AggregateMode,
                onlineSources = sources.Online,
                directorySources = sources.Contributing,
                libraries = shell.LibraryViews.Count,
                uiJitAtStartMs,
                uiJitMs = JitInfo.GetCompilationTime(currentThread: true).TotalMilliseconds,
                timing.First,
                timing.Full,
                timing.FirstSignal,
                timing.FullSignal,
                timing.Commits,
                checksMs = checkTicks * 1000d / Stopwatch.Frequency,
                loaded,
                slides,
                count,
                pictures,
                pending,
                tiles,
                bannerReady,
                cpuMs = current.TotalProcessorTime.TotalMilliseconds,
                privateBytes = current.PrivateMemorySize64,
                workingSet = current.WorkingSet64,
                allocated = GC.GetTotalAllocatedBytes(true),
                pauseMs = GC.GetTotalPauseDuration().TotalMilliseconds,
                gen0 = GC.CollectionCount(0),
                gen2 = GC.CollectionCount(2)
            }));
        }
    }
}
