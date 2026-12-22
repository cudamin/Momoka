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
        using var sink = new NavigationTimingFileSink(Path.Combine(_options.Paths.LogDirectory, "hero-cache-timing.ndjson"));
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
            seed.BackdropImageTags = ["changed"];
            Require(frame.Navigate(typeof(DetailPage), DetailRequest.For(fixture.Services, seed)), "换图详情导航失败");
            var changed = (DetailPage)frame.Content!;
            await UntilAsync(() => changed.ViewModel.HeroImage is not null && changed.IsReady);
            await LayoutAsync(changed);
            Require(!ReferenceEquals(first, changed.ViewModel.HeroImage), "图片标签变更仍沿用旧背景");
            var oldTicket = Get<DetailHeroCache.Ticket>(changed.ViewModel, "_heroCacheTicket");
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
            var generation = Get<int>(changed.ViewModel, "_heroBlurGeneration");
            await LayoutAtClientSizeAsync(changed, 760, 900);
            Require(Get<int>(changed.ViewModel, "_heroBlurGeneration") == generation
                && ReferenceEquals(changed.ViewModel.HeroImage, picture) && cache.Bytes == 0, "调整宽度时原图被重新处理");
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
