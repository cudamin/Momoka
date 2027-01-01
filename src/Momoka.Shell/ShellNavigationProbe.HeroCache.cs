using Microsoft.Extensions.DependencyInjection;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Media;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task PerformanceHeroCacheAsync(Fixture fixture, Frame frame)
    {
        ResizeProbeClient(1280, 900);
        var bytes = await FixtureImageAsync(1280, 720);
        var seed = ProbeMovie("hero-cache", "背景复用回归", backdrop: "first",
            overview: "同图再次进入直接复用，图片标签改变或清理后重新处理。");
        fixture.Session.Capture().Bind(seed);
        fixture.Transport.Reply = DetailReplies([seed], _ => bytes);
        var cache = fixture.Services.GetRequiredService<DetailHeroCache>();
        cache.Clear();
        var path = Path.Combine(_options.Paths.LogDirectory, "hero-cache-timing.ndjson");
        using var sink = new NavigationTimingFileSink(path);
        int BackdropRequests() => fixture.Transport.Requests.Count(request =>
            request.Contains("/Images/Backdrop", StringComparison.OrdinalIgnoreCase));
        var before = BackdropRequests();
        NavigationTiming.Start(new NavigationTimingRecorder(sink));
        BitmapImage? first = null;
        long steadyBytes = 0;
        try
        {
            for (var index = 0; index < 30; index++)
            {
                NavigationTiming.Click("probe-hero-cache");
                Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, seed)), "缓存详情导航失败");
                var page = (DetailPage)frame.Content!;
                await UntilAsync(() => page.ViewModel.HeroImage is not null && page.IsReady);
                await LayoutAsync(page);
                if (index == 0)
                {
                    first = page.ViewModel.HeroImage as BitmapImage;
                    Require(first is not null, "背景不是实际 BitmapImage");
                    steadyBytes = cache.Bytes;
                    Require(steadyBytes == 1280L * 720 * 4 * 2, "原像素和最终位图未一起记账");
                }
                else
                {
                    Require(ReferenceEquals(first, page.ViewModel.HeroImage), "重复详情未复用相同背景对象");
                    Require(cache.Bytes == steadyBytes, "同图30次访问缓存持续增长");
                }
                if (index == 1) await SaveProbeScreenAsync("performance-hero-cache-1280-screen.png");
                page.Release();
                frame.Content = null;
                frame.BackStack.Clear();
            }
            var firstRequests = BackdropRequests() - before;
            Require(firstRequests == 1, $"反复进入同一详情共请求了 {firstRequests} 次背景图");
            NavigationTiming.Click("probe-hero-tag-change");
            seed.BackdropImageTags = ["changed"];
            Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, seed)), "换图详情导航失败");
            var changed = (DetailPage)frame.Content!;
            await UntilAsync(() => changed.ViewModel.HeroImage is not null && changed.IsReady);
            await LayoutAsync(changed);
            Require(!ReferenceEquals(first, changed.ViewModel.HeroImage), "图片标签变更仍沿用旧背景");
            var oldTicket = cache.Begin(fixture.Session.Capture(), ItemArtwork.Hero(seed).First(), 1280);
            var pixels = changed.ViewModel.BackdropPixels ?? throw new InvalidOperationException("换图后没有原始像素");
            Require(cache.TryGetPicture(oldTicket, pixels, 0, out var picture)
                && ReferenceEquals(changed.ViewModel.HeroImage, picture), "清除前未命中换图后的原始背景");
            var settingsPaths = CreateProbePaths("hero-cache-settings");
            using var moviePilot = new MoviePilotClient(new RejectNetwork());
            var settingsPage = CreateMotionSettingsPage(fixture, moviePilot, settingsPaths);
            try
            {
                await settingsPage.ViewModel.ReloadAsync();
                settingsPage.ViewModel.UseConfirm((_, _, _) => Task.FromResult(true));
                var clear = typeof(ViewModels.SettingsViewModel).GetMethod("ClearImageCacheAsync",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                await (Task)clear.Invoke(settingsPage.ViewModel, null)!;
                Require(cache.Bytes == 0, "真实设置清除未清理详情背景缓存");
            }
            finally { settingsPage.ViewModel.Dispose(); }
            // 商店详情固定使用原图。模拟清除前已在途的像素和位图迟到，并核对真实变宽不会重绘。
            cache.RememberPixels(oldTicket, pixels);
            cache.RememberPicture(oldTicket, pixels, 0, picture);
            Require(cache.Bytes == 0 && !cache.TryGetPixels(oldTicket, out _)
                && !cache.TryGetPicture(oldTicket, pixels, 0, out _), "旧结果在清除后回填缓存");
            var requests = BackdropRequests();
            Require(requests - before == 2, "换标签时没有恰好请求一张新图");
            var ui = fixture.Settings.Ui;
            var tint = ui.BackdropTintOpacity;
            var light = ui.BackdropTintLuminosityOpacity;
            try
            {
                foreach (var (width, strength) in new[] { (1920, 0), (760, 45), (1280, 100), (760, 0) })
                {
                    ui.BackdropTintOpacity = ui.BackdropTintLuminosityOpacity = strength;
                    changed.ViewModel.RefreshAppearance();
                    await LayoutAtClientSizeAsync(changed, width, 900);
                    Require(ReferenceEquals(changed.ViewModel.HeroImage, picture)
                        && ReferenceEquals(changed.ViewModel.BackdropPixels, pixels)
                        && cache.Bytes == 0 && BackdropRequests() == requests,
                        $"{width} 宽、浓度 {strength} 时更换了原图、重新请求或回填了清空的缓存");
                }
            }
            finally
            {
                ui.BackdropTintOpacity = tint;
                ui.BackdropTintLuminosityOpacity = light;
                changed.ViewModel.RefreshAppearance();
            }
            sink.Flush();
            sink.Dispose();
            var options = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var stages = File.ReadLines(path).Select(line => System.Text.Json.JsonSerializer.Deserialize<NavigationTimingEvent>(line, options)).ToArray();
            var filters = stages.Where(stage => stage.Stage == "hero-blur-begin").Select(stage => stage.Count).ToArray();
            var copies = stages.Where(stage => stage.Stage == "hero-copy-end").Select(stage => stage.Count).ToArray();
            Require(filters.SequenceEqual([0, 0]) && copies.SequenceEqual([0, 0]),
                $"首图与换图应各渲染一次原图，实际半径 {string.Join(',', filters)}，复制字节 {string.Join(',', copies)}");
            await SaveProbeScreenAsync("performance-hero-cache-760-screen.png");
            changed.Release();
            frame.Content = null;
            frame.BackStack.Clear();
            Require(fixture.Actions.Plays == 0, "背景检查触发播放");
            await WritePerformanceEvidenceAsync("performance-hero-cache.json", new
            {
                visits = 30,
                reused = 29,
                steadyBytes,
                firstRequests,
                backdropRequests = requests - before,
                filters,
                copies,
                budgetBytes = DetailHeroCache.DefaultBudgetBytes,
                changedTagReloaded = true,
                settingsClearExecuted = true,
                clearRejectedOldPixels = true,
                realNetwork = false,
                mediaLoaded = false
            });
        }
        finally
        {
            NavigationTiming.Stop();
            if (frame.Content is IShellContent content) content.Release();
            frame.Content = null;
            frame.BackStack.Clear();
            ResizeProbeClient(1280, 900);
        }
    }
}
