using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PageLoadTests
{
    internal static void Register()
    {
        Test("页面载入：架构说明指向页面与音乐分页实际使用的请求代次", () =>
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Momoka.sln"))) dir = dir.Parent;
            var root = dir!.FullName;
            var doc = File.ReadAllText(Path.Combine(root, "docs", "架构总览.md"));
            Assert.Contains("先交接当前请求，再同步取消旧请求", doc);
            Assert.Contains("LoadGeneration.cs", doc);
            Assert.Contains("队列保留当时的分页记录与来源", doc);
            var page = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "MusicLibraryPage.xaml.cs"));
            Assert.Contains("var queue = ViewModel.CaptureQueue()", page);
            Assert.Contains("shell.PlayMusicAsync(card.Item, queue.Displayed, queue.Load)", page);
            var music = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "ViewModels", "MusicLibraryViewModel.cs"));
            Assert.DoesNotContain("LoadGeneration", music);
            Assert.Contains("EndLoad(token)", music);
        });
        Test("页面载入：旧请求的取消回调开始另一页，过期入口不得发布归属或覆盖新页", () =>
        {
            using var page = new Page();
            var owner = page.Begin();
            CancellationToken nested = default;
            using var registration = owner.Register(() => nested = page.Begin());
            var outer = page.Begin();
            Assert.Equal(nested, page.Published);
            Assert.True(outer.IsCancellationRequested);
            page.End(outer);
            Assert.True(page.Busy && !page.IsReady);
            page.End(nested);
            Assert.True(!page.Busy && page.IsReady);
        });
        Test("页面载入：清掉上一条通知时重入并产生新通知，保留新页的操作", () =>
        {
            using var page = new Page();
            page.Open("旧操作");
            CancellationToken newer = default;
            page.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(page.NoticeActionLabel) || page.NoticeActionLabel is not null) return;
                newer = page.Begin();
                page.Open("新操作");
            };
            var outer = page.Begin();
            page.End(outer);
            Assert.True(outer.IsCancellationRequested);
            Assert.True(page.NoticeOpen);
            Assert.Equal("新操作", page.NoticeActionLabel);
            page.InvokeNoticeAction();
            Assert.Equal("新操作", page.Activated);
            page.End(newer);
            Assert.True(page.IsReady && !page.Busy);
        });
        Test("页面载入：取消回调开启新请求后，新请求的忙碌状态不被前一次取消覆盖", () =>
        {
            using var page = new Page();
            var owner = page.Begin();
            CancellationToken newer = default;
            using var registration = owner.Register(() => newer = page.Begin());
            page.Cancel();
            Assert.True(page.Busy && !page.IsReady && page.Current(newer));
            page.End(newer);
            Assert.True(!page.Busy && page.IsReady);
        });
        Test("页面载入：保留提示、后台核对、重进清理与完成顺序", () =>
        {
            using var page = new Page();
            page.Open("保留操作");
            var initial = page.Begin(preserve: true);
            Assert.True(page.NoticeOpen && page.Busy);
            page.End(initial);
            var background = page.Background();
            Assert.True(page.IsReady && !page.Busy && page.NoticeOpen);
            var next = page.Begin();
            Assert.True(background.IsCancellationRequested);
            Assert.False(page.NoticeOpen);
            page.InvokeNoticeAction();
            Assert.Null(page.Activated);
            page.End(background);
            Assert.True(page.Busy && !page.IsReady);
            page.End(next);
            Assert.True(page.IsReady && !page.Busy);
        });
    }

    private sealed class Page : PageViewModel
    {
        internal CancellationToken Published { get; private set; }
        internal string? Activated { get; private set; }
        internal CancellationToken Begin(bool preserve = false) => BeginLoad(token => Published = token, preserve);
        internal CancellationToken Background() => BeginBackgroundLoad();
        internal bool Current(CancellationToken token) => IsCurrent(token);
        internal void End(CancellationToken token) => EndLoad(token);
        internal void Open(string label) => Notify("提示", "正文", InfoBarSeverity.Warning, label, () => Activated = label);
        public override Task ReloadAsync() => Task.CompletedTask;
    }
}
