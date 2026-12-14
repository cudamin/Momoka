using System.Collections.Concurrent;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Mpv;
using Momoka.Playback;
using Momoka.Shell.Localization;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class HdrPlaybackTests
{
    private static readonly HdrDisplay Enabled = new("anonymous-marker", 1, true, true, true, 850, 180, 10);

    public static void Register()
    {
        Test("HDR 授权：新装关闭，备份及导入只恢复普通画面偏好", () =>
        {
            var settings = new AppSettings();
            Assert.Equal("tonemap", settings.Video.HdrMode);
            Assert.False(settings.Video.TemporaryWindowsHdr);
            settings.Video.HdrMode = "passthrough";
            settings.Video.TemporaryWindowsHdr = true;
            var backup = SettingsPreferences.ToBackupDocument(settings);
            Assert.False(backup.Video.TemporaryWindowsHdr);
            Assert.True(settings.Video.TemporaryWindowsHdr);
            backup.Video.TemporaryWindowsHdr = true;
            SettingsPreferences.Apply(settings, backup);
            Assert.False(settings.Video.TemporaryWindowsHdr);
            Assert.Equal("passthrough", settings.Video.HdrMode);
        });
        Test("HDR 目标：仅 PQ 与 BT.2020 同时成立才确认，未知、位深、色域均不作数", () =>
        {
            Assert.Equal(HdrTarget.Unknown, HdrOutput.ReadTarget("pq", null));
            Assert.Equal(HdrTarget.Unknown, HdrOutput.ReadTarget("gamma2.2", "bt.2020"));
            Assert.Equal(HdrTarget.Unknown, HdrOutput.ReadTarget("linear", "bt.709"));
            Assert.Equal(HdrTarget.Pq, HdrOutput.ReadTarget("pq", "bt.2020"));
            var prefs = new HdrPreferences("passthrough", true, true, null, null);
            foreach (var (screen, reason) in new[]
            {
                (new HdrDisplay(Bits: 10), HdrReason.UnknownDisplay),
                (Enabled with { Supported = false }, HdrReason.UnknownDisplay),
                (Enabled with { Supported = false, Enabled = false }, HdrReason.Unsupported),
                (Enabled with { Supported = false, Enabled = false, WideColorOnly = true }, HdrReason.WideColor),
                (Enabled with { Enabled = false, CanSwitch = false }, HdrReason.SwitchUnavailable),
                (Enabled with { Enabled = null }, HdrReason.UnknownDisplay)
            })
            {
                var decision = HdrOutput.Decide(prefs, VideoRange.Pq, screen);
                Assert.Equal(HdrTarget.Sdr, decision.Target);
                Assert.Equal(reason, decision.Reason);
                Assert.False(decision.UseIcc);
            }
            Assert.Equal(HdrReason.PathUnavailable, HdrOutput.Decide(prefs, VideoRange.Pq, Enabled, false).Reason);
            Assert.Equal(HdrReason.WindowsOff, HdrOutput.Decide(prefs, VideoRange.Hdr, Enabled with { Enabled = false }).Reason);
            Assert.Equal(HdrReason.NoVideo, HdrOutput.Decide(prefs, VideoRange.NoVideo, Enabled).Reason);
            Assert.Equal(null, HdrOutput.Decide(prefs, VideoRange.Hlg, Enabled with { PeakNits = double.NaN }).PeakNits);
        });
        Test("HDR 快捷键：受管输出走当前影片的菜单决策，ICC 和传输特性不能绕过回退", () =>
        {
            foreach (var (key, action) in new[] { ("hdr-output", "hdr-passthrough"), ("hdr-sdr", "hdr-tonemap") })
            {
                var managed = AdditionalShortcuts.Plan(key, managesHdr: true)!;
                Assert.Equal(action, managed.HostAction);
                Assert.Equal(0, managed.Commands.Count);
                Assert.True(AdditionalShortcuts.Plan(key)!.Commands.Count > 0);
            }
            Assert.Null(AdditionalShortcuts.Plan("hdr-trc", managesHdr: true));
            Assert.Null(AdditionalShortcuts.Plan("video-icc", managesHdr: true));
            Assert.True(AdditionalShortcuts.Plan("video-icc", managesHdr: true, sdrTrack: true)!.Commands.Count == 1);
        });
        foreach (var kind in new[] { MediaServerKind.Emby, MediaServerKind.Jellyfin, MediaServerKind.FnNas, MediaServerKind.Plex })
        {
            Case($"HDR 播放：{kind} 所选版本按解码 PQ、HLG、误标两方向纠正，不接管屏幕", async () =>
            {
                foreach (var (id, gamma, expected) in new[]
                {
                    ("2", "pq", VideoRange.Pq), ("3", "hlg", VideoRange.Hlg),
                    ("1", "pq", VideoRange.Pq), ("2", "bt.1886", VideoRange.Sdr)
                })
                {
                    var (item, connection) = HdrSourceTests.Movie(kind);
                    using var identity = new AnonymousScopeFixture(connection,
                        new ServerProfile { Id = "hdr", ServerKind = kind }, new AccountProfile { Id = "anonymous" });
                    using var run = new Flow();
                    run.Fixture.Settings.Playback.ReportProgressToServer = false;
                    run.Props["video-params/gamma"] = gamma;
                    var ticket = new PlaybackTicket { Item = item, Source = item.MediaSources.Single(version => version.Id == id) };
                    var playing = run.Service.PlayAsync(ticket, identity.Scope, default);
                    var info = await run.Until(i => i.Source == expected);
                    var launch = run.Fixture.Backend.Starts.Single();
                    Assert.Equal(id, launch.MediaSourceId);
                    Assert.Equal(id == "1" ? "bt.1886" : "pq", launch.PlayerOptions.Last(pair => pair.Key == "target-trc").Value);
                    Assert.Equal(expected == VideoRange.Sdr ? HdrTarget.Sdr : HdrTarget.Pq, info.Actual);
                    await run.Stop(playing);
                    Assert.Equal(0, run.Writes.Count);
                }
            });
        }
        Case("HDR 播放：误标 SDR 的 PQ 在首帧纠正，菜单映射仅当片，重试不授权", async () =>
        {
            using var run = new Flow();
            var playing = run.Play("SDR");
            var info = await run.Until(i => i.Actual == HdrTarget.Pq);
            Assert.Equal(850d, info.Requested.PeakNits);
            Assert.Equal(180d, info.Requested.WhiteNits);
            Assert.False(info.Requested.UseIcc);
            var text = HdrText.Describe(info);
            Assert.True(text.Contains("PQ / BT.2020") && text.Contains("10 bit") && !text.Contains(Enabled.Id));
            var language = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                var english = HdrText.Describe(info);
                Assert.Contains("Source HDR (PQ)", english);
                Assert.Contains("Windows HDR On", english);
                Assert.Contains("Render target HDR (PQ / BT.2020)", english);
                Assert.Contains("850 nits (Display report)", english);
                Assert.Contains("180 nits (System reference white)", english);
                Assert.False(english.Any(c => c is >= '\u4e00' and <= '\u9fff'));
            }
            finally { UiText.Language = language; }
            Assert.True(run.Mode("tonemap"));
            await run.Until(i => i.Actual == HdrTarget.Sdr && i.Reason == HdrReason.ToneMap);
            Assert.Equal("auto", run.Props["target-peak"]);
            Assert.Equal("passthrough", run.Fixture.Settings.Video.HdrMode);
            run.Screen = Enabled with { Enabled = false };
            Assert.True(run.Mode("passthrough"));
            await run.Until(i => i.Reason == HdrReason.WindowsOff);
            await run.Stop(playing);
            Assert.Equal(0, run.Writes.Count);
        });
        Case("HDR 播放：系统已选择 HDR 但未生效时只读回退，恢复或手动关闭均不抢回", async () =>
        {
            foreach (var active in new[] { true, false })
            {
                using var run = new Flow(true);
                run.Screen = Enabled with { Enabled = false, CanSwitch = false, UserEnabledButInactive = true };
                var playing = run.Play("HDR10");
                var info = await run.Until(i => i.Reason == HdrReason.WindowsInactive);
                Assert.Equal(HdrTarget.Sdr, info.Actual);
                Assert.Equal("no", run.Props["target-colorspace-hint"]);
                Assert.Null(info.Requested.PeakNits);
                var text = HdrText.Describe(info);
                Assert.Contains("显示器 1 · Windows HDR 已选择开启，当前未生效 · 显示输出位深 10 bit", text);
                Assert.Contains("实际渲染目标 SDR (BT.709)", text);
                Assert.DoesNotContain(Enabled.Id, text);
                var language = UiText.Language;
                try
                {
                    UiText.Language = UiLanguages.English;
                    var english = HdrText.Describe(info);
                    Assert.Contains("Windows HDR On, but not active", english);
                    Assert.Contains("Check this display in Windows Settings", english);
                    Assert.False(english.Any(c => c is >= '\u4e00' and <= '\u9fff'));
                }
                finally { UiText.Language = language; }
                run.Screen = Enabled with { Enabled = active };
                Assert.True(run.Mode(null));
                await run.Until(i => active ? i.Actual == HdrTarget.Pq && i.Reason == HdrReason.WindowsOn
                    : i.Actual == HdrTarget.Sdr && i.Reason == HdrReason.UserChanged);
                await run.Stop(playing);
                Assert.Equal(0, run.Writes.Count);
            }
        });
        Case("HDR 播放：匿名本地 HLG、跨屏与换轨按当前文件重新核实", async () =>
        {
            using var run = new Flow();
            run.Props["video-params/gamma"] = "hlg";
            run.Fixture.Settings.Video.HdrPeakNits = 700;
            var path = Path.GetTempFileName();
            try
            {
                var playing = run.Service.PlayLocalAsync(new() { Path = path, Title = "本地", Item = new EmbyItem() }, default);
                var info = await run.Until(i => i.Source == VideoRange.Hlg && i.Actual == HdrTarget.Pq);
                Assert.Equal(700d, info.Requested.PeakNits);
                run.Fixture.Settings.Video.HdrMode = "tonemap";
                run.Screen = new("B", 2, false, false);
                await run.Until(i => i.Actual == HdrTarget.Sdr && i.Reason == HdrReason.Unsupported);
                run.Screen = Enabled;
                await run.Until(i => i.Actual == HdrTarget.Pq);
                run.Props["video-params/gamma"] = "bt.1886";
                await run.Until(i => i.Actual == HdrTarget.Sdr && i.Source == VideoRange.Sdr);
                await run.Stop(playing);
                Assert.Equal(0, run.Writes.Count);
            }
            finally { File.Delete(path); }
        });
        Case("HDR 播放：授权后确认开启，手动关闭优先，停播不再写入", async () =>
        {
            using var run = new Flow(true);
            var playing = run.Play("HDR10");
            await run.Until(i => i.Actual == HdrTarget.Pq);
            Assert.Equal(1, run.Writes.Count);
            run.Screen = run.Screen with { Enabled = false };
            await run.Until(i => i.Actual == HdrTarget.Sdr && i.Reason == HdrReason.UserChanged);
            await run.Stop(playing);
            Assert.Equal(1, run.Writes.Count);
        });
        Case("HDR 播放：误标 HDR 的普通轨道不改 Windows，确认 PQ 才开启，退出恢复一次", async () =>
        {
            using var run = new Flow(true);
            run.Props["video-params/gamma"] = "bt.1886";
            var playing = run.Play("HDR10");
            await run.Until(i => i.Source == VideoRange.Sdr && i.Actual == HdrTarget.Sdr);
            Assert.Equal(0, run.Writes.Count);
            run.Props["video-params/gamma"] = "pq";
            await run.Until(i => i.Actual == HdrTarget.Pq);
            await run.Service.ShutdownAsync();
            await playing;
            Assert.True(run.Writes.SequenceEqual([true, false]));
        });
        Case("HDR 播放：内核拒绝 HDR 回退后才报 SDR，读数缺失显示未知，重试恢复", async () =>
        {
            using var run = new Flow();
            run.RejectPq = true;
            var playing = run.Play("HDR10");
            await run.Until(i => i.Actual == HdrTarget.Sdr && i.Reason == HdrReason.OutputFailed);
            run.Blind = true;
            Assert.True(run.Mode(null));
            await run.Until(i => i.Actual == HdrTarget.Unknown && i.Reason == HdrReason.OutputFailed);
            run.Blind = run.RejectPq = false;
            Assert.True(run.Mode(null));
            await run.Until(i => i.Actual == HdrTarget.Pq);
            await run.Stop(playing);
            Assert.Equal(0, run.Writes.Count);
        });
        Case("HDR 播放：同窗换片后旧代菜单无效，接续 HDR 不重复切换，SDR 恢复", async () =>
        {
            using var run = new Flow(true);
            var first = run.Play("HDR10");
            await run.Until(i => i.Actual == HdrTarget.Pq);
            var previous = run.Service.Generation;
            var second = run.Play("HDR10");
            await first;
            await run.Handle.Swapped.Task;
            run.Handle.Publish(1);
            await run.Until(i => i.Actual == HdrTarget.Pq && run.Service.Generation != previous);
            Assert.False(run.Service.SetHdrMode(previous, run.Handle.FileGeneration, "tonemap"));
            Assert.Equal(1, run.Writes.Count);
            run.Props["video-params/gamma"] = "bt.1886";
            await run.Until(i => i.Actual == HdrTarget.Sdr && i.Source == VideoRange.Sdr);
            await run.Stop(second);
            Assert.True(run.Writes.SequenceEqual([true, false]));
        });
        Case("HDR 播放：起播尚未选轨时保持安全目标，确认前换成 SDR 轨不触发系统切换", async () =>
        {
            using var run = new Flow(true);
            run.Props["vid"] = "auto";
            var playing = run.Play("HDR10");
            await run.Until(i => i.Source == VideoRange.Pending && i.Actual == HdrTarget.Sdr);
            Assert.Equal(0, run.Writes.Count);
            run.BeforeControlRead = () =>
            {
                run.Props["video-params/gamma"] = "bt.1886";
                run.Props["vid"] = "2";
            };
            run.Props["vid"] = "1";
            await run.Until(i => i.Source == VideoRange.Sdr && i.Actual == HdrTarget.Sdr);
            await run.Stop(playing);
            Assert.Equal(0, run.Writes.Count);
        });
        Case("HDR 播放：错误图形接口与不支持的管线均不写入，修正后可重试，撤销权限立即恢复", async () =>
        {
            using var run = new Flow(true);
            run.Props["current-gpu-context"] = "winvk";
            var playing = run.Play("HDR10");
            await run.Until(i => i.Actual == HdrTarget.Sdr && i.Reason == HdrReason.PathUnavailable);
            Assert.Equal(0, run.Writes.Count);
            run.Props["current-gpu-context"] = "d3d11";
            Assert.True(run.Mode(null));
            await run.Until(i => i.Actual == HdrTarget.Pq);
            run.Fixture.Settings.Video.TemporaryWindowsHdr = false;
            run.Service.RevokeTemporaryHdr();
            await run.Until(i => i.Actual == HdrTarget.Sdr && i.Reason == HdrReason.WindowsOff);
            await run.Stop(playing);
            Assert.True(run.Writes.SequenceEqual([true, false]));
        });
        Case("HDR 播放：状态查询失败时清理接管，不延用前次 HDR 结果", async () =>
        {
            using var run = new Flow(true);
            var playing = run.Play("HDR10");
            await run.Until(i => i.Actual == HdrTarget.Pq);
            var read = run.Handle.ReadText!;
            run.Handle.ReadText = (name, token) => name == "vid" ? throw new IOException() : read(name, token);
            await run.Until(i => i.Actual == HdrTarget.Sdr && i.Reason == HdrReason.OutputFailed);
            await run.Stop(playing);
            Assert.True(run.Writes.SequenceEqual([true, false]));
        });
        Case("HDR 播放：解码失败清理一次，恢复拒绝只提示一次，退出不再写入", async () =>
        {
            foreach (var reject in new[] { false, true })
            {
                using var run = new Flow(true) { RejectRestore = reject };
                var warnings = 0;
                run.Service.HdrRestoreUnconfirmed += () => warnings++;
                var playing = run.Play("HDR10");
                await run.Until(i => i.Actual == HdrTarget.Pq);
                run.Handle.End(reason: PlaybackEndReason.Error);
                Assert.True((await playing).Exit.IsFailure);
                await run.Service.ShutdownAsync();
                Assert.True(run.Writes.SequenceEqual([true, false]));
                Assert.Equal(reject, run.Screen.Enabled);
                Assert.Equal(reject ? 1 : 0, warnings);
            }
        });
        Case("HDR 播放：无法回读 SDR 时提示未知与重试，恢复后不保留旧警告", async () =>
        {
            using var run = new Flow();
            run.Blind = true;
            run.Screen = Enabled with { Enabled = false };
            var playing = run.Play("HDR10");
            var info = await run.Until(i => i.Actual == HdrTarget.Unknown && i.Reason == HdrReason.OutputFailed);
            Assert.True(HdrText.Describe(info).Contains("重新检测"));
            run.Blind = false;
            Assert.True(run.Mode(null));
            await run.Until(i => i.Actual == HdrTarget.Sdr && i.Reason == HdrReason.WindowsOff);
            await run.Stop(playing);
            Assert.Equal(0, run.Writes.Count);
        });
    }

    private static void Case(string name, Func<Task> test) =>
        Test(name, () => test().WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult());

    private sealed class Flow : IHdrDisplayControl, IDisposable
    {
        internal readonly PlaybackLifecycleTests.Fixture Fixture = new();
        internal PlaybackService Service => Fixture.Service;
        internal readonly PlaybackLifecycleTests.Handle Handle = new() { PictureInHostWindow = true, Swappable = true };
        internal readonly ConcurrentDictionary<string, string> Props = new();
        internal readonly ConcurrentQueue<bool> Writes = new();
        internal volatile HdrDisplay Screen = Enabled;
        internal volatile bool RejectPq;
        internal bool RejectRestore;
        internal volatile bool Blind;
        internal Action? BeforeControlRead;

        public Flow(bool temporary = false)
        {
            if (temporary) Screen = Enabled with { Enabled = false };
            Fixture.Settings.Video.HdrMode = "passthrough";
            Fixture.Settings.Video.TemporaryWindowsHdr = temporary;
            Props["video-params/gamma"] = "pq";
            Props["vid"] = "1";
            Props["current-vo"] = "gpu-next";
            Props["current-gpu-context"] = "d3d11";
            Fixture.Backend.Next = (request, _) =>
            {
                foreach (var (key, value) in request.PlayerOptions) Props[key] = value;
                Handle.Publish(1);
                return Task.FromResult<IPlaybackHandle>(Handle);
            };
            Handle.ReadText = (name, _) => Task.FromResult(name switch
            {
                "video-target-params/gamma" => Blind ? null : RejectPq ? "gamma2.2" : Props.GetValueOrDefault("target-trc"),
                "video-target-params/primaries" => Blind ? null : RejectPq ? "bt.709" : Props.GetValueOrDefault("target-prim"),
                _ => Props.GetValueOrDefault(name)
            });
            Handle.OnCommand = (args, _) =>
            {
                if (args.Count == 3 && args[0] == "set") Props[args[1]] = args[2];
                return Task.FromResult(true);
            };
            Service.AttachHdr((_, _) => Screen, this);
        }

        public HdrDisplay Read(string id)
        {
            BeforeControlRead?.Invoke();
            return Screen.Id == id ? Screen : new();
        }
        public bool SetEnabled(string id, bool enabled)
        {
            Assert.Equal(Screen.Id, id);
            Writes.Enqueue(enabled);
            if (!enabled && RejectRestore) return false;
            Screen = Screen with { Enabled = enabled };
            return true;
        }

        internal Task<PlaybackResult> Play(string label)
        {
            var ticket = PlaybackLifecycleTests.Ticket();
            ticket.Source.MediaStreams = [new MediaStream { Type = "Video", VideoRange = label }];
            return Service.PlayAsync(ticket, default);
        }

        internal bool Mode(string? mode) => Service.SetHdrMode(Service.Generation, Handle.FileGeneration, mode);

        internal async Task<HdrPlaybackInfo> Until(Func<HdrPlaybackInfo, bool> test)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!timeout.IsCancellationRequested)
            {
                if (Service.HdrInfo is { } info && test(info)) return info;
                await Task.Delay(15);
            }
            throw new TimeoutException($"HDR: {Service.HdrInfo}, writes={Writes.Count}");
        }

        internal async Task Stop(Task playing)
        {
            await Service.StopAsync();
            try { await playing; }
            catch (OperationCanceledException) when (playing.IsCanceled && Handle.StopCount > 0)
            {
                // Local playback can observe the explicit Stop cancellation before the handle exit.
            }
            Assert.False(Service.IsPlaying);
            Assert.True(Service.HdrInfo is null);
        }

        public void Dispose() { Handle.End(); Fixture.Dispose(); }
    }
}
