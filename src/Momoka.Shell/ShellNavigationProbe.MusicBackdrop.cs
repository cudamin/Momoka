using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 故意不听请求撤销，让上一首的原始图片字节在下一首已经上屏后才到达。
    private sealed class MusicArtReply
    {
        internal TaskCompletionSource<bool> Requested { get; } = Pending<bool>();
        internal TaskCompletionSource<bool> Release { get; } = Pending<bool>();
        internal TaskCompletionSource<bool> Returned { get; } = Pending<bool>();

        internal async Task<HttpResponseMessage> ReplyAsync(byte[] bytes)
        {
            Requested.TrySetResult(true);
            await Release.Task.ConfigureAwait(false);
            Returned.TrySetResult(true);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        }
    }

    private async Task MusicBackdropAsync(ShellPage shell, MusicPlayerPage page, EmbyItem[] tracks,
        MusicVolumeBackend backend, MusicArtReply delayed, List<object> trace)
    {
        var vm = page.ViewModel;
        var current = Get<Image>(page, "Ambient");
        var former = Get<Image>(page, "FormerAmbient");
        var next = Get<Button>(page, "NextButton");
        var title = Get<TextBlock>(page, "TrackTitle");
        var lyrics = Get<ListView>(page, "LyricsList");
        var systemContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        var sampleLevels = Environment.GetEnvironmentVariable("MOMOKA_PROBE_MUSIC_ART") == "1";
        if (sampleLevels) Require(!systemContrast && !DualScreenProbe.IsPaired && _options.ProbeSections is { Count: 1 } selected
            && selected.Contains(Momoka.Infrastructure.ShellProbeSections.MicroMotion),
            "切歌三档对照需要非高对比度、单屏独选的微动效分区");

        async Task MoveAsync(int index)
        {
            var previous = backend.Handle;
            Invoke(index > vm.QueueIndex ? next : Get<Button>(page, "PreviousButton"));
            await UntilAsync(() => vm.CurrentKey == tracks[index].IdentityKey && title.Text == tracks[index].Name
                && backend.Handle is { } handle && !ReferenceEquals(handle, previous) && handle.Listening.Task.IsCompleted);
            backend.Handle!.PublishVolume(vm.Volume);
            await UntilAsync(() => !vm.Preparing && vm.HasLyrics && lyrics.Visibility == Visibility.Visible);
        }

        bool Landed() => former.Source is null && former.Visibility == Visibility.Collapsed && page.AmbientFade is null;
        bool Showing(int index) => current.Visibility == Visibility.Visible && current.Opacity == 1
            && current.Source is not null && ReferenceEquals(current.Source, vm.AmbientArtwork?.RowPoster)
            && vm.AmbientArtwork?.LoadedPosterArtwork?.ItemId == tracks[index].Id;

        await MoveAsync(1);
        if (!systemContrast)
        {
            await UntilAsync(() => Showing(1) && Landed());
            var first = current.Source;
            await SaveReturnFrameAsync(shell, "music-ambient-start-render.png");
            await MoveAsync(2);
            await delayed.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(ReferenceEquals(former.Source, first) && former.Visibility == Visibility.Visible
                && current.Source is null && page.AmbientFade is null, "迟到图尚未解码就撤下上一张背景或启动过渡");
            await MoveAsync(3);
            await UntilAsync(() => Showing(3) && page.AmbientFade is not null);
            var last = current.Source;
            var fade = page.AmbientFade!;
            fade.Pause();
            try
            {
                fade.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(230));
                await UntilAsync(() => former.Opacity is > 0 and < 1);
                Require(ReferenceEquals(former.Source, first) && !former.IsHitTestVisible && !current.IsHitTestVisible,
                    "快速换曲没有从最后实际可见的背景交接，或背景遮挡了输入");
                trace.Add(new { step = "ambient-middle", vm.CurrentKey, former.Opacity, title.Text, vm.HasLyrics });
                await SaveReturnFrameAsync(shell, "music-ambient-middle-render.png");
            }
            finally { fade.Resume(); }
            await UntilAsync(Landed);
            var sourceChanges = 0;
            var token = current.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) => sourceChanges++);
            try
            {
                delayed.Release.TrySetResult(true);
                await delayed.Returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await SaveReturnFrameAsync(shell, "music-ambient-late-render.png");
                Require(sourceChanges == 0 && Showing(3) && ReferenceEquals(last, current.Source) && Landed(),
                    "乙图迟到覆盖或重播了丙图");
                trace.Add(new { step = "ambient-late", vm.CurrentKey, sourceChanges });
            }
            finally { current.UnregisterPropertyChangedCallback(Image.SourceProperty, token); }

            await MoveAsync(2);
            await UntilAsync(() => Showing(2) && page.AmbientFade is not null);
            HomeMotion.ApplyPreference(false);
            Require(Landed() && Showing(2), "过渡中关闭应用动画未直接落定");
            await MoveAsync(3);
            await UntilAsync(() => Showing(3));
            Require(Landed(), "关动画切歌仍保留上一曲氛围图");
            await SaveReturnFrameAsync(shell, "music-ambient-disabled-render.png");
            HomeMotion.ApplyPreference(true);
            if (sampleLevels) await CheckTrackArtworkAsync();
        }

        // 在系统读取边界模拟高对比度，不改变 Windows 本身的主题或无障碍设置。
        try
        {
            if (!systemContrast) Call(page, "ApplySurfaceAppearance", true);
            Require(current.Visibility == Visibility.Collapsed && current.Source is null && Landed()
                && lyrics.Visibility == Visibility.Visible && next.IsEnabled && next.IsHitTestVisible,
                "高对比度没有隐藏氛围图或歌词、控制不可用");
            trace.Add(new { step = "ambient-high-contrast", simulated = !systemContrast });
            await SaveReturnFrameAsync(shell, "music-ambient-contrast-render.png");
        }
        finally { if (!systemContrast) Call(page, "ApplySurfaceAppearance", false); }

        if (!systemContrast)
        {
            await UntilAsync(() => Showing(3));
            await MoveAsync(4);
            await RequireFallbackAsync("missing");
            await MoveAsync(5);
            await MoveAsync(6);
            await UntilAsync(() => Showing(6));
            await MoveAsync(5);
            await RequireFallbackAsync("broken");
            await MoveAsync(4);
            await MoveAsync(3);
            await UntilAsync(() => Showing(3));
            await MoveAsync(2);
            await UntilAsync(() => page.AmbientFade is not null);
        }
        Invoke(Get<Button>(page, "CollapseButton"));
        await UntilAsync(() => page.Visibility == Visibility.Collapsed && !page.IsArtworkConnected);
        Require(current.Source is null && Landed(), "收起播放页后仍保留过渡图");
        trace.Add(new { step = "ambient-collapse-released", vm.CurrentKey });

        // 已经走过 2、3 两首的延迟到图和禁用动画路径。复用同一匿名队列和真实按钮。
        async Task CheckTrackArtworkAsync()
        {
            var bar = shell.MusicBarHost;
            var issues = new List<string>();
            var gpu = HomeMotion.GpuPreferenceEnabled;
            var saved = HomeMotion.PreferenceLevel;
            var counter = 0;
            var hidden = 0;
            var registration = bar.FormerArtwork.RegisterPropertyChangedCallback(Image.SourceProperty, (_, _) =>
            {
                if (bar.Visibility == Visibility.Collapsed && bar.FormerArtwork.Source is not null) hidden++;
            });
            try
            {
                foreach (var (level, switchTo, index, expectedCover, expectedAmbient) in new[]
                {
                    (UiAnimationLevel.Full, UiAnimationLevel.Reduced, 2, 220, 500),
                    (UiAnimationLevel.Reduced, UiAnimationLevel.Full, 3, 100, 0),
                    (UiAnimationLevel.Off, UiAnimationLevel.Off, 2, 0, 0),
                    (UiAnimationLevel.Reduced, UiAnimationLevel.Reduced, 3, 100, 0)
                })
                {
                    HomeMotion.ApplyPreference(level, gpu);
                    await UntilAsync(() => page.FormerArtwork.Source is null && page.CoverFade is null
                        && page.ArtworkImage.Source is not null && Landed() && Showing(vm.QueueIndex));
                    var before = hidden;
                    var oldCover = page.ArtworkImage.Source;
                    var label = (++counter).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    Require(vm.QueueIndex == (index == 2 ? 3 : 2) && bar.Visibility == Visibility.Collapsed
                        && page.Visibility == Visibility.Visible && HomeMotion.EffectiveLevel == level,
                        "切歌对照未处于目标播放页、曲目或档位");
                    Storyboard? cover = null;
                    Storyboard? ambient = null;
                    var frames = 0;
                    void Collect(object? sender, object args)
                    {
                        if (vm.CurrentKey != tracks[index].IdentityKey) return;
                        frames++;
                        if (cover is null && page.CoverFade is { } c) { cover = c; c.Pause(); }
                        if (ambient is null && page.AmbientFade is { } a) { ambient = a; a.Pause(); }
                    }
                    CompositionTarget.Rendering += Collect;
                    try
                    {
                        await MoveAsync(index);
                        await UntilAsync(() => Showing(index) && page.ArtworkImage.Source is not null
                            && !ReferenceEquals(oldCover, page.ArtworkImage.Source) && frames >= 2);
                        await WaitForDiagnosticsFrameAsync();
                        var coverMs = DurationOf(cover);
                        var ambientMs = DurationOf(ambient);
                        if (coverMs > 0) cover!.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(coverMs / 2));
                        if (ambientMs > 0) ambient!.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ambientMs / 2));
                        await WaitForDiagnosticsFrameAsync();
                        var imageValid = cover is null ? page.FormerArtwork.Source is null
                            : ReferenceEquals(page.FormerArtwork.Source, oldCover) && page.FormerArtwork.Opacity is > 0 and < 1;
                        var reading = new
                        {
                            step = "music-art-level",
                            label,
                            level = level.ToString(),
                            next = switchTo.ToString(),
                            index,
                            gpu,
                            frames,
                            coverMs,
                            ambientMs,
                            imageValid,
                            hiddenCrossfades = hidden - before,
                            former = page.FormerArtwork.Opacity,
                            formerAmbient = former.Opacity,
                            vm.HasLyrics,
                            title.Text,
                            page.IsArtworkConnected,
                            next.IsEnabled
                        };
                        trace.Add(reading);
                        await SaveProbeScreenAsync($"music-art-{label}-middle-screen.png");
                        HomeMotion.ApplyPreference(switchTo, gpu);
                        var settled = Landed() && page.CoverFade is null && page.FormerArtwork.Source is null;
                        trace.Add(new { step = "music-art-change", label, settled });
                        if (switchTo != level && !settled) issues.Add(label + " 换档后旧动画仍在运行");
                        if (coverMs != expectedCover || ambientMs != expectedAmbient || !imageValid || before != hidden)
                            issues.Add(label + " 封面、背景时长或隐藏底栏动效不符");
                    }
                    finally
                    {
                        CompositionTarget.Rendering -= Collect;
                        if (cover is not null && ReferenceEquals(cover, page.CoverFade)) cover.Resume();
                        if (ambient is not null && ReferenceEquals(ambient, page.AmbientFade)) ambient.Resume();
                    }
                    await UntilAsync(() => Landed() && page.FormerArtwork.Source is null && page.CoverFade is null);
                    Require(Showing(index) && title.Text == tracks[index].Name && lyrics.Visibility == Visibility.Visible
                        && next.IsEnabled && next.IsHitTestVisible && HomeMotion.GpuPreferenceEnabled == gpu,
                        "切歌改变了背景归属、歌词、按钮或 GPU 偏好");
                    await SaveProbeScreenAsync($"music-art-{label}-end-screen.png");
                }
            }
            finally
            {
                bar.FormerArtwork.UnregisterPropertyChangedCallback(Image.SourceProperty, registration);
                HomeMotion.ApplyPreference(saved, gpu);
            }
            trace.Add(new { step = "music-art-summary", issues });
            Require(issues.Count == 0, string.Join(" / ", issues));

            static double DurationOf(Storyboard? board) => board is null ? 0
                : board.Children.Count == 1 && board.Children[0] is DoubleAnimation animation
                    ? animation.Duration.TimeSpan.TotalMilliseconds : -1;
        }

        async Task RequireFallbackAsync(string reason)
        {
            await UntilAsync(() => vm.AmbientArtwork is { ImagePending: false } && current.Source is null && Landed());
            await UntilAsync(() => page.FormerArtwork.Source is null && page.CoverFade is null && HomeMotion.CurrentBoard(title) is null);
            await LayoutAsync(page);
            Require(lyrics.Visibility == Visibility.Visible && next.IsEnabled, "缺图或坏图影响了歌词和切歌控件");
            trace.Add(new { step = "ambient-" + reason, vm.CurrentKey });
            await SaveReturnFrameAsync(shell, $"music-ambient-{reason}-render.png");
        }
    }
}
