using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Interop;
using Momoka.Shell.Views;
using Momoka.Shell.Windowing;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class Program
{
    private static void RegisterDialogFront()
    {
        Test("独占弹幕设置：原生置顶窗之前显示，关闭恢复主窗层级", () =>
        {
            var shell = DialogShell();
            shell.RequestDanmakuForTest();
            Assert.NotNull(ContentDialog.Latest);
            Assert.True(Native.HostInFront, "弹窗已打开却仍被独占置顶窗遮挡");
            Assert.True(Native.HostTopMost);
            Assert.False(shell.Window!.TopMost, "临时前置不能改变主窗图钉");
            shell.CloseDialog();
            Assert.False(Native.HostTopMost);
            Assert.False(shell.DialogOpen);
            Assert.Equal(1, DanmakuPanel.Closed);
        });
        Test("独占弹幕设置：旧下一拍激活在关闭后不能重新提窗", () =>
        {
            var shell = DialogShell();
            shell.RequestDanmakuForTest();
            shell.CloseDialog(drain: false);
            Native.HostInFront = false;
            shell.Queue.Drain();
            Assert.False(Native.HostInFront);
            Assert.False(Native.HostTopMost);
        });
        Test("独占弹幕设置：重复请求只保留一张，关闭后可以重开", () =>
        {
            var shell = DialogShell();
            shell.RequestDanmakuForTest();
            shell.RequestDanmakuForTest();
            Assert.Equal(1, ContentDialog.Shows);
            shell.CloseDialog();
            shell.RequestDanmakuForTest();
            Assert.Equal(2, ContentDialog.Shows);
            Assert.True(Native.HostInFront);
            shell.CloseDialog();
        });
        Test("独占弹幕设置：创建失败清理守卫和临时层级，下一次仍可打开", () =>
        {
            var shell = DialogShell();
            DanmakuPanel.FailCreate = true;
            var context = new CapturedExceptionContext();
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(context);
            try { shell.RequestDanmakuForTest(); }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
            context.Drain();
            Assert.Equal(0, context.Errors.Count, "async void创建失败逃出事件处理器");
            Assert.False(shell.DialogOpen);
            Assert.False(Native.HostTopMost);
            DanmakuPanel.FailCreate = false;
            shell.RequestDanmakuForTest();
            Assert.Equal(1, ContentDialog.Shows);
            shell.CloseDialog();
        });
        Test("独占弹幕设置：原主窗已置顶时，关闭保持原生层级", () =>
        {
            var shell = DialogShell();
            shell.Window!.TopMost = true;
            Native.SetWindowPos(shell.Window.Handle, Native.HwndTopMost, 0, 0, 0, 0, Native.SwpNoSize | Native.SwpNoMove);
            shell.RequestDanmakuForTest();
            shell.CloseDialog();
            Assert.True(Native.HostTopMost);
            Assert.True(shell.Window.TopMost);
        });
        Test("独占弹幕设置：前置作用域嵌套和重复释放只在最后归还", () =>
        {
            var shell = DialogShell();
            var first = shell.Window!.BringDialogToFront();
            var second = shell.Window.BringDialogToFront();
            first.Dispose();
            Assert.True(Native.HostTopMost);
            first.Dispose();
            second.Dispose();
            Assert.False(Native.HostTopMost);
            second.Activate();
            Assert.False(Native.HostTopMost);
        });
        Test("独占弹幕设置：下一拍原生提窗失败留在错误边界，不逃到UI线程", () =>
        {
            var shell = DialogShell();
            shell.RequestDanmakuForTest();
            Native.FailSetWindowPos = true;
            shell.Queue.Drain();
            Native.FailSetWindowPos = false;
            shell.CloseDialog();
            Assert.False(Native.HostTopMost);
            Assert.False(shell.DialogOpen);
        });
        Test("独占弹幕设置：首次原生提窗失败释放守卫后允许重试", () =>
        {
            var shell = DialogShell();
            Native.FailSetWindowPos = true;
            shell.RequestDanmakuForTest();
            Assert.False(shell.DialogOpen);
            Assert.Equal(0, ContentDialog.Shows);
            Native.FailSetWindowPos = false;
            shell.RequestDanmakuForTest();
            Assert.Equal(1, ContentDialog.Shows);
            shell.CloseDialog();
            Assert.False(Native.HostTopMost);
        });
        Test("独占弹幕设置：期间主窗策略变化按新策略恢复", () =>
        {
            var shell = DialogShell();
            var lease = shell.Window!.BringDialogToFront();
            shell.Window.SetDialogPolicy(topMost: true, fullscreen: false, band: false, aside: false);
            lease.Dispose();
            Assert.True(Native.HostTopMost);
            lease = shell.Window.BringDialogToFront();
            shell.Window.SetDialogPolicy(topMost: false, fullscreen: true, band: true, aside: false);
            lease.Dispose();
            Assert.True(Native.HostTopMost);
            lease = shell.Window.BringDialogToFront();
            shell.Window.SetDialogPolicy(topMost: true, fullscreen: true, band: false, aside: true);
            lease.Dispose();
            Assert.False(Native.HostTopMost);
        });
        Test("独占弹幕设置：已开弹框被独占窗再次盖住时同按钮重新前置", () =>
        {
            var shell = DialogShell();
            shell.RequestDanmakuForTest();
            var original = ContentDialog.Latest;
            Native.HostInFront = false;
            shell.RequestDanmakuForTest();
            Assert.True(Native.HostInFront, "已打开的弹框没有重新越过独占置顶窗");
            Assert.True(ReferenceEquals(original, ContentDialog.Latest));
            Assert.Equal(1, ContentDialog.Shows);
            shell.CloseDialog();
            Assert.False(Native.HostTopMost);
        });
        Test("独占弹幕设置：重复请求提窗失败保留现有弹框与释放责任", () =>
        {
            var shell = DialogShell();
            shell.RequestDanmakuForTest();
            Native.FailSetWindowPos = true;
            shell.RequestDanmakuForTest();
            Native.FailSetWindowPos = false;
            Assert.True(shell.DialogOpen);
            Assert.Equal(1, ContentDialog.Shows);
            shell.CloseDialog();
            Assert.False(Native.HostTopMost);
            Assert.False(shell.DialogOpen);
        });
    }

    private static ShellPage DialogShell()
    {
        Native.Reset();
        Native.CompetitorTopMost = true;
        Native.HostInFront = false;
        ContentDialog.Reset();
        DanmakuPanel.Reset();
        return new ShellPage();
    }
}
