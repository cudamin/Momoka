using System.Collections;
using System.Diagnostics;
using System.ComponentModel;
using System.Reflection;
using System.Net;
using System.Text.Json.Nodes;
using Momoka.Configuration;
using Momoka.Emby;
using Momoka.FnNas;
using Momoka.Infrastructure;
using Momoka.Shell.Services;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class FnNasRemovedFilesViewTests
{
    internal static int Run(string shellPath, string root)
    {
        var shell = new SettingsPageStateTests.ShellFixture(shellPath, root);
        foreach (var libraryFiles in new[] { false, true })
        {
            var name = libraryFiles ? "库文件" : "已移除文件";
            Test($"飞牛{name}连续下钻和原地重载都不丢父目录，目录栈只在成功后推进", () =>
            {
                using var state = new State(shell, libraryFiles);
                state.Load();
                state.ChildRows.Clear();
                state.ChildRows.Add(new JsonObject { ["guid"] = "nested", ["type"] = "Directory", ["path"] = "/nested" });
                state.Call("OpenAsync", state.Rows[0]!);
                var nested = state.Rows[0]!;
                state.ChildRows.Clear();
                state.Call("OpenAsync", nested);
                Assert.Equal("nested", state.Get<string>("FolderGuid"));
                if (libraryFiles) Assert.Equal(3, state.Get<int>("Depth"));
                state.Load();
                state.Call("BackAsync");
                Assert.Equal("folder", state.Get<string>("FolderGuid"));
                Assert.True(state.Get<bool>("CanGoBack"));
                state.Call("BackAsync");
                Assert.False(state.Get<bool>("CanGoBack"));
                Assert.True(state.Folders.SequenceEqual(["", "folder", "nested", "nested", "folder", ""]));
                Assert.Equal(0, state.Writes);
            });
            Test($"飞牛{name}失败返回不移动目录，撤权无读写，重新获权只重试一次", () =>
            {
                using var state = new State(shell, libraryFiles);
                var rows = state.Rows;
                state.Load();
                Assert.Equal("Collapsed", state.Get<object>("BackVisibility").ToString());
                if (libraryFiles)
                {
                    Assert.False(state.Get<bool>("CanDeleteRows"));
                    state.Call("DeleteAsync", rows[0]!, true);
                    Assert.Equal(0, state.Writes);
                }
                state.Call("OpenAsync", rows[0]!);
                Assert.True(ReferenceEquals(rows, state.Rows));
                var child = rows[0]!;
                var path = state.Get<string>("CurrentPath");
                Assert.Equal("/media/电影", path);
                Assert.True(state.Get<bool>("CanGoBack"));
                if (libraryFiles) Assert.True(state.Get<bool>("CanDeleteRows"));
                else state.Set("Selected", child);
                state.FailReads = true;
                state.Call("BackAsync");
                Assert.True(ReferenceEquals(child, rows[0]));
                Assert.Equal("folder", state.Get<string>("FolderGuid"));
                Assert.Equal(path, state.Get<string>("CurrentPath"));
                Assert.Equal("读取上级文件夹失败", state.Get<string>("NoticeTitle"));
                var reads = state.Reads;
                state.ChangePermission(false);
                state.Call("BackAsync");
                if (libraryFiles) state.Call("ReAddAsync", child);
                else state.Call("RestoreSelectedAsync", true);
                Assert.Equal(reads, state.Reads);
                Assert.Equal(0, state.Writes);
                state.FailReads = false;
                state.ChangePermission(true);
                state.Call("BackAsync");
                Assert.Equal(reads + 1, state.Reads);
                Assert.Null(state.Get<object?>("FolderGuid"));
                Assert.False(state.Get<bool>("CanGoBack"));
                Assert.False(state.Get<bool>("NoticeOpen"));
                Assert.Equal("媒体库根目录", state.Get<string>("CurrentPath"));
                if (!libraryFiles) Assert.Null(state.Get<object?>("Selected"));
                state.Call("BackAsync");
                Assert.Equal(reads + 1, state.Reads);
            });
            foreach (var outcome in new[] { "success", "refresh", "cancel" })
                Test($"飞牛{name}恢复 {outcome}，重入和旧行重试均不重发", () =>
                {
                    using var state = new State(shell, libraryFiles);
                    state.Load();
                    state.Call("OpenAsync", state.Rows[0]!);
                    var row = state.Rows[0]!;
                    void Restore()
                    {
                        if (libraryFiles) state.Call("ReAddAsync", row);
                        else
                        {
                            state.Set("Selected", row);
                            state.Call("RestoreSelectedAsync", true);
                        }
                    }
                    state.FailAfterWrite = outcome == "refresh";
                    state.OnWriteCompleted = () =>
                    {
                        state.OnWriteCompleted = null;
                        Restore();
                        if (outcome == "cancel") state.Cancel();
                    };
                    var reads = state.Reads;
                    Restore();
                    Assert.Equal(1, state.Writes);
                    Assert.Equal(reads + (outcome == "cancel" ? 0 : 1), state.Reads);
                    Assert.Equal(0, state.Rows.Count);
                    if (!libraryFiles) Assert.Null(state.Get<object?>("Selected"));
                    if (outcome == "cancel") Assert.False(state.Get<bool>("NoticeOpen"));
                    else
                    {
                        Assert.True(state.Get<bool>("NoticeOpen"));
                        Assert.Equal(outcome == "refresh" ? "已提交恢复，但刷新失败" : libraryFiles ? "已重新加入媒体库" : "已提交恢复",
                            state.Get<string>("NoticeTitle"));
                        Assert.Equal(outcome == "refresh" ? "Warning" : "Success", state.Get<object>("NoticeSeverity").ToString());
                    }
                    Restore();
                    state.FailAfterWrite = false;
                    state.Load();
                    Assert.Equal(1, state.Writes);
                    Assert.Equal(0, state.Rows.Count);
                });
            Test($"飞牛{name}从有内容到空目录再返回，绑定收到最终可见性", () =>
            {
                using var state = new State(shell, libraryFiles);
                state.ChildRows[0]!["blacked"] = 0;
                var shown = new List<string?>();
                void Changed(object? sender, PropertyChangedEventArgs args)
                {
                    if (args.PropertyName == "EmptyVisibility") shown.Add(state.Get<object>("EmptyVisibility").ToString());
                }
                state.Notifications.PropertyChanged += Changed;
                try
                {
                    state.Load();
                    Assert.Equal(1, state.Rows.Count);
                    shown.Clear();
                    state.Call("OpenAsync", state.Rows[0]!);
                    Assert.Equal("folder", state.Get<string>("FolderGuid"));
                    Assert.Equal(libraryFiles ? 1 : 0, state.Rows.Count);
                    Assert.Equal(libraryFiles ? "Collapsed" : "Visible", shown.LastOrDefault(), name);
                    state.ChildRows.Clear();
                    shown.Clear();
                    state.Load();
                    Assert.Equal(0, state.Rows.Count);
                    Assert.Equal("Visible", shown.LastOrDefault(), name);
                    shown.Clear();
                    state.Call("BackAsync");
                    Assert.Null(state.Get<object?>("FolderGuid"));
                    Assert.Equal(1, state.Rows.Count);
                    Assert.Equal("Collapsed", shown.LastOrDefault(), name);
                    Assert.Equal(0, state.Writes);
                }
                finally { state.Notifications.PropertyChanged -= Changed; }
            });
        }
        Test("飞牛恢复VM：根到目录只展示导航和移除行，取消零写", () =>
        {
            using var state = new State(shell);
            state.Load();
            var folder = state.Rows[0]!;
            state.Call("OpenAsync", folder);
            Assert.Equal("folder", state.Get<string>("FolderGuid"));
            Assert.Equal(1, state.Rows.Count);
            state.Set("Selected", state.Rows[0]!);
            state.Call("RestoreSelectedAsync", false);
            Assert.Equal(0, state.Writes);
            Assert.Equal(1, state.Rows.Count);
        });
        Test("飞牛恢复VM：确认成功后刷新503保留完成状态，点击旧项不重发且显式刷新只读", () =>
        {
            using var state = new State(shell);
            state.Load();
            state.Call("OpenAsync", state.Rows[0]!);
            state.Set("Selected", state.Rows[0]!);
            state.FailAfterWrite = true;
            state.Call("RestoreSelectedAsync", true);
            Assert.Equal(1, state.Writes);
            Assert.Equal(0, state.Rows.Count);
            Assert.False(state.Get<bool>("CanRestore"));
            Assert.Contains("已提交恢复", state.Get<string>("NoticeTitle"));
            state.Call("RestoreSelectedAsync", true);
            Assert.Equal(1, state.Writes);
            state.FailAfterWrite = false;
            state.Load();
            Assert.Equal(1, state.Writes);
        });
        Test("飞牛恢复VM：来源失效后不读取和写入，内容隐藏", () =>
        {
            using var state = new State(shell);
            state.Load();
            var reads = state.Reads;
            state.Scope.IdentityState.Lifetime.Cancel();
            state.Load();
            Assert.Equal(reads, state.Reads);
            Assert.Equal("Collapsed", state.Get<object>("ContentVisibility").ToString());
            Assert.Equal(0, state.Writes);
        });
        Test("飞牛恢复VM：管理员降级立即隐藏，恢复权限后保留目录再只读", () =>
        {
            using var state = new State(shell);
            state.Load();
            state.Call("OpenAsync", state.Rows[0]!);
            state.ChangePermission(false);
            Assert.Equal("Collapsed", state.Get<object>("ContentVisibility").ToString());
            Assert.False(state.Get<bool>("CanRestore"));
            var reads = state.Reads;
            state.Load();
            Assert.Equal(reads, state.Reads);
            state.ChangePermission(true);
            state.Load();
            Assert.Equal("folder", state.Get<string>("FolderGuid"));
            Assert.Equal("Visible", state.Get<object>("ContentVisibility").ToString());
            Assert.Equal(0, state.Writes);
        });
        Test("飞牛恢复VM：目录读取失败不提交新导航，旧目录与返回栈保持", () =>
        {
            using var state = new State(shell);
            state.Load();
            state.FailReads = true;
            state.Call("OpenAsync", state.Rows[0]!);
            Assert.Null(state.Get<object?>("FolderGuid"));
            Assert.False(state.Get<bool>("CanGoBack"));
            Assert.Equal("媒体库根目录", state.Get<string>("CurrentPath"));
        });
        Test("飞牛恢复VM：完整确认正文后离页保留已确认行移除，后续不补读", () =>
        {
            using var state = new State(shell);
            state.Load();
            state.Call("OpenAsync", state.Rows[0]!);
            state.Set("Selected", state.Rows[0]!);
            var reads = state.Reads;
            state.OnWriteCompleted = state.Cancel;
            state.Call("RestoreSelectedAsync", true);
            Assert.Equal(1, state.Writes);
            Assert.Equal(0, state.Rows.Count);
            Assert.False(state.Get<bool>("NoticeOpen"));
            Assert.Equal(reads, state.Reads);
            Assert.Equal("Collapsed", state.Get<object>("ContentVisibility").ToString());
        });
        Test("飞牛目录架构说明与实际的共用浏览、分开操作和恢复边界一致", () =>
        {
            var doc = File.ReadAllText(Path.Combine(root, "docs", "架构总览.md"));
            Assert.Contains("FnNasDirectoryViewModel.cs", doc);
            Assert.Contains("读取成功后才改变目录栈", doc);
            var removed = shell.NewRow("FnNasRemovedFilesViewModel");
            var files = shell.NewRow("FnNasLibraryFilesViewModel");
            using var removedLifetime = (IDisposable)removed;
            using var filesLifetime = (IDisposable)files;
            var common = files.GetType().BaseType;
            Assert.Equal("FnNasDirectoryViewModel", common?.Name);
            Assert.Equal(common, removed.GetType().BaseType);
            const BindingFlags actions = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            foreach (var name in new[] { "DeleteAsync", "ScanAsync", "UnscrapAsync", "RescrapAsync" })
            {
                Assert.NotNull(files.GetType().GetMethod(name, actions));
                Assert.Null(removed.GetType().GetMethod(name, actions));
            }
        });
        Test("飞牛库文件批量目录读取时只在可操作性改变后重画完整行", () =>
        {
            using var state = new State(shell, libraryFiles: true);
            state.Load();
            const int count = 240;
            state.ChildRows.Clear();
            for (var i = 0; i < count; i++)
                state.ChildRows.Add(new JsonObject { ["guid"] = "m" + i, ["file_name"] = i + ".mkv", ["type"] = "Movie", ["path"] = "/dir/" + i });
            var dialog = File.ReadAllText(Path.Combine(root, "src", "Momoka.Shell", "Views", "FnNasLibraryFilesDialog.xaml.cs"));
            var rows = state.Rows;
            var redraws = 0;
            var built = 0;
            void OnRefresh()
            {
                redraws++;
                built += rows.Count;
            }
            Assert.Contains("if (args.PropertyName == nameof(FnNasLibraryFilesViewModel.CanUse)) RefreshRows();", dialog);
            Assert.Contains("Files.Items.RemoveAt(args.OldStartingIndex)", dialog);
            Assert.DoesNotContain("ViewModel.Entries.CollectionChanged += (_, _) => RefreshRows()", dialog);
            Assert.Equal(1, dialog.Split("RefreshRows();", StringSplitOptions.None).Length - 1);
            state.Notifications.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == "CanUse") OnRefresh();
            };
            var bytes = GC.GetTotalAllocatedBytes(true);
            var start = Stopwatch.GetTimestamp();
            state.Call("OpenAsync", rows[0]!);
            var elapsed = Stopwatch.GetElapsedTime(start);
            var allocated = GC.GetTotalAllocatedBytes(true) - bytes;
            Console.WriteLine($"    目录 {rows.Count} 项，触发刷新 {redraws} 次，遍历行 {built} 次，视图模型 {elapsed.TotalMilliseconds:F2} ms，进程分配 {allocated} 字节");
            Assert.True(ReferenceEquals(rows, state.Rows));
            Assert.Equal(count, rows.Count);
            Assert.Equal(2, state.Reads);
            Assert.Equal(0, state.Writes);
            Assert.True(redraws <= 2 && built == count + 1, "目录追加逐行引发全量重建或未刷新完整新目录");
        });
        return TestHarness.Run();
    }

    private sealed class State : IDisposable
    {
        private static readonly BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly SettingsPageStateTests.ShellFixture _shell;
        private readonly object _vm;
        private readonly EmbySession _session;
        internal EmbySessionScope Scope { get; }
        internal IList Rows => _shell.List(_vm, "Entries");
        internal int Writes { get; private set; }
        internal int Reads { get; private set; }
        internal List<string> Folders { get; } = [];
        internal bool FailAfterWrite { get; set; }
        internal bool FailReads { get; set; }
        internal Action? OnWriteCompleted { get; set; }
        internal INotifyPropertyChanged Notifications => (INotifyPropertyChanged)_vm;
        internal JsonArray ChildRows { get; } = new(new JsonObject
        {
            ["guid"] = "movie",
            ["media_guid"] = "file",
            ["file_name"] = "a.mkv",
            ["type"] = "Movie",
            ["path"] = "/media/电影/a.mkv",
            ["blacked"] = 1
        });
        internal State(SettingsPageStateTests.ShellFixture shell, bool libraryFiles = false)
        {
            _shell = shell;
            var device = new DeviceIdentity("fixture", "fixture", "fixture", "0");
            _session = new(new AppSettings(), new SettingsStore(new AppPaths(Path.Combine(Path.GetTempPath(), "recover|no-IO")), new NoSecrets()),
                new CredentialVault(new NoSecrets()), device, new Handler(this));
            var http = (EmbyHttp)typeof(EmbySession).GetField("_http", Members)!.GetValue(_session)!;
            var connection = new EmbyConnection(new Uri("https://restore.invalid/v/"), "placeholder", "user", "user", "server", device)
            { ServerKind = MediaServerKind.FnNas, IsAdministrator = true };
            Scope = new(_session, new(new EmbyClient(http, connection), new ServerProfile { Id = "server", ServerKind = MediaServerKind.FnNas }, new AccountProfile { Id = "user" }));
            ((Dictionary<string, EmbySessionScope>)typeof(EmbySession).GetField("_sources", Members)!.GetValue(_session)!).Add(Scope.Key, Scope);
            typeof(EmbySession).GetField("_current", Members)!.SetValue(_session, Scope);
            _vm = shell.NewRow(libraryFiles ? "FnNasLibraryFilesViewModel" : "FnNasRemovedFilesViewModel");
            // Instantiate the actual Shell service to match its loaded assembly's type identity.
            var service = Activator.CreateInstance(_vm.GetType().Assembly.GetType("Momoka.Shell.Services.FnNasLibraryRemovalService", true)!, new RemovedMedia())!;
            if (libraryFiles) shell.Invoke(_vm, "AttachFiles", _session, Scope.Key, service, "library", false);
            else shell.Invoke(_vm, "AttachDirectory", _session, Scope.Key, service, "library");
        }
        internal T Get<T>(string name) => _shell.Get<T>(_vm, name);
        internal void Set(string name, object value) => _shell.Set(_vm, name, value);
        internal void Load() => Call("ReloadAsync");
        internal void Cancel() => _shell.Invoke(_vm, "Cancel");
        internal void ChangePermission(bool allowed)
        {
            _session.ReplaceClient(Scope, Scope.IdentityState.Client.Connection with { IsAdministrator = allowed });
            typeof(EmbySession).GetMethod("NotifyPermissionsChanged", Members)!.Invoke(_session, [Scope]);
        }
        internal void Call(string method, params object[] args) => ((Task)_shell.Invoke(_vm, method, args)!).GetAwaiter().GetResult();
        public void Dispose() { ((IDisposable)_vm).Dispose(); _session.Dispose(); }
        private sealed class Handler(State state) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                if (request.Method == HttpMethod.Post)
                {
                    state.Writes++;
                    if (state.OnWriteCompleted is { } complete)
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new CompletingStream(complete)) });
                    return Task.FromResult(Reply(null));
                }
                if (request.RequestUri!.AbsolutePath.EndsWith("/user/info", StringComparison.Ordinal))
                    return Task.FromResult(Reply(new JsonObject { ["is_admin"] = 1 }));
                state.Reads++;
                if (state.FailReads || state.Writes > 0 && state.FailAfterWrite) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                var folder = request.RequestUri.Query.TrimStart('?').Split('&')
                    .SingleOrDefault(part => part.StartsWith("fv_guid=", StringComparison.Ordinal));
                state.Folders.Add(folder?["fv_guid=".Length..] ?? "");
                var child = folder is not null;
                return Task.FromResult(Reply(new JsonObject
                {
                    ["mdb_name"] = "电影",
                    ["dir"] = child ? "/media/电影" : "",
                    ["jump_list"] = new JsonArray(),
                    ["list"] = child ? state.ChildRows.DeepClone()
                        : new JsonArray(new JsonObject { ["guid"] = "folder", ["file_name"] = "电影", ["type"] = "Directory", ["path"] = "/media/电影", ["blacked"] = 0 })
                }));
            }
            private static HttpResponseMessage Reply(JsonNode? value) => new(HttpStatusCode.OK)
            { Content = new StringContent(new JsonObject { ["code"] = 0, ["data"] = value }.ToJsonString()) };
        }
        private sealed class CompletingStream(Action completed) : MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"code\":0,\"data\":null}"))
        {
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                var count = Read(buffer.Span);
                if (count == 0) completed();
                return ValueTask.FromResult(count);
            }
        }
        private sealed class NoSecrets : ISecretProtector
        {
            public string Protect(string plaintext) => throw new AssertionException("禁止凭据IO");
            public string Unprotect(string protectedText) => throw new AssertionException("禁止凭据IO");
        }
    }
}
