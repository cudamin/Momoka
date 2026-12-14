using Momoka.Mpv;
using Momoka.Playback;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class HdrDisplayLeaseTests
{
    public static void Register()
    {
        Test("HDR 接管：同屏连播移交，旧停止失效，转 SDR 后只恢复一次", () =>
        {
            var system = new Displays();
            Assert.Equal(HdrLeaseStatus.Active, system.Play());
            Assert.Equal(HdrLeaseStatus.Active, system.Play(generation: 2));
            Assert.Equal(2L, system.Lease.OwnerGeneration);
            Assert.Equal(HdrLeaseStatus.Stale, system.Stop(1));
            Assert.Equal(HdrLeaseStatus.Stale, system.Play(generation: 1));
            Assert.Equal("A+", system.Actions);
            Assert.Equal(HdrLeaseStatus.None, system.Play(generation: 3, requested: false));
            system.Stop(3);
            Assert.Equal("A+ A-", system.Actions);
            Assert.Equal(false, system.A.Enabled);
        });

        Test("HDR 接管：原屏先恢复，新屏独立核对，回到原屏可再次授权开启", () =>
        {
            var system = new Displays();
            system.Play();
            system.Play("B");
            system.Play("A");
            system.Stop();
            Assert.Equal("A+ A- B+ B- A+ A-", system.Actions);
        });

        Test("HDR 接管：原本开启与接管后手动关闭均优先，移屏再回也不抢回", () =>
        {
            foreach (var initiallyOn in new[] { true, false })
            {
                var system = new Displays();
                system.A = system.A with { Enabled = initiallyOn };
                system.Play();
                if (initiallyOn) Assert.Null(system.Lease.OwnerGeneration);
                system.A = system.A with { Enabled = false };
                Assert.Equal(HdrLeaseStatus.Manual, system.Play());
                Assert.Null(system.Lease.OwnerGeneration);
                system.Play("B", requested: false);
                Assert.Equal(HdrLeaseStatus.Manual, system.Play());
                system.Stop();
                Assert.Equal(initiallyOn ? "" : "A+", system.Actions);
            }
        });

        Test("HDR 接管：系统保留开启偏好但输出暂停时，不能当作已恢复或反向改写", () =>
        {
            var system = new Displays();
            Assert.Equal(HdrLeaseStatus.Active, system.Play());
            system.A = system.A with { Enabled = false, CanSwitch = false, UserEnabledButInactive = true };
            Assert.Equal(HdrLeaseStatus.Unconfirmed, system.Stop());
            Assert.Null(system.Lease.OwnerGeneration);
            system.Stop();
            Assert.Equal("A+", system.Actions);

            var duringRestore = new Displays();
            duringRestore.Play();
            duringRestore.OnSet = () => duringRestore.A = duringRestore.A with { CanSwitch = false, UserEnabledButInactive = true };
            Assert.Equal(HdrLeaseStatus.RestoreFailed, duringRestore.Stop());
            duringRestore.Stop();
            Assert.Equal("A+ A-", duringRestore.Actions);
        });

        Test("HDR 接管：授权与当前文件在执行时复核，撤销只允许清理原屏", () =>
        {
            foreach (var cancel in new[] { true, false })
            {
                var system = new Displays();
                system.OnRead = () => { if (cancel) system.Current = false; else system.Allowed = false; };
                system.Play();
                Assert.Equal("", system.Actions);
            }
            var revoked = new Displays();
            revoked.Play();
            revoked.Allowed = false;
            revoked.Play();
            revoked.Play("B");
            revoked.Stop();
            Assert.Equal("A+ A-", revoked.Actions);
        });

        Test("HDR 接管：执行系统写入前最后一次核对拒绝过期的开启和恢复", () =>
        {
            foreach (var revoke in new[] { true, false })
            {
                var system = new Displays();
                system.BeforeWrite = () => { if (revoke) system.Allowed = false; else system.Current = false; };
                system.Play();
                Assert.Equal("", system.Actions);
            }
            var handoff = new Displays();
            handoff.Play();
            handoff.BeforeWrite = () => handoff.Current = false;
            Assert.Equal(HdrLeaseStatus.Stale, handoff.Stop());
            Assert.Equal("A+", handoff.Actions);
            handoff.Current = true;
            handoff.BeforeWrite = null;
            handoff.Play(generation: 2);
            handoff.Stop(2);
            Assert.Equal("A+ A-", handoff.Actions);
        });

        Test("HDR 接管：写入中撤销或取消，确认过的责任仅供清理或移交", () =>
        {
            var revoked = new Displays();
            revoked.OnSet = () => revoked.Allowed = false;
            revoked.Play();
            revoked.Stop();
            Assert.Equal("A+ A-", revoked.Actions);

            var replay = new Displays();
            replay.OnSet = () => replay.Current = false;
            Assert.Equal(HdrLeaseStatus.Stale, replay.Play());
            replay.Current = true;
            replay.OnSet = null;
            Assert.Equal(HdrLeaseStatus.Active, replay.Play(generation: 2));
            replay.Stop(1);
            Assert.Equal("A+", replay.Actions);
            replay.Stop(2);
            Assert.Equal("A+ A-", replay.Actions);
        });

        Test("HDR 接管：原屏身份、能力和原始状态均按写前新读数复核", () =>
        {
            var screen = new Displays().A;
            foreach (var actual in new[] { new HdrDisplay(), screen with { Id = "B" },
                screen with { CanSwitch = false }, screen with { Supported = false },
                screen with { Enabled = null }, screen with { WideColorOnly = true },
                screen with { Suspended = true }, screen with { Enabled = true } })
            {
                var system = new Displays { A = actual };
                system.Play(snapshot: screen);
                system.Stop();
                Assert.Equal("", system.Actions);
            }
        });

        Test("HDR 接管：拒绝、回执遗漏与读回不符均不重试也不反向写入", () =>
        {
            foreach (var failure in new[] { "denied", "timeout", "mismatch" })
            {
                var system = new Displays { Failure = failure };
                var status = system.Play();
                Assert.Equal(failure == "denied" ? HdrLeaseStatus.Denied : HdrLeaseStatus.Unconfirmed, status);
                system.Failure = null;
                system.Play();
                system.Stop();
                Assert.Null(system.Lease.OwnerGeneration);
                Assert.Equal("A+", system.Actions);
            }
        });

        Test("HDR 接管：恢复时拔屏、改屏或失败，停止和退出均不重复恢复", () =>
        {
            foreach (var failure in new[] { "removed", "changed", "denied", "timeout", "mismatch" })
            {
                var system = new Displays();
                system.Play();
                system.Failure = failure;
                if (failure == "removed") system.A = new();
                if (failure == "changed") system.A = system.A with { Id = "B" };
                var status = system.Stop();
                Assert.True(status is HdrLeaseStatus.Unconfirmed or HdrLeaseStatus.RestoreFailed);
                Assert.Null(system.Lease.OwnerGeneration);
                system.Stop();
                Assert.Equal(failure is "removed" or "changed" ? "A+" : "A+ A-", system.Actions);
            }
        });

        Test("HDR 接管：系统准备阶段超时后迟到的执行点不再允许写入", () =>
        {
            using var resume = new ManualResetEventSlim();
            using var checkedPermission = new ManualResetEventSlim();
            var system = new Displays(TimeSpan.FromMilliseconds(350));
            system.BeforeWrite = () => resume.Wait(TimeSpan.FromSeconds(5));
            system.AfterCheck = () => checkedPermission.Set();
            try { Assert.Equal(HdrLeaseStatus.Unconfirmed, system.Play()); }
            finally { resume.Set(); }
            Assert.True(checkedPermission.Wait(TimeSpan.FromSeconds(2)));
            Assert.False(system.WriteAllowed);
            Assert.Equal("", system.Actions);
        });

        Test("HDR 接管：超时后不重发，不与仍在系统调用中的旧写入并发，迟到成功不接管", () =>
        {
            using var resume = new ManualResetEventSlim();
            using var finished = new ManualResetEventSlim();
            var system = new Displays(TimeSpan.FromMilliseconds(350));
            system.OnSet = () => { resume.Wait(TimeSpan.FromSeconds(5)); finished.Set(); };
            try
            {
                Assert.Equal(HdrLeaseStatus.Unconfirmed, system.Play());
                Assert.False(finished.IsSet);
                Assert.Equal(HdrLeaseStatus.Unconfirmed, system.Play("B", generation: 2));
                Assert.Equal("A+", system.Actions);
            }
            finally { resume.Set(); }
            Assert.True(finished.Wait(TimeSpan.FromSeconds(2)));
            Assert.Null(system.Lease.OwnerGeneration);
            system.Stop(2);
            Assert.Equal("A+", system.Actions);
        });
    }

    private sealed class Displays : IHdrDisplayControl
    {
        internal Displays(TimeSpan? timeout = null) => Lease = new(this, timeout);
        internal HdrDisplayLease Lease { get; }
        internal HdrDisplay A { get; set; } = new("A", 1, true, false, true);
        private HdrDisplay B { get; set; } = new("B", 2, true, false, true);
        internal bool Current { get; set; } = true;
        internal bool Allowed { get; set; } = true;
        internal string? Failure { get; set; }
        internal Action? OnRead { get; set; }
        internal Action? BeforeWrite { get; set; }
        internal Action? AfterCheck { get; set; }
        internal bool WriteAllowed { get; private set; }
        internal Action? OnSet { get; set; }
        private readonly List<string> _actions = [];
        internal string Actions => string.Join(' ', _actions);

        internal HdrLeaseStatus Play(string id = "A", long generation = 1, bool requested = true,
            HdrDisplay? snapshot = null) => Lease.UpdateAsync(generation, snapshot ?? (id == "A" ? A : B),
                requested, () => Current, () => Allowed).GetAwaiter().GetResult().Status;

        internal HdrLeaseStatus Stop(long generation = 1) =>
            Lease.ReleaseAsync(generation, () => Current).GetAwaiter().GetResult().Status;

        public HdrDisplay Read(string id)
        {
            OnRead?.Invoke();
            return id == "A" ? A : B;
        }

        public bool SetEnabled(string id, bool enabled, Func<bool> stillAllowed)
        {
            BeforeWrite?.Invoke();
            WriteAllowed = stillAllowed();
            AfterCheck?.Invoke();
            return WriteAllowed && SetEnabled(id, enabled);
        }

        public bool SetEnabled(string id, bool enabled)
        {
            _actions.Add(id + (enabled ? "+" : "-"));
            if (Failure == "denied") return false;
            if (Failure == "mismatch") return true;
            if (id == "A") A = A with { Enabled = enabled };
            else B = B with { Enabled = enabled };
            OnSet?.Invoke();
            if (Failure == "timeout") throw new TimeoutException();
            return true;
        }
    }
}
