using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Shell.Views;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private static Task WaitForPageTabAsync(FrameworkElement page)
    {
        var pill = Get<Border>(page, "SectionPill");
        return UntilAsync(() => pill.Visibility == Visibility.Collapsed && LibraryMotion.CurrentBoard(pill) is null);
    }

    // 只在 page-tabs 画面轮改变应用的临时档位。每次点击走 UIA，检查页面自己的结果和指示层的先后关系。
    private async Task ProbePageTabPairAsync(string scene, FrameworkElement page, ToggleButton first, ToggleButton second,
        Func<bool> atFirst, Func<bool> atSecond, Func<bool>? ready = null, Func<int>? changes = null)
    {
        if (_options.ProbeSections?.Contains(ShellProbeSections.PageTabs) != true) return;
        using var restore = new ProbeMotionScope();
        var row = (WrapRow)first.Parent;
        var pill = Get<Border>(page, "SectionPill");
        var contrast = new AccessibilitySettings().HighContrast;
        var report = Path.Combine(_options.Paths.LogDirectory, "page-tab-motion.txt");
        Require(first.IsChecked == true && atFirst() && second.Parent == row && !pill.IsHitTestVisible
            && pill.Parent is Canvas { IsHitTestVisible: false }, $"{scene} 页签初始选择或滑层命中异常");
        await WaitForPageTabAsync(page);
        foreach (var level in new[] { UiAnimationLevel.Full, UiAnimationLevel.Reduced, UiAnimationLevel.Off })
            foreach (var gpu in new[] { false, true })
            {
                HomeMotion.ApplyPreference(level, gpu);
                var plays = HomeMotion.AnimationsEnabled && !contrast;
                var label = $"{scene}/{level}/gpu-{gpu}";
                var pairChanges = changes?.Invoke();
                var forward = await InputAsync(second, atSecond, plays, label);
                try
                {
                    Rect? middle = null;
                    if (forward is not null)
                    {
                        if (level == UiAnimationLevel.Reduced)
                            Require(forward.Children.All(x => x is DoubleAnimation && x.Duration.TimeSpan == TimeSpan.FromMilliseconds(100)),
                                $"{label} 精简仍有回弹或长轨道");
                        else Require(forward.Children.All(x => x is DoubleAnimationUsingKeyFrames), $"{label} 完整档丢失分类回弹");
                        var start = await SeekAsync(forward, 0);
                        var source = Bounds(first, row);
                        Require(Close(start, source), $"{label} 首帧没有从原页签出发 {start} / {source}");
                        middle = await SeekAsync(forward, 38);
                        Require(Math.Abs(middle.Value.Left - start.Left) > 1 && !Close(middle.Value, Bounds(second, row)),
                            $"{label} 没有读到滑动中帧 {start} / {middle}");
                    }
                    if (ready is not null) await UntilAsync(ready);
                    if (!gpu)
                    {
                        var name = $"page-tab-{scene}-{level}.png";
                        if (page is ContentDialog dialog) await SaveProbeScreenAsync(name, PopupContaining(dialog));
                        else await SaveProbeScreenAsync(name);
                    }
                    var reverse = await InputAsync(first, atFirst, plays, label);
                    try
                    {
                        if (reverse is not null)
                        {
                            var reversed = await SeekAsync(reverse, 0);
                            Require(reverse != forward && middle is { } pose && Close(pose, reversed),
                                $"{label} 快速反向跳回端点 {middle} / {reversed}");
                        }
                    }
                    finally { Resume(reverse); }
                    await WaitForPageTabAsync(page);
                    if (ready is not null) await UntilAsync(ready);
                    Require(atFirst() && (changes is null || changes() == pairChanges + 2) && first.IsChecked == true && second.IsChecked == false && Fill(second).Opacity == 1
                        && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), first), $"{label} 反向后业务、焦点或底色未归还");
                    RequirePageTab(first);
                    File.AppendAllText(report, $"{label} effective={HomeMotion.EffectiveLevel} contrast={contrast} played={plays} mid={middle} returned=True\n");
                }
                finally { Resume(forward); }
            }

        async Task<Storyboard?> InputAsync(ToggleButton button, Func<bool> committed, bool plays, string label)
        {
            var clicks = 0;
            var starts = 0;
            var before = changes?.Invoke();
            var selectionAtStart = false;
            Storyboard? observed = null;
            Exception? failure = null;
            bool Selected() => button.IsChecked == true && row.Children.OfType<ToggleButton>().Count(t => t.IsChecked == true) == 1;
            bool Updated() => committed() && (changes is null || changes() == before + 1);
            void OnClick(object sender, RoutedEventArgs e)
            {
                clicks++;
                try
                {
                    observed = LibraryMotion.CurrentBoard(pill);
                    observed?.Pause();
                }
                catch (Exception error) { failure = error; }
            }
            var token = pill.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
            {
                if (pill.Visibility != Visibility.Visible) return;
                starts++;
                selectionAtStart = Selected() && Updated() && LibraryMotion.CurrentBoard(pill) is null;
            });
            button.Click += OnClick;
            try
            {
                Require(button.Focus(FocusState.Keyboard), $"{label}/{button.Name} 页签无法聚焦");
                var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button)!;
                var provider = (IToggleProvider)peer.GetPattern(PatternInterface.Toggle);
                provider.Toggle();
                await UntilAsync(() => clicks != 0);
                if (failure is not null) throw new InvalidOperationException($"{label} 无法暂停页签时钟", failure);
                Require(clicks == 1 && Selected() && Updated() && provider.ToggleState == ToggleState.On
                    && ReferenceEquals(FocusManager.GetFocusedElement(page.XamlRoot), button), $"{label}/{button.Name} 一次输入未唯一选中并更新业务");
                Require(plays ? starts == 1 && selectionAtStart && observed is not null && Fill(button).Opacity == 0
                        : starts == 0 && observed is null && pill.Visibility == Visibility.Collapsed && Fill(button).Opacity == 1,
                    $"{label}/{button.Name} 动画启动顺序、档位或选中底异常，开始次数={starts} 业务先行={selectionAtStart}");
                return observed;
            }
            catch
            {
                Resume(observed);
                throw;
            }
            finally
            {
                button.Click -= OnClick;
                pill.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty, token);
            }
        }

        async Task<Rect> SeekAsync(Storyboard board, int ms)
        {
            board.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms));
            await Task.Delay(45);
            Require(ReferenceEquals(board, LibraryMotion.CurrentBoard(pill)), $"{scene} 取样时指示层被撤销");
            return Bounds(pill, row);
        }
        void Resume(Storyboard? board)
        {
            if (board is not null && ReferenceEquals(board, LibraryMotion.CurrentBoard(pill))) board.Resume();
        }
        static Border Fill(ToggleButton button) => Descendants(button).OfType<Border>().Single(b => b.Name == "TabFill");
        static bool Close(Rect a, Rect b) => Math.Abs(a.Left - b.Left) <= 1 && Math.Abs(a.Width - b.Width) <= 1
            && Math.Abs(a.Top - b.Top) <= 1 && Math.Abs(a.Height - b.Height) <= 1;
    }
}
