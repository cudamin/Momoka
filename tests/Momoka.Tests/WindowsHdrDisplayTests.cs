using System.Runtime.InteropServices;
using Momoka.Mpv;
using Momoka.Shell.Platform;
using static Momoka.Shell.Platform.WindowsHdrDisplay;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class WindowsHdrDisplayTests
{
    private static readonly Route Left = new(new(7, -2), 1, 10, "screen1", "left", 1, new(-1920, 0, 0, 1080));
    private static readonly Route Right = new(new(7, -2), 2, 11, "screen2", "right", 2, new(0, 0, 1080, 1920));
    private static readonly Color HdrOff = new(0x51, 10, 0);
    private static readonly Color HdrOn = new(0x73, 10, 2);
    private static readonly Output Pq = new(12, 10, 644);
    private static readonly Output Sdr = new(0, 10, 270);

    public static void Register()
    {
        Test("Windows HDR：x64 显示路径、色彩请求与 DXGI 输出布局符合 Windows SDK", () =>
        {
            Assert.Equal(8, Marshal.SizeOf<Luid>());
            Assert.Equal(16, Marshal.SizeOf<Rect>());
            Assert.Equal(104, Marshal.SizeOf<DisplayApi.MonitorInfo>());
            Assert.Equal(72, Marshal.SizeOf<DisplayApi.PathInfo>());
            Assert.Equal(20, Marshal.OffsetOf<DisplayApi.PathInfo>(nameof(DisplayApi.PathInfo.TargetAdapter)).ToInt32());
            Assert.Equal(60, Marshal.OffsetOf<DisplayApi.PathInfo>(nameof(DisplayApi.PathInfo.Available)).ToInt32());
            Assert.Equal(64, Marshal.SizeOf<DisplayApi.ModeInfo>());
            Assert.Equal(28, Marshal.OffsetOf<DisplayApi.ModeInfo>(nameof(DisplayApi.ModeInfo.X)).ToInt32());
            Assert.Equal(20, Marshal.SizeOf<DisplayApi.Header>());
            Assert.Equal(84, Marshal.SizeOf<DisplayApi.SourceName>());
            Assert.Equal(420, Marshal.SizeOf<DisplayApi.TargetName>());
            Assert.Equal(164, Marshal.OffsetOf<DisplayApi.TargetName>(nameof(DisplayApi.TargetName.Path)).ToInt32());
            Assert.Equal(32, Marshal.SizeOf<DisplayApi.ColorInfo>());
            Assert.Equal(36, Marshal.SizeOf<DisplayApi.ColorInfo2>());
            Assert.Equal(24, Marshal.SizeOf<DisplayApi.ValueInfo>());
            Assert.Equal(152, Marshal.SizeOf<DisplayApi.OutputDesc>());
            Assert.Equal(100, Marshal.OffsetOf<DisplayApi.OutputDesc>(nameof(DisplayApi.OutputDesc.ColorSpace)).ToInt32());
            Assert.Equal(140, Marshal.OffsetOf<DisplayApi.OutputDesc>(nameof(DisplayApi.OutputDesc.MaxLuminance)).ToInt32());
        });

        Test("Windows HDR：负坐标、竖屏、视频裁剪和跨屏平局只认最大面积与原屏", () =>
        {
            var api = new Displays { Client = new(-600, 200, 600, 800) };
            var service = new WindowsHdrDisplay(api);
            Assert.Equal(Left.Id, service.FromWindow(1, Left.Id).Id);
            Assert.Equal(Right.Id, service.FromWindow(1, Right.Id).Id);
            Assert.Equal(new HdrDisplay(), service.FromWindow(1, ""));
            Assert.Equal(new HdrDisplay(), service.FromWindow(1, "unplugged"));
            Assert.Equal(Right.Id, service.FromWindow(1, Left.Id, (-100, 100, 1000, 900)).Id);
            Assert.Equal(Left.Id, service.FromWindow(1, Right.Id, (-800, 100, 100, 900)).Id);
            Assert.Equal(new HdrDisplay(), service.FromWindow(1, Right.Id, (601, 100, 800, 900)));
            api.Client = new(-600, 1000, 200, 1600);
            Assert.Equal(Right.Id, service.FromWindow(1, Left.Id).Id);
            api.Paths = [Left, Right with { Id = "" }];
            Assert.Equal(new HdrDisplay(), service.FromWindow(1, Left.Id), "不能改选只有一角的可读屏");
            Assert.Equal(0, api.Writes.Count);
        });

        Test("Windows HDR：最小化、离屏、无效窗口或查询中移动时丢弃旧读数", () =>
        {
            var api = new Displays { Minimized = true };
            var service = new WindowsHdrDisplay(api);
            Assert.Equal(new HdrDisplay(Suspended: true), service.FromWindow(1, Left.Id));
            Assert.Equal(new HdrDisplay(), service.FromWindow(0, Left.Id));
            api.Minimized = false;
            api.Client = new(1100, 0, 1800, 200);
            Assert.Equal(new HdrDisplay(), service.FromWindow(1, Left.Id));
            api.Client = Left.Bounds;
            api.OnOutput = () => api.Client = Right.Bounds;
            Assert.Equal(new HdrDisplay(), service.FromWindow(1, Left.Id));
            api.OnOutput = () => api.Minimized = true;
            Assert.True(service.FromWindow(1, Right.Id).Suspended);
        });

        Test("Windows HDR：相同显示器号和端口不能代替物理身份，复制屏不允许接管", () =>
        {
            var adapter = new Luid(11, -1);
            string id = Route.Identity(adapter, 2, "ExampleDevice");
            Assert.DoesNotContain("ExampleDevice", id);
            Assert.Equal(id, Route.Identity(adapter, 2, "exampledevice"));
            Assert.False(id == Route.Identity(adapter, 2, "replacement"));
            Assert.False(id == Route.Identity(adapter, 3, "ExampleDevice"));
            Assert.False(id == Route.Identity(new(11, 0), 2, "ExampleDevice"));
            Assert.Equal("", Route.Identity(adapter, 2, ""));
            foreach (var duplicate in new[] { Right with { Id = Left.Id }, Right with { Gdi = Left.Gdi },
                Right with { Source = Left.Source }, Right with { Target = Left.Target }, Right with { Bounds = Left.Bounds } })
            {
                var api = new Displays { Paths = [Left, duplicate] };
                var service = new WindowsHdrDisplay(api);
                Assert.Equal(new HdrDisplay(), service.Read(Left.Id));
                Assert.Equal(new HdrDisplay(), service.FromWindow(1, Left.Id));
                Assert.False(service.SetEnabled(Left.Id, true));
                Assert.Equal(0, api.Writes.Count);
            }
        });

        Test("Windows HDR：区分 10 位 SDR、仅广色域、HDR 已关闭、策略限制和实际 HDR", () =>
        {
            var api = new Displays { State = new(0, 10, 0) };
            var service = new WindowsHdrDisplay(api);
            Assert.Equal(new HdrDisplay("left", 1, false, false, Bits: 10), service.Read(Left.Id));
            api.State = new(0xc3, 10, 1);
            Assert.Equal(new HdrDisplay("left", 1, false, false, Bits: 10, WideColorOnly: true), service.Read(Left.Id));
            Assert.False(service.SetEnabled(Left.Id, true));
            api.State = HdrOff;
            Assert.Equal(new HdrDisplay("left", 1, true, false, true, Bits: 10), service.Read(Left.Id));
            api.State = new(0x59, 10, 0);
            Assert.Equal(new HdrDisplay("left", 1, true, false, false, Bits: 10), service.Read(Left.Id));
            Assert.False(service.SetEnabled(Left.Id, true));
            api.State = HdrOn;
            api.Wire = Pq;
            Assert.Equal(new HdrDisplay("left", 1, true, true, true, 644, 160, 10), service.Read(Left.Id));
            Assert.Equal(0, api.Writes.Count);
        });

        Test("Windows HDR：已选择 HDR 但仍输出 SDR 时保留屏幕能力和位深，禁止接管", () =>
        {
            foreach (var color in new Color[] { new(0x71, 10, 0), new(0x79, 10, 0), new(0x73, 10, 1) })
            {
                var api = new Displays { State = color, Wire = Sdr };
                var service = new WindowsHdrDisplay(api);
                var screen = service.Read(Left.Id);
                Assert.Equal(Left.Id, screen.Id);
                Assert.Equal(1, screen.Number);
                Assert.Equal(true, screen.Supported);
                Assert.Equal(false, screen.Enabled);
                Assert.True(screen.UserEnabledButInactive);
                Assert.Equal(10, screen.Bits);
                Assert.False(screen.CanSwitch);
                Assert.Null(screen.PeakNits);
                Assert.Null(screen.WhiteNits);
                Assert.False(service.SetEnabled(Left.Id, true));
                Assert.False(service.SetEnabled(Left.Id, false));
                Assert.Equal(0, api.Writes.Count);
            }
        });

        Test("Windows HDR：查询失败、色彩状态冲突或未获偏好确认的活动 HDR 禁止写入", () =>
        {
            (Color? State, Output? Wire)[] invalid =
            [
                (null, Sdr), (HdrOff, null), (HdrOn, Sdr), (HdrOff, Pq), (HdrOff, new(1, 10, 0)),
                (HdrOff, new(0, 8, 270)), (new(0x71, 10, 0), Pq), (new(0x53, 10, 2), Pq),
                (new(0x61, 10, 0), Sdr), (new(0x73, 10, 0), Sdr),
                (new(0x03, 10, 1), Sdr), (new(0x10, 10, 0), Sdr), (new(0x51, 10, 3), Sdr)
            ];
            foreach (var (state, wire) in invalid)
            {
                var api = new Displays { State = state, Wire = wire };
                var service = new WindowsHdrDisplay(api);
                Assert.Equal(new HdrDisplay(), service.Read(Left.Id));
                Assert.False(service.SetEnabled(Left.Id, true));
                Assert.False(service.SetEnabled(Left.Id, false));
                Assert.Equal(0, api.Writes.Count);
            }
        });

        Test("Windows HDR：峰值与 SDR 白独立校验，未知位深不猜测", () =>
        {
            var api = new Displays { State = HdrOn with { Bits = 0 }, Wire = new(12, 0, float.NaN), White = 1250 };
            var service = new WindowsHdrDisplay(api);
            Assert.Equal(new HdrDisplay("left", 1, true, true, true, null, 100), service.Read(Left.Id));
            api.Wire = Pq;
            api.White = uint.MaxValue;
            Assert.Equal(new HdrDisplay("left", 1, true, true, true, 644, null, 10), service.Read(Left.Id));
            api.White = null;
            api.Wire = Pq with { PeakNits = float.PositiveInfinity };
            Assert.Null(service.Read(Left.Id).PeakNits);
            Assert.Null(service.Read(Left.Id).WhiteNits);
        });

        Test("Windows HDR：旧系统仅凭明确证据报告 HDR，所有状态仅可读", () =>
        {
            var api = new Displays { State = new(1, 10, null, true) };
            var service = new WindowsHdrDisplay(api);
            Assert.Equal(new HdrDisplay("left", 1, true, false, Bits: 10), service.Read(Left.Id));
            Assert.False(service.SetEnabled(Left.Id, true));
            api.State = new(1, 10, null);
            Assert.Null(service.Read(Left.Id).Supported, "22H2 起仅有高级颜色支持，可能只是广色域");
            api.State = new(7, 10, null);
            Assert.True(service.Read(Left.Id).WideColorOnly);
            api.Wire = Pq;
            Assert.Equal(new HdrDisplay(), service.Read(Left.Id));
            api.State = new(3, 10, null);
            Assert.Equal(new HdrDisplay("left", 1, true, true, false, 644, 160, 10), service.Read(Left.Id));
            Assert.False(service.SetEnabled(Left.Id, false));
            api.State = new(11, 10, null);
            Assert.Equal(new HdrDisplay(), service.Read(Left.Id));
            Assert.Equal(0, api.Writes.Count);
        });

        Test("Windows HDR：模拟开启与恢复只写目标屏一次，系统拒绝后不重发", () =>
        {
            var api = new Displays { Client = Right.Bounds };
            var service = new WindowsHdrDisplay(api);
            var display = service.FromWindow(1, "");
            Assert.Equal(2, display.Number);
            Assert.False(service.SetEnabled(display.Id, false));
            Assert.True(service.SetEnabled(display.Id, true));
            Assert.Equal((Right.Target, true), api.Writes.Single());
            api.State = HdrOn;
            api.Wire = Pq;
            Assert.False(service.SetEnabled(display.Id, true));
            api.Accept = false;
            Assert.False(service.SetEnabled(display.Id, false));
            Assert.Equal(2, api.Writes.Count);
            Assert.Equal((Right.Target, false), api.Writes.Last());
        });

        Test("Windows HDR：执行中更换屏幕、手动开启或策略变化时停止写入", () =>
        {
            var api = new Displays();
            var service = new WindowsHdrDisplay(api);
            api.OnOutput = () => api.Paths = [Left with { Id = "replacement" }, Right];
            Assert.Equal(new HdrDisplay(), service.FromWindow(1, Left.Id));
            api.Paths = [Left, Right];
            Assert.False(service.SetEnabled(Left.Id, true));
            Assert.Equal(new HdrDisplay(), service.Read(Left.Id));
            api.Paths = [Left, Right];
            api.OnOutput = null;
            api.OnColor = () => api.State = HdrOn;
            Assert.False(service.SetEnabled(Left.Id, true));
            api.State = HdrOff;
            api.OnColor = () => api.State = HdrOff with { Flags = 0x59 };
            Assert.False(service.SetEnabled(Left.Id, true));
            Assert.Equal(0, api.Writes.Count);
        });

        Test("Windows HDR：驱动查询期间撤销授权或播放已过期时不向 Windows 发送请求", () =>
        {
            var api = new Displays();
            using var deadline = new CancellationTokenSource();
            var calls = 0;
            api.OnColor = () => { if (++calls == 2) deadline.Cancel(); };
            var service = new WindowsHdrDisplay(api);
            Assert.False(service.SetEnabled(Left.Id, true, () => !deadline.IsCancellationRequested));
            Assert.True(deadline.IsCancellationRequested);
            api.OnColor = null;
            api.State = HdrOn;
            api.Wire = Pq;
            Assert.False(service.SetEnabled(Right.Id, false, () => false));
            Assert.Equal(0, api.Writes.Count);
        });
    }

    private sealed class Displays : IDisplayApi
    {
        internal Rect Client = Left.Bounds;
        internal bool Minimized;
        internal Route[] Paths = [Left, Right];
        internal Color? State = HdrOff;
        internal Output? Wire = Sdr;
        internal uint? White = 2000;
        internal bool Accept = true;
        internal readonly List<(uint Target, bool Enabled)> Writes = [];
        internal Action? OnOutput, OnColor;

        public (Rect Client, bool Minimized) Window(nint hwnd) => (Client, Minimized);
        public Route[] ActivePaths() => Paths;
        public uint? ReadWhite(Route route) => White;

        public Output? ReadOutput(Route route)
        {
            OnOutput?.Invoke();
            return Wire;
        }

        public Color? ReadColor(Route route)
        {
            var state = State;
            OnColor?.Invoke();
            return state;
        }

        public bool SetHdr(Route route, bool enabled)
        {
            Writes.Add((route.Target, enabled));
            return Accept;
        }
    }
}
