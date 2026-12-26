using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Momoka.Shell;

internal sealed partial class DualScreenProbe
{
    // 门禁脚本是唯一写入者。主屏只在窗口存活期间接单，每次配对仍独占一个子进程、作业和双向管道。
    private sealed partial class Dispatch(HashSet<string> primary, string directory, nint input, nint output)
    {
        private readonly object _gate = new();
        private bool _started;
        private bool _running;
        private long _end;

        internal static Dispatch Open(HashSet<string> primary, string directory)
        {
            // WinExe 没有控制台时也可能报告已重定向。开窗前核验句柄，且不让副屏继承管道写端而阻止门禁读到 EOF。
            var error = GetStdHandle(-12);
            if (Console.IsErrorRedirected && error != 0 && error != -1) Isolate(error);
            return new Dispatch(primary, directory, Isolate(GetStdHandle(-10)), Isolate(GetStdHandle(-11)));
        }

        internal void Start(string logDirectory, ulong displayId, ProbePartner? initial = null)
        {
            if (_started || directory != logDirectory) throw new InvalidOperationException("调度主屏重复就绪或日志目录不匹配");
            _started = true;
            _ = Task.Run(() => ListenAsync(displayId, initial));
        }

        internal void StopAccepting()
        {
            lock (_gate)
            {
                if (_end == 0) _end = Stopwatch.GetTimestamp();
            }
        }

        internal bool TryGrant(Stream pipe, byte[] message)
        {
            // 与关闭回调互斥，仅写入固定的 20 字节。任何写入异常都无法证明副屏没收到许可，不能退回重排。
            lock (_gate)
            {
                if (_end != 0) return false;
                pipe.Write(message);
                return true;
            }
        }

        // 在持有桌面互斥的原线程收尾。只等已接单的子进程和回执，绝不等待可能还在读标准输入的后台线程。
        internal void Finish()
        {
            StopAccepting();
            lock (_gate)
            {
                while (_running) Monitor.Wait(_gate);
            }
        }

        private async Task ListenAsync(ulong displayId, ProbePartner? initial)
        {
            try
            {
                // 自动拆分已有一份副屏检查。等它退出再复用屏幕，首份回执仍由原来的配对流程读取。
                while (initial is not null)
                {
                    lock (_gate)
                    {
                        if (_end != 0) return;
                        if (initial.ChildExited) break;
                    }
                    await Task.Delay(100);
                }
                using var reader = new StreamReader(new FileStream(new SafeFileHandle(input, ownsHandle: false), FileAccess.Read),
                    new UTF8Encoding(true, true), detectEncodingFromByteOrderMarks: false);
                using var writer = new StreamWriter(new FileStream(new SafeFileHandle(output, ownsHandle: false), FileAccess.Write),
                    Encoding.ASCII)
                { AutoFlush = true };
                var seen = new HashSet<Guid>();
                writer.WriteLine("MOMOKA-READY");
                while (ReadRequest(reader) is { } request)
                {
                    if (request.Split('|') is not [var key, var sections] || !Guid.TryParseExact(key, "N", out var id)
                        || id.ToString("N") != key || !seen.Add(id) || primary.Overlaps(ValidateSections(sections, secondary: true)))
                        throw new InvalidDataException("调度请求无效");

                    lock (_gate)
                    {
                        if (_end != 0) return;
                        writer.WriteLine($"MOMOKA-ACCEPT {key}");
                        _running = true;
                    }
                    try
                    {
                        var result = await ExecuteAsync(sections, displayId);
                        if (result is null)
                        {
                            writer.WriteLine($"MOMOKA-DECLINE {key}");
                            return;
                        }
                        writer.WriteLine($"MOMOKA-RESULT {key} {result}");
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            _running = false;
                            Monitor.PulseAll(_gate);
                        }
                    }
                }
            }
            catch (Exception error)
            {
                // 未获接单回执的请求由门禁脚本处理。调度通道异常不改变独立的主屏检查结果。
                Console.Error.WriteLine($"[失败] 副屏调度通道已关闭（{error.GetType().Name}）");
            }
        }

        private async Task<string?> ExecuteAsync(string sections, ulong displayId)
        {
            try
            {
                var timer = Stopwatch.StartNew();
                using var child = ProbePartner.Start(sections);
                var pair = new DualScreenProbe(child);
                // 只在主窗先关闭、确认从未发出许可时退单。离开 using 会先断开配对管道、回收作业并等子进程退出。
                if (!await pair.ExchangeAsync(displayId, this)) return null;
                var secondaryExit = child.WaitForExit(windowsReady: true);
                long end;
                lock (_gate) end = _end == 0 ? Stopwatch.GetTimestamp() : _end;
                return JsonSerializer.Serialize(new
                {
                    primaryPid = Environment.ProcessId,
                    secondaryPid = child.ProcessId,
                    secondaryDirectory = child.RunDirectory(child.ProcessId),
                    primaryDisplay = displayId.ToString(CultureInfo.InvariantCulture),
                    secondaryDisplay = pair._peerDisplay?.ToString(CultureInfo.InvariantCulture),
                    secondaryExit,
                    overlapMs = pair.OverlapMilliseconds(end),
                    executionMs = timer.ElapsedMilliseconds
                });
            }
            catch (Exception error)
            {
                return JsonSerializer.Serialize(new { error = error.GetType().Name });
            }
        }

        private static string? ReadRequest(TextReader reader)
        {
            Span<char> buffer = stackalloc char[256];
            for (var length = 0; length < buffer.Length; length++)
            {
                var c = reader.Read();
                if (c < 0) return null;
                if (c == '\n') return buffer[..(length > 0 && buffer[length - 1] == '\r' ? length - 1 : length)].ToString();
                if (c > 127) throw new InvalidDataException("调度请求必须为 ASCII");
                buffer[length] = (char)c;
            }
            throw new InvalidDataException("调度请求过长");
        }

        private static nint Isolate(nint handle)
        {
            if (handle == 0 || handle == -1 || !SetHandleInformation(handle, 1, 0)) // HANDLE_FLAG_INHERIT
                throw new IOException("调度通道缺失或无法隔离");
            return handle;
        }

        [LibraryImport("kernel32.dll")]
        private static partial nint GetStdHandle(int channel);

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetHandleInformation(nint handle, uint mask, uint flags);
    }
}
