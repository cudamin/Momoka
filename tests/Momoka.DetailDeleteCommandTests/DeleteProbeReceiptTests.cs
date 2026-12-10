using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests
{
    internal static class DeleteProbeReceiptTests
    {
        internal static void Register()
        {
            Test("删除实窗探针保留失败与移除回执及写入次数断言", () =>
            {
                var source = File.ReadAllText(Path.Combine(Program.Runtime.Root, "src", "Momoka.Shell", "ShellNavigationProbe.Favorites.cs"));
                Assert.Contains("if (severity == InfoBarSeverity.Error) receipt.TrySetResult(false);", source);
                Assert.Contains("page.RemovalCallback()(removedCard);\n                        receipt.TrySetResult(true);", source);
                Assert.Contains("Require(writes == 1 && reads == count", source);
                Assert.Contains("Require(Math.Abs(scroll.VerticalOffset - offset) <= 1", source);
            });
            foreach (var success in new[] { false, true })
                Test("删除实窗探针等关闭后仍等实际回执 " + success, () =>
                {
                    using var context = new FixtureContext();
                    var fixture = new DeleteProbeReceiptFixture();
                    fixture.Button.OnInvoke = () => { };
                    var operation = fixture.RunAsync(confirm: true, failDelete: !success);
                    Assert.False(operation.IsCompleted);
                    fixture.Dialog.CompleteClose();
                    context.Drain();
                    Assert.False(operation.IsCompleted, "关闭动画完成不能替代请求回执");
                    fixture.Receipt.SetResult(success);
                    context.Await(operation);
                    Assert.Equal(0, fixture.Dialog.CloseSubscribers);
                    Assert.Null(fixture.Actions.CaptureNotify);
                });
            Test("删除实窗探针取消等关闭且没有写入回执", () =>
            {
                using var context = new FixtureContext();
                var fixture = new DeleteProbeReceiptFixture();
                fixture.Button.OnInvoke = () => { };
                var operation = fixture.RunAsync(confirm: false, failDelete: false);
                Assert.False(operation.IsCompleted);
                fixture.Dialog.CompleteClose();
                context.Await(operation);
                Assert.False(fixture.Receipt.Task.IsCompleted);
                Assert.Equal(0, fixture.Dialog.CloseSubscribers);
            });
            Test("删除实窗探针拒绝错序成功回执并释放通知", () =>
            {
                using var context = new FixtureContext();
                var fixture = new DeleteProbeReceiptFixture();
                fixture.Button.OnInvoke = () =>
                {
                    fixture.Dialog.CompleteClose();
                    fixture.Receipt.TrySetResult(true);
                };
                var operation = fixture.RunAsync(confirm: true, failDelete: true);
                Assert.Throws<InvalidOperationException>(() => context.Await(operation));
                Assert.Equal(0, fixture.Dialog.CloseSubscribers);
                Assert.Null(fixture.Actions.CaptureNotify);
            });
        }
    }
}

namespace Momoka.Shell.Views
{
    internal sealed partial class DeleteProbeReceiptFixture
    {
        internal ContentDialog Dialog { get; } = new();
        internal FixtureButton Button { get; } = new();
        internal FixtureActions Actions { get; } = new();
        internal TaskCompletionSource<bool> Receipt { get; } = Pending<bool>();
        private static TaskCompletionSource<T> Pending<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        internal sealed class FixtureButton { internal Action OnInvoke { get; set; } = () => { }; }
        internal sealed class FixtureActions { internal Action<string, InfoBarSeverity>? CaptureNotify { get; set; } = (_, _) => { }; }
    }
}
