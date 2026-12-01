using System.Collections.Concurrent;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.LocalMedia;
using Momoka.Shell.Media;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ArtworkLifecycleTests
{
    internal static void Register()
    {
        Test("本地库海报：回收容器换项不再Loaded也为新作品读取图片", () =>
        {
            using var fixture = new Fixture();
            var first = fixture.Group("first");
            var second = fixture.Group("second");
            var surface = fixture.Surface(first);
            fixture.Page.InvokeGroupLoaded(surface);
            fixture.Complete(first);
            surface.Tag = second;
            fixture.Complete(second);
            Assert.Null(first.Poster, "换项应释放旧作品图片");
            Assert.NotNull(second.Poster, "换项不能依赖下一次Loaded");
        });

        Test("本地库海报：仍有XamlRoot的回收卸载保留图片，真离树释放", () =>
        {
            using var fixture = new Fixture();
            var group = fixture.Group("one");
            var surface = fixture.Surface(group);
            fixture.Page.InvokeGroupLoaded(surface);
            fixture.Complete(group);
            var poster = group.Poster;
            fixture.Page.InvokeGroupUnloaded(surface);
            Assert.True(ReferenceEquals(poster, group.Poster), "幻影Unloaded不能清掉仍在屏上的图片");
            surface.XamlRoot = null;
            fixture.Page.InvokeGroupUnloaded(surface);
            Assert.Null(group.Poster);
        });

        Test("本地库海报：同作品交给新容器后旧容器迟到卸载不能清图", () =>
        {
            using var fixture = new Fixture();
            var group = fixture.Group("one");
            var old = fixture.Surface(group);
            var current = fixture.Surface(group);
            fixture.Page.InvokeGroupLoaded(old);
            fixture.Complete(group);
            fixture.Page.InvokeGroupLoaded(current);
            old.XamlRoot = null;
            fixture.Page.InvokeGroupUnloaded(old);
            Assert.NotNull(group.Poster, "迟到的旧容器不得释放新持有者的海报");
            fixture.Page.Release();
            Assert.Null(group.Poster, "离页必须释放页面仍持有的图片");
        });
    }

    private sealed class Fixture : SynchronizationContext, IDisposable
    {
        private readonly SynchronizationContext? _previous = Current;
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly string _root = Path.Combine(Path.GetTempPath(), "momoka-artwork-lifecycle-" + Guid.NewGuid().ToString("N"));
        private readonly XamlRoot _xamlRoot = new();
        internal LocalLibraryPage Page { get; } = new();
        internal Fixture() { Directory.CreateDirectory(_root); SetSynchronizationContext(this); }
        public override void Post(SendOrPostCallback callback, object? state) => _queue.Enqueue((callback, state));
        internal LocalLibraryGroup Group(string id)
        {
            var image = Path.Combine(_root, id + ".png");
            File.WriteAllBytes(image, [1, 2, 3, 4]);
            var video = Path.Combine(_root, id + ".mkv");
            var entry = new LocalMediaLibraryEntry(id, "fixture", new LocalMediaSource(video, 1, DateTime.UnixEpoch), video,
                new LocalMediaMetadata(id, 2026, LocalMediaType.Movie, "tmdb", id),
                [new LocalMediaItemResult(image, LocalMediaOutputKind.Poster, true, "")], DateTimeOffset.UnixEpoch, true, true);
            return new LocalLibraryGroup([entry]);
        }
        internal ItemContainer Surface(LocalLibraryGroup group) => new() { Tag = group, XamlRoot = _xamlRoot };
        internal void Complete(LocalLibraryGroup group)
        {
            var pending = new TaskCompletionSource<BitmapImage?>();
            PosterLoader.Pending = pending;
            try
            {
                Assert.True(SpinWait.SpinUntil(() => !_queue.IsEmpty, TimeSpan.FromSeconds(2)), "实际图片读取续体没有启动");
                Assert.True(_queue.TryDequeue(out var read));
                read.Callback(read.State);
                pending.SetResult(new BitmapImage());
                while (_queue.TryDequeue(out var work)) work.Callback(work.State);
                Assert.NotNull(group.Poster, "实际图片读取/解码边界没有回填当前作品");
            }
            finally { PosterLoader.Pending = null; }
        }
        public void Dispose()
        {
            Page.Release();
            PosterLoader.Pending = null;
            SetSynchronizationContext(_previous);
            Directory.Delete(_root, recursive: true);
        }
    }
}
