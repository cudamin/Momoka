using System.Collections.Specialized;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.Shell.Views;
using Momoka.Shell.Presentation;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task RecentSearchMotionAsync()
    {
        using var preference = new ProbeMotionScope();
        var failures = new List<string>();
        var log = new List<string>();
        void Check(bool passed, string result)
        {
            log.Add($"{(passed ? "通过" : "失败")} {result}");
            if (!passed) failures.Add(result);
        }
        try
        {
            foreach (var width in new[] { 1100, 720 })
            {
                HomeMotion.ApplyPreference(width == 1100);
                ResizeProbeClient(width, 760);
                await VerifyRecentAsync(clearAll: false);
                await VerifyRecentAsync(clearAll: true);
            }
            Require(failures.Count == 0, string.Join("；", failures));
        }
        finally
        {
            preference.Restore();
            ResizeProbeClient(1420, 980);
            await File.WriteAllLinesAsync(Path.Combine(_options.Paths.LogDirectory, "recent-search.txt"), log);
        }

        async Task VerifyRecentAsync(bool clearAll)
        {
            using var fixture = CreateFixture();
            await fixture.SelectAsync("recent-search.invalid");
            fixture.Settings.AggregateMode = false;
            var connection = fixture.Session.Capture().Connection;
            string[] terms = ["星海", "云间", "山川"];
            foreach (var term in terms.Reverse()) RecentSearch.Remember(fixture.Settings.Ui, connection, term);
            Require(fixture.SettingsService.TrySave(), "无法预存匿名历史");
            var frame = new Frame();
            _root.Children.Add(frame);
            try
            {
                Require(frame.Navigate(typeof(LibraryPage), LibraryRequest.Search(fixture.Services)), "最近搜索页导航失败");
                var page = (LibraryPage)frame.Content;
                var list = Get<ListView>(page, "RecentSearchList");
                var clear = Get<Button>(page, "ClearRecentSearches");
                var input = Get<AutoSuggestBox>(page, "SearchInput");
                var empty = Get<Grid>(page, "RecentSearchSection").Children.OfType<TextBlock>().Single();
                var rows = page.ViewModel.RecentSearches;
                await UntilAsync(() => page.IsReady && !page.ViewModel.Busy && list.ContainerFromIndex(2) is ListViewItem { IsLoaded: true, ActualHeight: > 0 });
                var animated = HomeMotion.AnimationsEnabled;
                var name = $"recent-search-{(int)_root.ActualWidth}";
                log.Add($"{name} 清空={clearAll}，动画={animated}，原生转场={string.Join(",", list.ItemContainerTransitions.Select(t => t.GetType().Name))}");
                Require(rows.Select(row => row.Title).SequenceEqual(terms) && empty.Visibility == Visibility.Collapsed
                    && clear.Visibility == Visibility.Visible, "匿名最近搜索初始顺序或空态错误");
                var changes = new List<NotifyCollectionChangedAction>();
                rows.CollectionChanged += (_, change) => changes.Add(change.Action);
                ListViewItem Container(int index) => (ListViewItem)list.ContainerFromIndex(index);
                Button Remove(int index)
                {
                    var button = Descendants(Container(index)).OfType<Button>().Single(b => b.Name == "RemoveRecentSearch");
                    Require(button.IsEnabled && new ButtonAutomationPeer(button).GetName() == rows[index].RemoveLabel,
                        "单条移除按钮不可用或读屏名称没有对应当前记录");
                    return button;
                }
                async Task CheckFocusAsync(int? index, string operation)
                {
                    await WaitForDiagnosticsFrameAsync();
                    var focused = FocusManager.GetFocusedElement(page.XamlRoot) as FrameworkElement;
                    var correct = index is { } target ? focused is not null && Inside(focused, Container(target))
                        && focused.ActualHeight > 0 && focused.Visibility == Visibility.Visible : page.SearchInputFocused;
                    Check(correct, $"{operation}焦点期望={(index is { } i ? rows[i].Title : "搜索框")}，实际={focused?.GetType().Name}/{focused?.Name}");
                }

                if (clearAll)
                {
                    using (new ProbeMotionScope())
                    {
                        HomeMotion.ApplyPreference(!HomeMotion.PreferenceEnabled);
                        CheckTransitions();
                    }
                    CheckTransitions();
                    void CheckTransitions() => Check((list.ItemContainerTransitions.Count > 0) == HomeMotion.AnimationsEnabled,
                        $"已打开的列表切换动画到 {HomeMotion.AnimationsEnabled}，原生转场数={list.ItemContainerTransitions.Count}");
                    // 锁住这个夹具独占的临时设置，验证生产写盘失败与焦点原在别处的路径。
                    var paths = fixture.Services.GetRequiredService<AppPaths>();
                    Require(input.Focus(FocusState.Keyboard) && page.SearchInputFocused, "搜索框无法取得焦点");
                    using (var locked = new FileStream(paths.SettingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        new ButtonAutomationPeer(Remove(0)).Invoke();
                        await UntilAsync(() => rows.Count == 2 && list.Items.Count == 2);
                        await CheckFocusAsync(null, "焦点在别处移除一条后");
                        var warning = Get<InfoBar>(page, "LibraryNoticeBar");
                        Check(fixture.SettingsService.HasUnsavedChanges && warning.IsOpen && warning.Visibility == Visibility.Visible
                            && warning.Severity == InfoBarSeverity.Warning && warning.Message.Contains("最近搜索暂未保存", StringComparison.Ordinal),
                            "写败保留已移除状态并显示未保存提示");
                        await SaveProbeScreenAsync($"{name}-unsaved-screen.png");
                    }
                    Require(clear.Focus(FocusState.Keyboard), "清除全部按钮无法取得焦点");
                    changes.Clear();
                    new ButtonAutomationPeer(clear).Invoke();
                    await UntilAsync(() => rows.Count == 0 && list.Items.Count == 0);
                    Check(changes.SequenceEqual([NotifyCollectionChangedAction.Reset]) && !fixture.SettingsService.HasUnsavedChanges,
                        "清除全部只重置一次并在解锁后保存");
                    await CheckFocusAsync(null, "清除全部后");
                }
                else
                {
                    var original = rows.ToArray();
                    var remove = Remove(1);
                    Require(remove.Focus(FocusState.Keyboard), "移除中间记录按钮无法取得焦点");
                    await SaveProbeScreenAsync($"{name}-before-screen.png");
                    await SampleRecentRemovalAsync(Container(1), Container(2), remove, name, animated, Check);
                    await UntilAsync(() => rows.Count == 2 && list.Items.Count == 2);
                    Require(rows.SequenceEqual([original[0], original[2]]) && changes.SequenceEqual([NotifyCollectionChangedAction.Remove]),
                        "单条移除重建了相邻行或移除了错误记录");
                    await CheckFocusAsync(1, "移除中间记录后");
                    await SaveProbeScreenAsync($"{name}-after-screen.png");
                    for (var index = 1; index >= 0; index--)
                    {
                        var last = Remove(index);
                        Require(last.Focus(FocusState.Keyboard), "末行按钮无法取得焦点");
                        new ButtonAutomationPeer(last).Invoke();
                        await UntilAsync(() => rows.Count == index && list.Items.Count == index);
                        await CheckFocusAsync(index == 1 ? 0 : null, index == 1 ? "移除末行后" : "移除唯一项后");
                    }
                }
                Check(empty.Visibility == Visibility.Visible && empty.ActualHeight > 0 && clear.Visibility == Visibility.Collapsed
                    && RecentSearch.Read(fixture.Settings.Ui, connection).Count == 0, "列表清空后显示无历史状态");
                await UntilAsync(() => VisibilityReveal.CurrentBoard(empty) is null);
                Check(empty.Opacity == 1 && ((empty.RenderTransform as TranslateTransform)?.Y ?? 0) == 0 && page.SearchInputFocused,
                    "最近搜索空态完整显示并保留输入焦点");
                Require(fixture.Actions.Plays == 0 && fixture.Transport.Requests.All(r => r.StartsWith("GET ", StringComparison.Ordinal)),
                    "最近搜索探针意外播放或写入服务器");
                await SaveProbeScreenAsync($"{name}-{(clearAll ? "clear" : "last")}-screen.png");
            }
            finally
            {
                (frame.Content as IShellContent)?.Release();
                _root.Children.Remove(frame);
            }
        }
    }

    // 两个实屏标记分列取样。被删行的占位图标测淡出，下一行标题测补位，不用布局终值推断中间帧。
    private async Task SampleRecentRemovalAsync(ListViewItem removed, ListViewItem next, Button remove,
        string name, bool animated, Action<bool, string> check)
    {
        var icon = Descendants(removed).OfType<FontIcon>().Single(i => i.Glyph == "\uE8E5");
        var title = Descendants(next).OfType<TextBlock>().Single(t => t.Text == "山川");
        var window = _window!;
        var topMost = window.TopMost;
        var oldIcon = icon.Foreground;
        var oldTitle = title.Foreground;
        try
        {
            window.TopMost = true;
            icon.Foreground = title.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Lime);
            await WaitForDiagnosticsFrameAsync();
            await SettleUnexpectedPopupsAsync([]);
            RequireIslandMatchesClient();
            var scale = _root.XamlRoot.RasterizationScale;
            var start = removed.TransformToVisual(_root).TransformPoint(default);
            var end = next.TransformToVisual(_root).TransformPoint(default);
            var step = (end.Y - start.Y) * scale;
            var x = title.TransformToVisual(_root).TransformPoint(default).X;
            var area = new MotionMarkerRegion((int)(start.X * scale), (int)(start.Y * scale),
                (int)((x + 110) * scale), (int)((end.Y + next.ActualHeight) * scale) - 1);
            var split = (int)((x - 8) * scale) - area.Left;
            var region = new MotionCaptureRegion(area, 0);
            var hwnd = window.Handle;
            var samples = new List<(MotionMarkerFrame Icon, MotionMarkerFrame Title)>();
            var ready = Pending<bool>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            CompositionPlaybackProbe.MotionScreenFrame? fade = null, move = null;
            var sampler = MotionScreenSampler.RunAsync(() => CompositionPlaybackProbe.CaptureMotionFrame(hwnd, clock.ElapsedMilliseconds, region),
                (frame, timing) =>
                {
                    var p = frame.Pixels;
                    var left = MotionProbeEvidence.Read(p.Bytes, p.Width, p.Height, p.Stable, p.At, false, new(0, 0, split - 1, p.Height - 1));
                    var right = MotionProbeEvidence.Read(p.Bytes, p.Width, p.Height, p.Stable, p.At, false, new(split, 0, p.Width - 1, p.Height - 1));
                    if (!p.Stable || samples.Count == 0 && (!left.Visible || !right.Visible)) return;
                    samples.Add((left, right));
                    if (samples.Count > 1 && left.Visible && right.Visible && timing.CaptureMs < 60) ready.TrySetResult(true);
                    var initial = samples[0];
                    var travel = initial.Title.Top - right.Top;
                    // WinUI 可能把退出图标向右移进标题列。只有标题本身的上下边缘一起移动才算补位。
                    if (right.Visible && travel > step * .1 && travel < step * .9
                        && Math.Abs(initial.Title.Bottom - right.Bottom - travel) <= 2) move ??= frame;
                    if (left.Visible && (left.Green < initial.Icon.Green - 15 || left.Pixels < initial.Icon.Pixels * .8)) fade ??= frame;
                }, () => clock.Elapsed.TotalMilliseconds, 1200, 16, CancellationToken.None);
            try
            {
                await ready.Task.WaitAsync(TimeSpan.FromMilliseconds(850));
                new ButtonAutomationPeer(remove).Invoke();
            }
            finally { await sampler; }
            await WritePerformanceEvidenceAsync($"{name}-frames.json", new { step, animated, frames = samples.Select(s => new { s.Icon, s.Title }) });
            if (fade is not null) await fade.SaveAsync(Path.Combine(_options.Paths.LogDirectory, $"{name}-fade-screen.png"));
            if (move is not null) await move.SaveAsync(Path.Combine(_options.Paths.LogDirectory, $"{name}-move-screen.png"));
            var final = samples[^1];
            check((fade is not null) == animated && (move is not null) == animated,
                $"动画={animated}，实屏淡出中帧={fade is not null}，补位中帧={move is not null}");
            check(!final.Icon.Visible && final.Title.Visible && Math.Abs(samples[0].Title.Top - final.Title.Top - step) <= 2,
                "实屏被删行消失且下一行补齐一个行高");
        }
        finally
        {
            icon.Foreground = oldIcon;
            title.Foreground = oldTitle;
            window.TopMost = topMost;
        }
    }
}
