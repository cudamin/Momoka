using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
