using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Momoka.Diagnostics;
using Momoka.Shell.Interop;
using Momoka.Shell.Windowing;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class IslandFocusTests
{
    private static HostWindow ReturningFromChild()
    {
        var host = new HostWindow();
        Native.Input.FocusWindow = Native.IslandInput;
        host._source.AcceptedWithoutDelivery = true;
        host.Leave();
        host.ReturnToHost();
        return host;
    }

    private static HostWindow ReturnWithProgrammaticFocus(Action<HostWindow>? during = null)
    {
        var host = ReturningFromChild();
        Native.OnSetFocus = _ =>
        {
            host._source.HasFocus = true;
            host.Target.FocusState = FocusState.Programmatic;
            during?.Invoke(host);
        };
        return host;
    }

    internal static void Register()
    {
        Test("原接键者由框架改为程序化焦点时，向同一控件还原键盘提示一次", () =>
        {
            var host = ReturnWithProgrammaticFocus();
            host.Activate(1);
            Assert.Equal(1, host.Target.Calls);
            Assert.Equal(FocusState.Keyboard, host.Target.FocusState);
            Assert.Equal("Delivered", host.IslandNativeFocusDecision);
            host.Activate(1);
            Assert.Equal(1, host.Target.Calls);
            Assert.Equal(1, Native.FocusRequests.Count);
        });
        Test("还原键盘提示被拒或同步移走焦点，不能报成功或反复尝试", () =>
        {
            foreach (var reject in new[] { true, false })
            {
                var host = ReturnWithProgrammaticFocus();
                host.Target.RejectFocus = reject;
                host.Target.WhileFocusing = () => host.Root.Focused = new Control();
                host.Activate(1);
                Assert.Equal("Undelivered", host.IslandNativeFocusDecision);
                host.Activate(1);
                Assert.Equal(1, host.Target.Calls);
                Assert.Equal(1, Native.FocusRequests.Count);
            }
        });
        foreach (var (name, alter) in new (string, Action<HostWindow>)[]
        {
            ("已经为键盘", h => h.Target.FocusState = FocusState.Keyboard),
            ("指针", h => h.Target.FocusState = FocusState.Pointer),
            ("焦点移走", h => h.Root.Focused = new Control { Parent = h._content, XamlRoot = h.Root }),
            ("激活另一个窗口", h => Native.Foreground = 3),
            ("非当前活动窗口", h => Native.Input.ActiveWindow = 3),
            ("弹层", h => h.Root.Popups.Add(new Popup())),
            ("获得光标", h => Native.Input.CaretWindow = 3),
            ("切换输入窗口", h => Native.Input.FocusWindow = h.IslandHandle),
            ("脱离原岛", h => h.Root.ContentIsland = new()),
            ("隐藏站点", h => h.Root.ContentIsland.IsSiteVisible = false),
            ("禁用中介", h => Native.DisabledWindow = Native.IslandInput),
            ("编辑框", h => h.Target.IsEditable = true),
            ("嵌套点击激活", h => h.Activate(2))
        })
            Test("归还键盘后不重设提示，" + name, () =>
            {
                var host = ReturnWithProgrammaticFocus(alter);
                host.Activate(1);
                Assert.Equal(0, host.Target.Calls);
                Assert.Equal(1, Native.FocusRequests.Count);
            });
        Test("同一内容岛的新投影不影响键盘归还，身份仍由框架编号确认", () =>
        {
            var host = ReturningFromChild();
            var island = host.Root.ContentIsland;
            host.Root.ContentIsland = new() { Id = island.Id, Controller = island.Controller };
            host.Activate(1);
            Assert.Equal(1, island.Controller!.Requests);
            Assert.Equal("Delivered", host.IslandNativeFocusDecision);
            Assert.Equal(Native.IslandInput, Native.Input.FocusWindow);
        });
        Test("原接键中介始终不可见时，只能由可见岛的控制器恢复实际键盘", () =>
        {
            var host = new HostWindow();
            Native.Input.FocusWindow = Native.HiddenWindow = Native.IslandInput;
            host._source.AcceptedWithoutDelivery = true;
            var controller = host.Root.ContentIsland.Controller!;
            host.Leave();
            host.ReturnToHost();
            host.Activate(1);
            Assert.Equal(1, controller.Requests);
            Assert.Equal(Native.IslandInput, Native.Input.FocusWindow);
            Assert.True(controller.HasFocus && host._source.HasFocus);
            Assert.Equal("Delivered", host.IslandNativeFocusDecision);
            host.Activate(1);
            Assert.Equal(1, controller.Requests);
        });
        foreach (var (name, alter) in new (string, Action<HostWindow>)[]
        {
            ("岛对象已替换", h => h.Root.ContentIsland = new()),
            ("连接断开", h => h.Root.ContentIsland.IsConnected = false),
            ("岛已关闭", h => h.Root.ContentIsland.IsClosed = true),
            ("岛被隐藏", h => h.Root.ContentIsland.IsIslandVisible = false),
            ("宿主站点被隐藏", h => h.Root.ContentIsland.IsSiteVisible = false),
            ("岛不再可用", h => h.Root.ContentIsland.IsIslandEnabled = false),
            ("宿主站点不再可用", h => h.Root.ContentIsland.IsSiteEnabled = false),
            ("控制器失效", h => h.Root.ContentIsland.Controller = null),
            ("焦点已有归属", h => h.Root.ContentIsland.Controller!.HasFocus = true)
        })
            Test("框架接键保护不越过" + name, () =>
            {
                var host = ReturningFromChild();
                var controller = host.Root.ContentIsland.Controller!;
                host._source.OnRestore = () => alter(host);
                host.Activate(1);
                Assert.Equal(0, controller.Requests);
                Assert.Equal(0, Native.FocusRequests.Count);
                Assert.Equal(host.Handle, Native.Input.FocusWindow);
            });
        Test("框架接键异常仅记错误码，后续激活不重试", () =>
        {
            var host = ReturningFromChild();
            var controller = host.Root.ContentIsland.Controller!;
            controller.Throw = true;
            host.Activate(1);
            host.Activate(1);
            Assert.Equal(1, controller.Requests);
            Assert.Equal(0, Native.FocusRequests.Count);
            Assert.Equal(host.Handle, Native.Input.FocusWindow);
            Assert.False(Log.Messages.Single().Contains("synthetic", StringComparison.Ordinal));
        });
        Test("Restore 报成功但宿主仍接键，只向原岛的实际输入子窗归还一次", () =>
        {
            var host = ReturningFromChild();
            Assert.Equal((nint)41, host.Activate(1));
            Assert.Equal(XamlSourceFocusNavigationReason.Restore, host._source.Requests.Single());
            Assert.Equal("Moved", host.IslandFocusDecision);
            Assert.Equal(Native.IslandInput, Native.FocusRequests.Single());
            Assert.Equal(Native.IslandInput, Native.Input.FocusWindow);
            Assert.True(host._source.HasFocus && ReferenceEquals(host.Root.Focused, host.Target));
            Assert.Equal(FocusState.Keyboard, host.Target.FocusState);
            Assert.True(host.Changes.SequenceEqual([false, true]));
            host.ReturnToHost();
            host._source.HasFocus = false;
            host.Activate(1);
            Assert.Equal(1, host._source.Requests.Count);
            Assert.Equal(1, Native.FocusRequests.Count);
            Assert.Equal(3, Native.Defaults);
        });
        Test("岛已接键、拒绝或抛错时不越过框架再设原生焦点", () =>
        {
            foreach (var outcome in new[] { "delivered", "declined", "failed" })
            {
                var host = ReturningFromChild();
                host._source.AcceptedWithoutDelivery = false;
                host._source.NoMove = outcome == "declined";
                host._source.Reject = outcome == "failed";
                host.Activate(1);
                Assert.Equal(1, host._source.Requests.Count);
                Assert.Equal(0, Native.FocusRequests.Count);
                Assert.Equal(outcome == "delivered" ? Native.IslandInput : host.Handle, Native.Input.FocusWindow);
                Assert.Equal(outcome == "delivered", host._source.HasFocus);
            }
        });
        Test("原生归还被拒，不改控件、不重试、不重复处理消息", () =>
        {
            var host = ReturningFromChild();
            Native.RefuseFocus = true;
            Assert.Equal((nint)41, host.Activate(1));
            Assert.Equal(Native.IslandInput, Native.FocusRequests.Single());
            Assert.Equal(host.Handle, Native.Input.FocusWindow);
            Assert.False(host._source.HasFocus);
            Assert.True(ReferenceEquals(host.Root.Focused, host.Target));
            host.Activate(1);
            Assert.Equal(1, Native.FocusRequests.Count);
            Assert.Equal(1, host._source.Requests.Count);
            Assert.Equal(3, Native.Defaults);
        });
        Test("原生调用返回旧窗口也必须核对实际接键者，焦点已换就保留新窗口", () =>
        {
            var host = ReturningFromChild();
            Native.OnSetFocus = _ => Native.Input.FocusWindow = Native.OtherChild;
            host.Activate(1);
            Assert.Equal("Moved", host.IslandFocusDecision);
            Assert.Equal("Undelivered", host.IslandNativeFocusDecision);
            Assert.Equal(Native.OtherChild, Native.Input.FocusWindow);
            Assert.Equal(Native.IslandInput, Native.FocusRequests.Single());
            host.Activate(1);
            Assert.Equal(1, Native.FocusRequests.Count);
        });
        Test("原生归还期间发生嵌套激活，外层回执失效", () =>
        {
            var host = ReturningFromChild();
            Native.OnSetFocus = _ => host.Activate(2);
            host.Activate(1);
            Assert.Equal("Pointer", host.IslandFocusDecision);
            Assert.Equal("None", host.IslandNativeFocusDecision);
            Assert.Equal(1, Native.FocusRequests.Count);
            Assert.Equal(3, Native.Defaults);
        });
        Test("原来由岛本身接键时不改投子窗，送达还须框架确认", () =>
        {
            foreach (var confirm in new[] { true, false })
            {
                var host = new HostWindow();
                host._source.AcceptedWithoutDelivery = true;
                if (!confirm) Native.OnSetFocus = null;
                host.Leave();
                Assert.Equal("Recorded", host.IslandNativeFocusDecision);
                host.ReturnToHost();
                host.Activate(1);
                Assert.Equal(host.IslandHandle, Native.FocusRequests.Single());
                Assert.Equal(host.IslandHandle, Native.Input.FocusWindow);
                Assert.Equal(confirm ? "Delivered" : "Undelivered", host.IslandNativeFocusDecision);
            }
        });
        Test("Restore 期间嵌套激活，旧请求不得接管键盘或改写新回执", () =>
        {
            var host = ReturningFromChild();
            host._source.OnRestore = () => host.Activate(2);
            host.Activate(1);
            Assert.Equal(0, Native.FocusRequests.Count);
            Assert.Equal("Pointer", host.IslandFocusDecision);
            Assert.Equal(3, Native.Defaults);
        });
        Test("Restore 期间其他原生子窗接键，必须保留给新窗口", () =>
        {
            var host = ReturningFromChild();
            host._source.OnRestore = () => Native.Input.FocusWindow = Native.OtherChild;
            host.Activate(1);
            Assert.Equal(0, Native.FocusRequests.Count);
            Assert.Equal(Native.OtherChild, Native.Input.FocusWindow);
            Assert.False(host._source.HasFocus);
        });
        foreach (var (name, alter) in new (string, Action<HostWindow>)[]
        {
            ("输入子窗属于其他线程", _ => Native.ForeignThread = Native.IslandInput),
            ("输入子窗属于其他进程", _ => Native.ForeignProcess = Native.IslandInput),
            ("输入子窗已禁用", _ => Native.DisabledWindow = Native.IslandInput),
            ("输入子窗已隐藏", _ => Native.HiddenWindow = Native.IslandInput),
            ("输入子窗脱离岛", _ => Native.Detached = Native.IslandInput),
            ("岛脱离宿主", h => Native.Detached = h.IslandHandle),
            ("原生岛隐藏", h => Native.HiddenWindow = h.IslandHandle),
            ("岛已禁用", h => Native.DisabledWindow = h.IslandHandle),
            ("宿主已禁用", h => Native.DisabledWindow = h.Handle)
        })
            Test("保存和归还时都确认窗口有效，" + name, () =>
            {
                var host = new HostWindow();
                Native.Input.FocusWindow = Native.IslandInput;
                host._source.AcceptedWithoutDelivery = true;
                alter(host);
                host.Leave();
                Native.HiddenWindow = Native.DisabledWindow = Native.ForeignThread = Native.ForeignProcess = Native.Detached = 0;
                host.ReturnToHost();
                host.Activate(1);
                Assert.Equal(0, Native.FocusRequests.Count);
                host = ReturningFromChild();
                host._source.OnRestore = () => alter(host);
                host.Activate(1);
                Assert.Equal(1, host._source.Requests.Count);
                Assert.Equal(0, Native.FocusRequests.Count);
            });
        foreach (var (name, change) in new (string, Action<HostWindow>)[]
        {
            ("不属于宿主", h => Native.Detached = h.IslandHandle),
            ("输入线程改变", _ => Native.ForeignThread = Native.IslandInput),
            ("输入进程改变", _ => Native.ForeignProcess = Native.IslandInput),
            ("输入被禁用", _ => Native.DisabledWindow = Native.IslandInput),
            ("岛不可见", h => h.Root.ContentIsland.IsIslandVisible = false),
            ("站点被禁用", h => h.Root.ContentIsland.IsSiteEnabled = false),
            ("连接断开", h => h.Root.ContentIsland.IsConnected = false)
        })
            Test("接键条件失效时不发出初次 Restore 请求，" + name, () =>
            {
                foreach (var leaving in new[] { true, false })
                {
                    var host = new HostWindow();
                    Native.Input.FocusWindow = Native.IslandInput;
                    if (leaving) change(host);
                    host.Leave();
                    Native.Detached = Native.ForeignThread = Native.ForeignProcess = Native.DisabledWindow = 0;
                    host.Root.ContentIsland.IsIslandVisible = host.Root.ContentIsland.IsSiteEnabled = host.Root.ContentIsland.IsConnected = true;
                    host.ReturnToHost();
                    if (!leaving) change(host);
                    host.Activate(1);
                    Assert.Equal(0, host._source.Requests.Count);
                    Assert.Equal(host.Handle, Native.Input.FocusWindow);
                    Assert.Equal(2, Native.Defaults);
                }
            });
        Test("切出和默认处理后的失焦原因独立记录，未移动也不重复请求", () =>
        {
            var host = new HostWindow();
            host.Leave();
            Assert.Equal("Saved", host.IslandFocusDecision);
            host.ReturnToHost();
            host._source.NoMove = true;
            host.Activate(1);
            Assert.Equal("Declined", host.IslandFocusDecision);
            Assert.Equal(1, host._source.Requests.Count);
            Assert.False(host._source.HasFocus);
            host.Activate(1);
            Assert.Equal("NoOwner", host.IslandFocusDecision);
            Assert.Equal(3, Native.Defaults);
        });
        Test("离开前岛未接键、默认处理后宿主未接键和菜单占用须分别记录", () =>
        {
            var host = new HostWindow();
            Native.Input.FocusWindow = 0;
            host.Leave();
            Assert.Equal("NotIsland", host.IslandFocusDecision);
            host = new HostWindow();
            host.Leave();
            host.Activate(1);
            Assert.Equal("NotHost", host.IslandFocusDecision);
            host = new HostWindow();
            host.Leave();
            host.ReturnToHost();
            Native.Input.MenuOwnerWindow = 4;
            host.Activate(1);
            Assert.Equal("NativeBusy", host.IslandFocusDecision);
            Assert.Equal(0, host._source.Requests.Count);
        });
        Test("键盘交给岛内输入子窗后切出，恢复时仍只归还原来的岛一次", () =>
        {
            var host = new HostWindow();
            Native.Input.FocusWindow = Native.IslandInput;
            host.Leave();
            Assert.Equal("Saved", host.IslandFocusDecision);
            Native.OnDefault = host.ReturnToHost;
            host.Activate(1);
            Assert.Equal(XamlSourceFocusNavigationReason.Restore, host._source.Requests.Single());
            Assert.Equal("Moved", host.IslandFocusDecision);
            Assert.True(host._source.HasFocus && ReferenceEquals(host.Root.Focused, host.Target));
            Assert.Equal(2, Native.Defaults);
            host.Activate(1);
            Assert.Equal(1, host._source.Requests.Count);
        });
        foreach (var (name, alter) in new (string, Action<HostWindow>)[]
        {
            ("宿主的其他子窗", _ => Native.Input.FocusWindow = Native.OtherChild),
            ("没有岛焦点", h => h._source.HasFocus = false),
            ("已切为指针", h => h.Target.FocusState = FocusState.Pointer),
            ("可编辑下拉框", h => h.Target.IsEditable = true),
            ("在输入框内", h => h.Target.Parent = new TextBox { Parent = h._content }),
            ("原生输入光标", _ => Native.Input.CaretWindow = Native.IslandInput),
            ("弹出窗口", h => h.Root.Popups.Add(new Popup())),
            ("鼠标捕获", _ => Native.Input.CaptureWindow = Native.IslandInput)
        })
            Test("岛内子窗不会越过失活前的限制，" + name, () =>
            {
                var host = new HostWindow();
                Native.Input.FocusWindow = Native.IslandInput;
                alter(host);
                host.Leave();
                host.Target.FocusState = FocusState.Keyboard;
                host.Target.IsEditable = false;
                host.Target.Parent = host._content;
                host.Root.Popups.Clear();
                Native.Input.CaretWindow = Native.Input.CaptureWindow = 0;
                host.ReturnToHost();
                host.Activate(1);
                Assert.Equal(0, host._source.Requests.Count);
            });
        Test("默认处理已经选择岛内子窗时不再发起恢复", () =>
        {
            var host = new HostWindow();
            Native.Input.FocusWindow = Native.IslandInput;
            host.Leave();
            host.ReturnToHost();
            Native.Input.FocusWindow = Native.IslandInput;
            host.Activate(1);
            Assert.Equal(0, host._source.Requests.Count);
        });
        Test("非点击激活先交给默认窗口过程，随后只将键盘归还原来的岛一次", () =>
        {
            var host = new HostWindow();
            host.Leave();
            Native.OnDefault = host.ReturnToHost;
            Assert.Equal((nint)41, host.Activate(1));
            Assert.Equal(XamlSourceFocusNavigationReason.Restore, host._source.Requests.Single());
            Assert.True(host._source.HasFocus && ReferenceEquals(host.Root.Focused, host.Target));
            Assert.Equal("Moved", host.IslandFocusDecision);
            Assert.True(host.Changes.SequenceEqual([false, true]));
            host._source.HasFocus = false;
            host.Activate(1);
            Assert.Equal(1, host._source.Requests.Count);
            Assert.Equal(3, Native.Defaults);
        });
        Test("首次激活、点击或最小化不接管键盘，也不保留上次的归还请求", () =>
        {
            foreach (var kind in new[] { 2, 0x10001, 0x10002 })
            {
                var host = new HostWindow();
                host.Activate(1);
                host.Leave();
                host.ReturnToHost();
                host.Activate(kind);
                host.Activate(1);
                Assert.Equal(0, host._source.Requests.Count);
                Assert.Equal(4, Native.Defaults);
            }
        });
        foreach (var (name, alter) in new (string, Action<HostWindow>)[]
        {
            ("指针", h => h.Target.FocusState = FocusState.Pointer),
            ("程序化", h => h.Target.FocusState = FocusState.Programmatic),
            ("已卸载", h => h.Target.IsLoaded = false),
            ("禁用", h => h.Target.IsEnabled = false),
            ("隐藏上级", h => h.Target.Parent = new UIElement { Parent = h._content, Visibility = Visibility.Collapsed }),
            ("已换根", h => h.Target.XamlRoot = new()),
            ("已离树", h => h.Target.Parent = null),
            ("焦点移走", h => h.Root.Focused = new Control { Parent = h._content, XamlRoot = h.Root }),
            ("编辑框", h => h.Target.Parent = new TextBox { Parent = h._content }),
            ("密码框", h => h.Target.Parent = new PasswordBox { Parent = h._content }),
            ("富文本", h => h.Target.Parent = new RichEditBox { Parent = h._content }),
            ("建议框", h => h.Target.Parent = new AutoSuggestBox { Parent = h._content }),
            ("数字框", h => h.Target.Parent = new NumberBox { Parent = h._content }),
            ("可编辑下拉框", h => h.Target.IsEditable = true),
            ("弹出菜单", h => h.Root.Popups.Add(new Popup())),
            ("弹窗置顶租约", h => h._dialogFrontHolds = 1),
            ("播放器", h => h.PlayerLayer = true),
            ("播放标题栏", h => h.PlaybackTitleBar = true),
            ("窗口隐藏", _ => Native.Hidden = true),
            ("窗口最小化", _ => Native.Minimized = true),
            ("已关闭", h => h.IsClosing = true),
            ("已释放", h => h._disposed = true),
            ("拖动边框", h => h._interactiveResize = true),
            ("输入不可读", _ => Native.Unavailable = true),
            ("原生子窗", _ => Native.Input.FocusWindow = 4),
            ("无焦点", _ => Native.Input.FocusWindow = 0),
            ("IME 光标", _ => Native.Input.CaretWindow = 4),
            ("鼠标捕获", _ => Native.Input.CaptureWindow = 4),
            ("菜单循环", _ => Native.Input.MenuOwnerWindow = 4),
            ("窗口移动", _ => Native.Input.MoveSizeWindow = 4),
            ("系统接管", _ => Native.Input.Flags = 1),
            ("前台已换", _ => Native.Foreground = 3),
            ("活动窗口已换", _ => Native.Input.ActiveWindow = 3),
            ("岛已接回", h => h._source.HasFocus = true),
            ("当前属于岛", h => Native.Input.FocusWindow = h.IslandHandle),
            ("岛内另一原生接键窗口", _ => Native.Input.FocusWindow = Native.IslandInput),
            ("同控件和内容一起迁往新根", h => h._content.XamlRoot = h.Target.XamlRoot = new() { Focused = h.Target }),
            ("岛对象替换", h => h._source = new() { HasFocus = false }),
            ("岛句柄替换", h => h.IslandHandle = 7),
            ("宿主句柄替换", h => { h.Handle = 8; h.ReturnToHost(); })
        })
        {
            Test("恢复前重新核对，不越过" + name, () =>
            {
                var host = new HostWindow();
                host.Leave();
                host.ReturnToHost();
                alter(host);
                var owner = host.Root.Focused;
                host.Activate(1);
                Assert.True(ReferenceEquals(owner, host.Root.Focused));
                Assert.Equal(0, host._source.Requests.Count);
                Assert.Equal(2, Native.Defaults);
            });
            Test("Restore 获准后重新核对，不越过" + name, () =>
            {
                var host = ReturningFromChild();
                var source = host._source;
                source.OnRestore = () => alter(host);
                host.Activate(1);
                Assert.Equal(1, source.Requests.Count);
                Assert.Equal(0, Native.FocusRequests.Count);
                Assert.Equal(2, Native.Defaults);
            });
        }
        foreach (var (name, alter) in new (string, Action<HostWindow>)[]
        {
            ("键盘原来在宿主", h => Native.Input.FocusWindow = h.Handle),
            ("原生编辑器", _ => Native.Input.FocusWindow = 4),
            ("无岛焦点", h => h._source.HasFocus = false),
            ("指针获得焦点", h => h.Target.FocusState = FocusState.Pointer),
            ("有活动弹层", h => h.Root.Popups.Add(new Popup()))
        })
            Test("失活时拒绝保存" + name, () =>
            {
                var host = new HostWindow();
                alter(host);
                host.Leave();
                host.Target.FocusState = FocusState.Keyboard;
                host.Root.Popups.Clear();
                host.ReturnToHost();
                host.Activate(1);
                Assert.Equal(0, host._source.Requests.Count);
            });
        Test("嵌套激活取消旧请求，焦点恢复失败不重复调用默认处理或重试", () =>
        {
            var host = new HostWindow();
            host.Leave();
            host.ReturnToHost();
            Native.OnDefault = () => { Native.OnDefault = null; host.Activate(2); };
            host.Activate(1);
            Assert.Equal(0, host._source.Requests.Count);
            Assert.Equal(3, Native.Defaults);
            host = new HostWindow();
            host.Leave();
            host.ReturnToHost();
            host._source.Reject = true;
            Assert.Equal((nint)41, host.Activate(1));
            host.Activate(1);
            Assert.Equal(1, host._source.Requests.Count);
            Assert.Equal(3, Native.Defaults);
            Assert.False(Log.Messages.Single().Contains("synthetic", StringComparison.Ordinal));
        });
    }
}
