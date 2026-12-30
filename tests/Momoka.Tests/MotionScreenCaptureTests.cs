using System.Diagnostics;
using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MotionScreenCaptureTests
{
    internal static void Register()
    {
        Test("延后PNG：原位完成归属守卫和捕获，页面变化后仍保存原帧与原路径", () =>
        {
            var state = NewState();
            state.ClientWidth = 3;
            state.ClientHeight = 2;
            state.Owner = ProbeEvidenceState.Popup;
            var bytes = Enumerable.Repeat((byte)37, 24).ToArray();
            state.Frames.Enqueue(new(3, 2, bytes));
            var deferred = new MotionImageWrites();
            const string file = "anonymous-source-screen.png";

            CompositionPlaybackProbe.SaveScreenAsync(state.Window, file, validateEdges: false,
                allowOwnedPopups: true, deferred: deferred).GetAwaiter().GetResult();

            Assert.Equal(4, state.OwnerQueries.Count, "归属检查须在调用处完成，不能推迟到写盘时");
            Assert.Equal((1000, 200, 3, 2), state.ScreenCopies.Single());
            Assert.Equal(0, state.Encodes.Count, "排队不能提前创建或运行PNG编码任务");
            Assert.Null(state.EncodedBytes);
            var later = Enumerable.Repeat((byte)91, 24).ToArray();
            state.Frames.Enqueue(new(2, 3, later));
            state.PopupOwner = ProbeEvidenceState.Foreign;
            state.ClientRectReadSucceeds = false;
            state.OriginReadSucceeds = false;
            state.CaptureFailure = new IOException("the source page has left");
            state.CurrentOriginX = 9000;
            state.ClientWidth = 2;
            state.ClientHeight = 3;

            deferred.FlushAsync().GetAwaiter().GetResult();

            var encoded = state.Encodes.Single();
            Assert.True(ReferenceEquals(bytes, encoded.Bytes), "编码必须保留同次捕获的原始数组");
            Assert.Equal(file, encoded.File);
            Assert.True(ReferenceEquals(bytes, state.EncodedBytes));
            Assert.Equal(4, state.OwnerQueries.Count, "写盘不能重新检查已离开的页面");
            Assert.Equal(1, state.ScreenCopies.Count, "写盘不能事后重采一张替代原帧");
            Assert.Equal(1, state.Frames.Count, "后续页面的帧不能被消费");
            Assert.True(ReferenceEquals(later, state.Frames.Peek().Bytes));
        });
        Test("延后PNG：未传队列的既有整窗截图仍立即捕获并编码", () =>
        {
            var state = NewState();
            state.ClientWidth = 3;
            state.ClientHeight = 2;
            var bytes = Enumerable.Repeat((byte)53, 24).ToArray();
            state.Frames.Enqueue(new(3, 2, bytes));
            const string file = "anonymous-immediate-screen.png";

            CompositionPlaybackProbe.SaveScreenAsync(state.Window, file, validateEdges: false).GetAwaiter().GetResult();

            Assert.Equal(4, state.OwnerQueries.Count);
            Assert.Equal((1000, 200, 3, 2), state.ScreenCopies.Single());
            var encoded = state.Encodes.Single();
            Assert.True(ReferenceEquals(bytes, encoded.Bytes));
            Assert.True(ReferenceEquals(bytes, state.EncodedBytes));
            Assert.Equal(file, encoded.File);
        });
        Test("延后PNG：守卫、几何读取、复制或边沿校验失败均不排入伪证据", () =>
        {
            foreach (var mode in new[] { "occluded", "client", "copy", "edges" })
            {
                var state = NewState();
                state.ClientWidth = state.ClientHeight = 64;
                var bytes = Enumerable.Repeat((byte)255, 64 * 64 * 4).ToArray();
                if (mode == "edges")
                    for (var y = 0; y < 64; y++)
                        for (var x = 60; x < 64; x++)
                        {
                            var offset = (y * 64 + x) * 4;
                            bytes[offset] = 0x16;
                            bytes[offset + 1] = 0x11;
                            bytes[offset + 2] = 0x0C;
                        }
                state.Frames.Enqueue(new(64, 64, bytes));
                var copyFailure = new IOException("actual deferred capture failed");
                if (mode == "occluded") state.Owner = ProbeEvidenceState.Foreign;
                if (mode == "client") state.ClientRectReadSucceeds = false;
                if (mode == "copy") state.CaptureFailure = copyFailure;
                var deferred = new MotionImageWrites();

                var failure = Assert.Catch<Exception>(() => CompositionPlaybackProbe.SaveScreenAsync(state.Window,
                    "anonymous-rejected-screen.png", validateEdges: mode == "edges", deferred: deferred).GetAwaiter().GetResult());

                if (mode == "copy") Assert.True(ReferenceEquals(copyFailure, failure));
                else Assert.True(failure is InvalidOperationException, mode);
                Assert.Equal(mode is "copy" or "edges" ? 1 : 0, state.ScreenCopies.Count, mode);
                Assert.Equal(mode == "client" ? 0 : mode == "occluded" ? 1 : 4, state.OwnerQueries.Count, mode);
                Assert.Equal(0, state.Encodes.Count, mode);
                var captures = state.ScreenCopies.Count;
                var guards = state.OwnerQueries.Count;
                state.Owner = ProbeEvidenceState.Own;
                state.ClientRectReadSucceeds = true;
                state.CaptureFailure = null;

                deferred.FlushAsync().GetAwaiter().GetResult();

                Assert.Equal(0, state.Encodes.Count, "失败捕获不能留下稍后写出的证据：" + mode);
                Assert.Null(state.EncodedBytes);
                Assert.Equal(captures, state.ScreenCopies.Count);
                Assert.Equal(guards, state.OwnerQueries.Count);
            }
        });
        Test("延后PNG：多个页面快照仅在Flush时按原像素与路径逐项编码", () =>
        {
            var state = NewState();
            var deferred = new MotionImageWrites();
            var retained = new List<(byte[] Bytes, string File)>();
            foreach (var (width, height) in new[] { (3, 2), (2, 4), (4, 3) })
            {
                state.ClientWidth = width;
                state.ClientHeight = height;
                state.CurrentOriginX += 10;
                var bytes = Enumerable.Repeat((byte)(retained.Count + 1), width * height * 4).ToArray();
                var file = $"anonymous-batch-{retained.Count}-screen.png";
                state.Frames.Enqueue(new(width, height, bytes));
                retained.Add((bytes, file));

                CompositionPlaybackProbe.SaveScreenAsync(state.Window, file, validateEdges: false,
                    deferred: deferred).GetAwaiter().GetResult();

                Assert.Equal(retained.Count, state.ScreenCopies.Count);
                Assert.Equal((state.CurrentOriginX, 200, width, height), state.ScreenCopies[^1]);
                Assert.Equal(retained.Count * 4, state.OwnerQueries.Count);
                Assert.Equal(0, state.Encodes.Count, "全部采样完成前不允许编码");
            }
            state.Owner = ProbeEvidenceState.Foreign;
            state.ClientRectReadSucceeds = false;
            state.CaptureFailure = new IOException("all captured pages have left");

            deferred.FlushAsync().GetAwaiter().GetResult();

            Assert.Equal(retained.Count, state.Encodes.Count);
            for (var index = 0; index < retained.Count; index++)
            {
                Assert.Equal(retained[index].File, state.Encodes[index].File);
                Assert.True(ReferenceEquals(retained[index].Bytes, state.Encodes[index].Bytes), "不能把多张图片都写成最后一帧");
            }
            Assert.Equal(retained.Count, state.ScreenCopies.Count);
            Assert.Equal(retained.Count * 4, state.OwnerQueries.Count);
        });
        Test("动效帧缓冲：预分配帧互不覆盖，耗尽后仍逐帧保留完整像素", () =>
        {
            var take = BufferTake(NewBuffers(3, 2, 2));
            var frames = Enumerable.Range(0, 5).Select(index =>
            {
                var bytes = take(3, 2);
                Assert.Equal(24, bytes.Length);
                Assert.True(bytes.All(value => value == 0), "每次领取须获得独立的新帧");
                Array.Fill(bytes, (byte)(index + 1));
                return bytes;
            }).ToArray();
            for (var index = 0; index < frames.Length; index++)
            {
                Assert.True(frames[index].All(value => value == index + 1), "后帧覆盖了已保留的原始像素");
                Assert.True(frames.Skip(index + 1).All(next => !ReferenceEquals(frames[index], next)));
            }
            frames[^1][0] = 99;
            Assert.Equal((byte)1, frames[0][0]);
        });
        Test("动效帧缓冲：两个入口独立持有整池像素，后入口与耗尽后帧均不覆盖前入口", () =>
        {
            var wallBuffers = NewBuffers(3, 2, 2);
            var homeBuffers = NewBuffers(3, 2, 2);
            var retained = new List<byte[]>();
            foreach (var buffers in new[] { wallBuffers, homeBuffers })
            {
                var take = BufferTake(buffers);
                for (var index = 0; index < 3; index++)
                {
                    var bytes = take(3, 2);
                    Array.Fill(bytes, (byte)(retained.Count + 1));
                    retained.Add(bytes);
                }
            }
            for (var index = 0; index < retained.Count; index++)
            {
                Assert.True(retained[index].All(value => value == index + 1));
                Assert.True(retained.Skip(index + 1).All(next => !ReferenceEquals(retained[index], next)));
            }
            GC.KeepAlive(wallBuffers);
            GC.KeepAlive(homeBuffers);
        });
        Test("动效帧缓冲：计时前完成像素分配，预备帧领取不再分配大数组", () =>
        {
            var take = BufferTake(NewBuffers(129, 221, 3));
            _ = take(129, 221);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var first = take(129, 221);
            var second = take(129, 221);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0L, allocated, "预备帧必须在真实采屏时钟开始前分配");
            Assert.Equal(129 * 221 * 4, first.Length);
            Assert.False(ReferenceEquals(first, second));
        });
        Test("动效帧缓冲：同面积异形和错误尺寸拒绝后仍能领取原尺寸", () =>
        {
            var take = BufferTake(NewBuffers(3, 2, 1));
            foreach (var (width, height) in new[] { (2, 3), (6, 1), (0, 2), (3, 0), (-3, 2), (3, -2) })
                Assert.Throws<ArgumentException>(() => take(width, height));
            Assert.Equal(24, take(3, 2).Length);
        });
        Test("动效帧缓冲：零预备帧继续采样，非法参数溢出与总预算在分配前拒绝", () =>
        {
            var take = BufferTake(NewBuffers(1, 1, 0));
            var first = take(1, 1);
            var second = take(1, 1);
            Assert.Equal(4, first.Length);
            Assert.False(ReferenceEquals(first, second), "零预备帧不能变成零采样或复用缓冲");
            foreach (var (width, height, capacity) in new[] { (0, 1, 1), (1, 0, 1), (-1, 1, 1), (1, -1, 1), (1, 1, -1) })
                Assert.Throws<ArgumentOutOfRangeException>(() => NewBuffers(width, height, capacity));
            Assert.Throws<OverflowException>(() => NewBuffers(int.MaxValue, int.MaxValue, 1));
            Assert.Throws<OverflowException>(() => NewBuffers(int.MaxValue, 1, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => NewBuffers(1024, 1024, 33), "预分配不能超过128MiB");
            Assert.Throws<ArgumentOutOfRangeException>(() => NewBuffers(1, 1, int.MaxValue), "小帧的引用与数组元数据也不能无限预分配");
            Assert.Throws<ArgumentOutOfRangeException>(() => NewBuffers(1, 33554433, 0), "单帧也必须受预算限制");
        });
        Test("动效帧缓冲：真实捕获入口传递预备帧并保留耗尽后像素和原始时序", () =>
        {
            var state = NewState();
            var buffers = NewBuffers(3, 2, 1);
            var retained = new List<CompositionPlaybackProbe.MotionScreenFrame>();
            for (var index = 0; index < 3; index++)
            {
                var source = Enumerable.Repeat((byte)(index + 1), 24).ToArray();
                state.Frames.Enqueue(new(3, 2, source) { OriginX = 1076, OriginY = 212 });
                var frame = CaptureWithBuffers(new(new(76, 12, 78, 13), 0), buffers, index + 1);
                Assert.Equal(index + 1L, frame.Pixels.At);
                Assert.True(frame.Pixels.Stable);
                Assert.False(ReferenceEquals(source, frame.Pixels.Bytes), "边界替身须将原生像素拷入实际领取的缓冲");
                retained.Add(frame);
            }
            Assert.Equal(3, state.ScreenCopies.Count);
            for (var index = 0; index < retained.Count; index++)
            {
                Assert.True(retained[index].Pixels.Bytes.All(value => value == index + 1));
                Assert.True(retained.Skip(index + 1).All(next => !ReferenceEquals(next.Pixels.Bytes, retained[index].Pixels.Bytes)));
            }
            retained[0].SaveAsync("anonymous-buffer-frame.png").GetAwaiter().GetResult();
            Assert.True(ReferenceEquals(retained[0].Pixels.Bytes, state.EncodedBytes));
        });
        Test("动效帧缓冲：捕获尺寸不符在系统复制前失败，系统失败保持原异常且不重试", () =>
        {
            var state = NewState();
            var buffers = NewBuffers(3, 2, 1);
            Assert.Throws<ArgumentException>(() => CaptureWithBuffers(new(new(76, 12, 77, 14), 0), buffers, 1));
            Assert.Equal(0, state.ScreenCopies.Count);
            var failure = new IOException("actual buffered copy endpoint failed");
            state.CaptureFailure = failure;
            Assert.True(ReferenceEquals(failure, Assert.Catch<IOException>(() =>
                CaptureWithBuffers(new(new(76, 12, 78, 13), 0), buffers, 2))));
            Assert.Equal(1, state.ScreenCopies.Count);
        });
        Test("动效帧缓冲：停止只结束采样且保留全部已观察帧", () =>
        {
            var take = BufferTake(NewBuffers(3, 2, 1));
            var frames = new List<byte[]>();
            using var stopping = new CancellationTokenSource();
            var elapsed = 0d;
            MotionScreenSampler.RunAsync(() =>
            {
                elapsed += 10;
                var bytes = take(3, 2);
                Array.Fill(bytes, (byte)elapsed);
                return bytes;
            }, (bytes, _) =>
            {
                frames.Add(bytes);
                if (frames.Count == 2) stopping.Cancel();
            }, () => elapsed, 250, 1, stopping.Token).GetAwaiter().GetResult();
            Assert.Equal(2, frames.Count);
            Assert.True(frames[0].All(value => value == 10));
            Assert.True(frames[1].All(value => value == 20));
        });
        Test("动效帧缓冲：订阅连续采屏在真实时钟前预备256帧，保持原范围和全帧判定", () =>
        {
            var source = File.ReadAllText(Path.Combine(FindRoot(), "src/Momoka.Shell/ShellNavigationProbe.SubscriptionConnected.cs"));
            var prepared = source.IndexOf("new MotionFrameBuffers(", StringComparison.Ordinal);
            var clock = source.IndexOf("clock.Start();", StringComparison.Ordinal);
            Assert.True(prepared >= 0 && clock > prepared, "全部预备像素须在原始采屏时钟启动前分配");
            var check = source.IndexOf("async Task CheckAsync(", StringComparison.Ordinal);
            var firstCheck = source.IndexOf("await CheckAsync(", StringComparison.Ordinal);
            var compact = string.Concat(source.Where(character => !char.IsWhiteSpace(character)));
            Assert.True(prepared < firstCheck && firstCheck < check, "两个入口的整池像素必须在首个场景前一次准备");
            Assert.Contains("wallBuffers=newMotionFrameBuffers(captureRegion.Area.Right-captureRegion.Area.Left+1,captureRegion.Area.Bottom-captureRegion.Area.Top+1,256);", compact);
            Assert.Contains("homeBuffers=newMotionFrameBuffers(captureRegion.Area.Right-captureRegion.Area.Left+1,captureRegion.Area.Bottom-captureRegion.Area.Top+1,256);", compact);
            Assert.Contains("homeEntry ? homeBuffers : wallBuffers", source[check..]);
            Assert.Contains("region = captureRegion", source[check..]);
            Assert.DoesNotContain("new MotionFrameBuffers(", source[check..], "场景之间不能再分配整池像素");
            var write = source.IndexOf("await WritePerformanceEvidenceAsync(\"mp-subscription-shell-connected.json\", evidence);", StringComparison.Ordinal);
            var heldWall = source.IndexOf("GC.KeepAlive(wallBuffers);", StringComparison.Ordinal);
            var heldHome = source.IndexOf("GC.KeepAlive(homeBuffers);", StringComparison.Ordinal);
            Assert.True(write >= 0 && heldWall > write && heldWall < check && heldHome > write && heldHome < check,
                "外层证据写出后仍须强保留两个入口的全部独立像素");
            Assert.Contains("finally", source[(write + 1)..Math.Min(heldWall, heldHome)], "证据写出失败也须保持像素到退出点");
            Assert.Contains("MotionCaptureBounds Bounds, CompositionPlaybackProbe.MotionCaptureDiagnostic? Diagnostic)>(256);", source);
            Assert.Contains("CaptureMotionFrame(handle, Stopwatch.GetTimestamp(), region, buffers)", source);
            Assert.Contains("new(240, 70, Math.Min(size.Width / 2, 500), Math.Min(size.Height - 1, 560))", source);
            Assert.Contains("TotalMilliseconds, 250, 1, stopping.Token", source);
            Assert.Contains("pixels.Add((timing, sample.Pixels, sample.Bounds, sample.Diagnostic));", source);
            Assert.DoesNotContain("GC.Collect", source);
            Assert.DoesNotContain("NoGCRegion", source);
        });
        Test("采屏原生失败诊断：阶段与观察错误码保留且错误不可得时明确标出", () =>
        {
            var method = typeof(CompositionPlaybackProbe).GetMethod("ScreenCopyFailure",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.NotNull(method, "原生采屏失败仍缺少具体失败阶段");
            foreach (var stage in new[] { "GetDC", "CreateCompatibleDC", "CreateDIBSection", "SelectObject", "BitBlt", "GdiFlush" })
                foreach (var code in new int?[] { null, 0, 5, 6 })
                {
                    var failure = Unwrap(() => method!.Invoke(null, [stage, code])!);
                    Assert.True(failure is System.ComponentModel.Win32Exception);
                    var error = (System.ComponentModel.Win32Exception)failure;
                    Assert.Equal(code ?? 0, error.NativeErrorCode);
                    Assert.Contains(stage, error.Message);
                    Assert.Contains($"NativeErrorCode={code ?? 0}", error.Message);
                    Assert.Contains($"observedLastError={code?.ToString() ?? "unavailable"}", error.Message);
                }
        });
        Test("采屏原生失败诊断：六个现有失败点接入阶段与即时错误码且不增加重试", () =>
        {
            var source = File.ReadAllText(Path.Combine(FindRoot(), "src/Momoka.Shell/CompositionPlaybackProbe.Pixels.cs"));
            var begin = source.IndexOf("    private static ScreenPixels CopyScreen(", StringComparison.Ordinal);
            var end = source.IndexOf("    private static Win32Exception ScreenCopyFailure(", begin, StringComparison.Ordinal);
            Assert.True(begin >= 0 && end > begin, "缺少原生采屏失败阶段端点");
            var copy = source[begin..end];
            Assert.Contains("throw ScreenCopyFailure(\"GetDC\", null);", copy, "GetDC没有last-error约定，不能伪称获得即时错误码");
            foreach (var stage in new[] { "CreateCompatibleDC", "CreateDIBSection", "SelectObject", "BitBlt", "GdiFlush" })
                Assert.Contains($"throw ScreenCopyFailure(\"{stage}\", Marshal.GetLastPInvokeError());", copy);
            Assert.DoesNotContain("catch (", copy, "采屏原生失败仍须直接向上传播，不能重试掩盖");
            Assert.Contains("Marshal.Copy(bits, bytes, 0, bytes.Length);", copy);
            Assert.Contains("finally", copy);
            Assert.Contains("if (bitmap != IntPtr.Zero) DeleteObject(bitmap);", copy);
            Assert.Contains("if (memory != IntPtr.Zero) DeleteDC(memory);", copy);
        });
        Test("动效真实裁切：同次采屏分段耗时与GC计数只作诊断且不改像素和稳定判定", () =>
        {
            var state = NewState();
            var bytes = new byte[129 * 221 * 4];
            state.Frames.Enqueue(new(129, 221, bytes) { OriginX = 1076, OriginY = 212 });
            var collections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
            var started = Stopwatch.GetTimestamp();
            var captured = CompositionPlaybackProbe.CaptureMotionFrame(ProbeEvidenceState.Own, 123,
                new(new(76, 12, 204, 232), 1));
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var completedCollections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
            var diagnostic = captured.GetType().GetProperty("Diagnostic",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(captured);
            Assert.NotNull(diagnostic);
            object Read(string property)
            {
                var found = diagnostic!.GetType().GetProperty(property);
                Assert.NotNull(found, $"同次捕获诊断缺少 {property}");
                return found!.GetValue(diagnostic)!;
            }
            var stages = new[] { "ReadBoundsMs", "GuardMs", "CopyMs", "AfterBoundsMs" }
                .Select(property => (double)Read(property)).ToArray();
            Assert.True(stages.All(value => double.IsFinite(value) && value >= 0));
            Assert.True(stages.Sum() <= elapsed + 0.001, "分段总时长不能超出同次采屏调用的外层时长");
            for (var generation = 0; generation < collections.Length; generation++)
            {
                var count = (int)Read($"Gen{generation}Collections");
                Assert.True(count >= 0 && count <= completedCollections[generation] - collections[generation],
                    "同次捕获的GC计数必须落在外层观测范围内");
            }
            Assert.Equal(1, state.ScreenCopies.Count);
            Assert.True(ReferenceEquals(bytes, captured.Pixels.Bytes));
            Assert.True(captured.Pixels.Stable);
        });
        Test("动效真实裁切：同帧记录前后客户区与原始像素几何供不稳定诊断", () =>
        {
            foreach (var change in new[] { "stable", "move", "resize", "origin", "size" })
            {
                var state = NewState();
                state.Frames.Enqueue(new(change == "size" ? 128 : 129, 221, new byte[129 * 221 * 4])
                { OriginX = change == "origin" ? 1077 : 1076, OriginY = 212 });
                state.AfterScreenCopy = () =>
                {
                    if (change == "move") state.CurrentOriginX++;
                    if (change == "resize") state.ClientWidth--;
                };
                var captured = CompositionPlaybackProbe.CaptureMotionFrame(ProbeEvidenceState.Own, 123,
                    new(new(76, 12, 204, 232), 1));
                var diagnostic = captured.GetType().GetProperty("Diagnostic",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(captured);
                Assert.NotNull(diagnostic, "每帧须保留稳定判定所用的原始几何，不能事后重采");
                int Read(string property) => (int)diagnostic!.GetType().GetProperty(property)!.GetValue(diagnostic)!;
                Assert.Equal(1000, Read("BeforeLeft"));
                Assert.Equal(1000, Read("BeforeWidth"));
                Assert.Equal(change == "move" ? 1001 : 1000, Read("AfterLeft"));
                Assert.Equal(change == "resize" ? 999 : 1000, Read("AfterWidth"));
                Assert.Equal(200, Read("BeforeTop"));
                Assert.Equal(200, Read("AfterTop"));
                Assert.Equal(720, Read("BeforeHeight"));
                Assert.Equal(720, Read("AfterHeight"));
                Assert.Equal(change == "origin" ? 1077 : 1076, Read("OriginX"));
                Assert.Equal(212, Read("OriginY"));
                Assert.Equal(change == "size" ? 128 : 129, Read("Width"));
                Assert.Equal(221, Read("Height"));
                Assert.Equal(change == "stable", captured.Pixels.Stable);
                Assert.Equal(1, state.ScreenCopies.Count);
            }
        });
        Test("动效真实裁切：只拷贝已发布ROI，原客户区坐标与同帧PNG完整保留", () =>
        {
            var state = NewState();
            var region = new MotionCaptureRegion(new(76, 12, 204, 232), 24.3474);
            var bytes = new byte[129 * 221 * 4];
            for (var y = 96; y < 124; y++)
                for (var x = 16; x < 112; x++) bytes[(y * 129 + x) * 4 + 1] = 255;
            state.Frames.Enqueue(new(129, 221, bytes) { OriginX = 1076, OriginY = 212 });
            var captured = CompositionPlaybackProbe.CaptureMotionFrame(ProbeEvidenceState.Own, 123, region);
            Assert.Equal((1076, 212, 129, 221), state.ScreenCopies.Single());
            Assert.True(ReferenceEquals(region, captured.Region));
            Assert.True(ReferenceEquals(bytes, captured.Pixels.Bytes));
            Assert.True(captured.Pixels.Stable);
            Assert.Equal(1000, captured.Bounds.ClientWidth);
            Assert.Equal(720, captured.Bounds.ClientHeight);
            Assert.Equal(123L, captured.Pixels.At);
            var read = MotionProbeEvidence.ReadCrop(bytes, 129, 221, true, 30, false, captured.Bounds);
            Assert.Equal(92, read.Left);
            Assert.Equal(108, read.Top);
            Assert.Equal(187, read.Right);
            Assert.Equal(135, read.Bottom);
            Assert.Equal(2688, read.Pixels);
            var encoded = captured.SaveAsync("anonymous-crop.png");
            Assert.True(encoded.IsCompletedSuccessfully);
            Assert.True(ReferenceEquals(bytes, state.EncodedBytes));
            Assert.Equal(1, state.ScreenCopies.Count);
            Assert.Equal(8, state.OwnerQueries.Count);
            Assert.True(state.OwnerQueries.Skip(4).All(point => point.X >= 1076 && point.X <= 1204
                && point.Y >= 212 && point.Y <= 432));
        });
        Test("动效真实裁切：未有布局ROI时保留整客户区捕获，禁止猜测绿色标记", () =>
        {
            var state = NewState();
            var bytes = new byte[1000 * 720 * 4];
            state.Frames.Enqueue(new(1000, 720, bytes));
            var captured = CompositionPlaybackProbe.CaptureMotionFrame(ProbeEvidenceState.Own, 2, null);
            Assert.Null(captured.Region);
            Assert.True(captured.Pixels.Stable);
            Assert.Equal((1000, 200, 1000, 720), state.ScreenCopies.Single());
            Assert.Equal(new MotionMarkerRegion(0, 0, 999, 719), captured.Bounds.Area);
        });
        Test("动效真实裁切：窗口移动或全客户区尺寸变化时拒绝稳定，即使ROI字节没变", () =>
        {
            foreach (var moved in new[] { false, true })
            {
                var state = NewState();
                state.Frames.Enqueue(new(129, 221, new byte[129 * 221 * 4]) { OriginX = 1076, OriginY = 212 });
                state.AfterScreenCopy = () => { if (moved) state.CurrentOriginX++; else state.ClientWidth--; };
                var captured = CompositionPlaybackProbe.CaptureMotionFrame(ProbeEvidenceState.Own, 3,
                    new(new(76, 12, 204, 232), 1));
                Assert.False(captured.Pixels.Stable);
                Assert.Equal(1000, captured.Bounds.ClientWidth);
                Assert.Equal(1000, captured.Bounds.ClientLeft);
            }
        });
        Test("动效真实裁切：客户区或ROI遮挡在BitBlt前拒绝，坏读数与坏捕获不重试", () =>
        {
            foreach (var roiOnly in new[] { false, true })
            {
                var state = NewState();
                state.OwnerAt = point => !roiOnly || point.X >= 1076 && point.X <= 1204
                    ? ProbeEvidenceState.Foreign : ProbeEvidenceState.Own;
                Assert.Throws<InvalidOperationException>(() => CompositionPlaybackProbe.CaptureMotionFrame(
                    ProbeEvidenceState.Own, 4, new(new(76, 12, 204, 232), 1)));
                Assert.Equal(0, state.ScreenCopies.Count);
            }
            foreach (var origin in new[] { false, true })
            {
                var state = NewState();
                if (origin) state.OriginReadSucceeds = false;
                else state.ClientRectReadSucceeds = false;
                Assert.Throws<InvalidOperationException>(() => CompositionPlaybackProbe.CaptureMotionFrame(
                    ProbeEvidenceState.Own, 5, null));
                Assert.Equal(0, state.ScreenCopies.Count);
            }
            var failureState = NewState();
            var failure = new IOException("actual copy endpoint failed");
            failureState.CaptureFailure = failure;
            Assert.True(ReferenceEquals(failure, Assert.Catch<IOException>(() => CompositionPlaybackProbe.CaptureMotionFrame(
                ProbeEvidenceState.Own, 6, new(new(76, 12, 204, 232), 1)))));
            Assert.Equal(1, failureState.ScreenCopies.Count);
        });
        Test("动效真实裁切：越界、反向、非法尺寸与坐标溢出在采屏前拒绝", () =>
        {
            foreach (var region in new[]
            {
                new MotionMarkerRegion(-1, 12, 204, 232), new MotionMarkerRegion(76, -1, 204, 232),
                new MotionMarkerRegion(76, 12, 1000, 232), new MotionMarkerRegion(76, 12, 204, 720),
                new MotionMarkerRegion(76, 12, 75, 232), new MotionMarkerRegion(76, 12, 204, 11)
            })
            {
                var state = NewState();
                Assert.Throws<ArgumentException>(() => CompositionPlaybackProbe.CaptureMotionFrame(
                    ProbeEvidenceState.Own, 7, new(region, 1)));
                Assert.Equal(0, state.ScreenCopies.Count);
            }
            Assert.Throws<ArgumentException>(() => MotionCaptureBounds.Create(0, 0, 0, 720, null));
            Assert.Throws<OverflowException>(() => MotionCaptureBounds.Create(int.MaxValue, 0, 1000, 720, new(1, 0, 2, 2)));
            Assert.Throws<OverflowException>(() => MotionCaptureBounds.Create(0, 0, int.MaxValue, int.MaxValue, null));
        });
        Test("实屏取样：本会话显示器关闭时在BitBlt前拒绝，变暗与未订阅照常取样", () =>
        {
            // 关屏后四个取样点照样落在本窗上；没有这条，读回的关屏前旧帧会被当成当前画面（2026-11-30 全量探针）。
            try
            {
                var state = NewState();
                state.Frames.Enqueue(new(1000, 720, new byte[1000 * 720 * 4]));
                ProbeDisplay.Observe(0);
                var error = Assert.Catch<InvalidOperationException>(() => CompositionPlaybackProbe.CaptureMotionFrame(
                    ProbeEvidenceState.Own, 8, null));
                Assert.Contains("显示器已关闭", error.Message);
                Assert.Equal(0, state.ScreenCopies.Count, "关屏时不得拷贝屏幕");
                Assert.Equal("关", ProbeDisplay.Describe());
                foreach (var (observed, described) in new[] { (2u, "变暗"), (1u, "开") })
                {
                    state = NewState();
                    state.Frames.Enqueue(new(1000, 720, new byte[1000 * 720 * 4]));
                    ProbeDisplay.Observe(observed);
                    Assert.Equal(described, ProbeDisplay.Describe());
                    Assert.True(CompositionPlaybackProbe.CaptureMotionFrame(ProbeEvidenceState.Own, 9, null).Pixels.Stable);
                    Assert.Equal(1, state.ScreenCopies.Count);
                }
                ProbeDisplay.Observe(7);
                Assert.Throws<InvalidOperationException>(ProbeDisplay.RequireOn);
            }
            finally { ProbeDisplay.Forget(); }
            Assert.Equal("未知", ProbeDisplay.Describe());
            Assert.Throws<InvalidOperationException>(ProbeDisplay.RequireOn);
        });
        Test("实屏取样：未声明的弹层挡住拍屏时失败，声明的弹层可拍", () =>
        {
            var dialog = new object();
            var menu = new object();
            var open = new[] { new ProbePopup(dialog, "AniBtScrapeDialog「AniBT 重新整理」") };
            var error = Assert.Catch<InvalidOperationException>(() => ProbeCaptureGuard.RequireOnlyPopups(open, new HashSet<object>()));
            Assert.Contains("AniBtScrapeDialog", error.Message);
            ProbeCaptureGuard.RequireOnlyPopups(open, new HashSet<object> { dialog });
            Assert.Throws<InvalidOperationException>(() => ProbeCaptureGuard.RequireOnlyPopups(
                [new ProbePopup(dialog, "AniBtScrapeDialog「AniBT 重新整理」"), new ProbePopup(menu, "MenuFlyout")],
                new HashSet<object> { dialog }));
        });
        Test("实屏拍屏守卫：岛尺寸和客户区不一致时失败", () =>
        {
            ProbeCaptureGuard.RequireIslandSize(1040, 800, 1040, 800);
            var error = Assert.Catch<InvalidOperationException>(() => ProbeCaptureGuard.RequireIslandSize(1040, 800, 1024, 792));
            Assert.Contains("客户区=1040x800", error.Message);
            Assert.Contains("岛=1024x792", error.Message);
        });
    }

    private static ProbeEvidenceState NewState()
    {
        var state = new ProbeEvidenceState();
        ProbeEvidenceNative.State = state;
        ProbeDisplay.Observe(1);
        return state;
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }

    private static object NewBuffers(int width, int height, int capacity)
    {
        var type = typeof(MotionScreenSampler).Assembly.GetType("Momoka.Shell.MotionFrameBuffers");
        Assert.NotNull(type, "连续采屏仍在真实时钟内为每一帧分配大数组，缺少有界预备帧");
        return Unwrap(() => Activator.CreateInstance(type!, System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic, null, [width, height, capacity], null)!);
    }

    private static Func<int, int, byte[]> BufferTake(object buffers)
    {
        var method = buffers.GetType().GetMethod("Take", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(method);
        return method!.CreateDelegate<Func<int, int, byte[]>>(buffers);
    }

    private static CompositionPlaybackProbe.MotionScreenFrame CaptureWithBuffers(MotionCaptureRegion region, object buffers, long at)
    {
        var method = typeof(CompositionPlaybackProbe).GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            .SingleOrDefault(value => value.Name == "CaptureMotionFrame" && value.GetParameters().Length == 4);
        Assert.NotNull(method, "真实采屏入口未接入可选预备帧");
        Assert.True(method!.GetParameters()[3].IsOptional, "其他采屏调用必须保留默认行为");
        return (CompositionPlaybackProbe.MotionScreenFrame)Unwrap(() => method.Invoke(null, [ProbeEvidenceState.Own, at, region, buffers])!);
    }

    private static object Unwrap(Func<object> invoke)
    {
        try { return invoke(); }
        catch (System.Reflection.TargetInvocationException error) when (error.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            throw;
        }
    }
}
