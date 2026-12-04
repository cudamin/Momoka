using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotTransferSubmissionTests
{
    public static void Register()
    {
        Test("整理预览：按原记录读取官方裸文件数组，生成可确认预览且零写入", () =>
        {
            using var fixture = new TransferSubmissionFixture();
            fixture.Transport.StorageListReply = """[{"storage":"local","type":"file","path":"/downloads/source.mkv"}]""";

            var preview = fixture.Preview(resolveHistoryFiles: true);

            Assert.Equal("/downloads/source.mkv", preview.Result.Items.Single().Source);
            Assert.Equal("/library/new.mkv", preview.Result.Items.Single().Target);
            Assert.Equal(1L, fixture.Transport.LastBody.GetProperty("logid").GetInt64());
            Assert.Equal(1, fixture.Transport.StorageListReads);
            Assert.Equal(1, fixture.Transport.Previews);
            Assert.Equal(0, fixture.Transport.Writes);
        });
        Test("整理预览：文件查询明确失败时，即使正文带有匹配文件也停止", () =>
        {
            using var fixture = new TransferSubmissionFixture();
            fixture.Transport.StorageListReply = """
                {"success":false,"data":[{"storage":"local","type":"file","path":"/downloads/source.mkv"}]}
                """;

            var error = Assert.Catch<MoviePilotException>(() => fixture.Preview(resolveHistoryFiles: true));

            Assert.Contains("看不到这个文件", error.Message);
            Assert.Equal(1, fixture.Transport.StorageListReads);
            Assert.Equal(0, fixture.Transport.Previews);
            Assert.Equal(0, fixture.Transport.Writes);
        });
        Test("整理回执：顶层成功、逐项状态未知时需核对且同一预览不重发", () =>
        {
            using var fixture = new TransferSubmissionFixture();
            var preview = fixture.Preview();
            fixture.Transport.Failure = "write-unknown-state";
            var result = fixture.Submit(preview);
            Assert.False(result.Success);
            Assert.Contains("不要整批重试", result.Message);
            Assert.Equal("状态未确认", result.Items.Single().Status);
            Assert.Throws<MoviePilotTransferBlockedException>(() => fixture.Submit(preview));
            Assert.Equal(1, fixture.Transport.Writes);
        });
        foreach (var (state, itemSuccess, rowStatus, counts) in new[]
        {
            ("completed", false, "状态未确认", "已完成 0，已接收 0，已跳过 0，失败或待处理 1"),
            ("accepted", false, "状态未确认", "已完成 0，已接收 0，已跳过 0，失败或待处理 1"),
            ("skipped", false, "已跳过", "已完成 0，已接收 0，已跳过 1，失败或待处理 0"),
            ("retry_wait", true, "等待重试", "已完成 0，已接收 0，已跳过 0，失败或待处理 1")
        })
        {
            Test("整理回执：逐项状态与汇总一致 " + state, () =>
            {
                using var fixture = new TransferSubmissionFixture();
                var preview = fixture.Preview();
                fixture.Transport.WriteReceipt = JsonSerializer.Serialize(new
                {
                    success = state != "skipped",
                    data = new { items = new[] { new { source = "/downloads/source.mkv", state, success = itemSuccess } } }
                });

                var result = fixture.Submit(preview);

                Assert.False(result.Success);
                Assert.Equal(rowStatus, result.Items.Single().Status);
                Assert.Equal(counts, result.Summary);
                Assert.Contains("不要整批重试", result.Message);
                Assert.Throws<MoviePilotTransferBlockedException>(() => fixture.Submit(preview));
                Assert.Equal(1, fixture.Transport.Writes);
            });
        }
        foreach (var background in new[] { false, true })
            Test("整理清理范围：预览后新增同源另一目标历史必须阻止 " + background, () =>
            {
                using var fixture = new TransferSubmissionFixture();
                var preview = fixture.Preview();
                fixture.Transport.OtherSourceHistory = true;
                Assert.Throws<MoviePilotTransferBlockedException>(() => fixture.Submit(preview, background: background));
                Assert.Equal(0, fixture.Transport.Writes);
                Assert.False(preview.CanSubmit);
            });
        Test("整理清理范围：已知同源另一目标不能生成可确认预览", () =>
        {
            using var fixture = new TransferSubmissionFixture();
            fixture.Transport.OtherSourceHistory = true;
            Assert.Throws<MoviePilotTransferBlockedException>(() => fixture.Preview());
            Assert.Equal(0, fixture.Transport.Writes);
        });
        foreach (var type in new[] { "dir", "" })
            Test("整理清理范围：旧目标类型不能授权文件清理 " + type, () =>
            {
                using var fixture = new TransferSubmissionFixture();
                fixture.Transport.TargetType = type;
                Assert.Throws<MoviePilotTransferBlockedException>(() => fixture.Preview());
                Assert.Equal(0, fixture.Transport.Writes);
                fixture.Transport.TargetType = "file";
                fixture.Submit(fixture.Preview());
                Assert.Equal(1, fixture.Transport.Writes, "前置拒绝未写，恢复真实文件后允许新确认");
            });
        Test("整理清理范围：预览后旧目标变目录必须零写", () =>
        {
            using var fixture = new TransferSubmissionFixture();
            var preview = fixture.Preview();
            fixture.Transport.TargetType = "dir";
            Assert.Throws<MoviePilotTransferBlockedException>(() => fixture.Submit(preview));
            Assert.Equal(0, fixture.Transport.Writes);
        });
        foreach (var failure in new[] { "history-404", "history-json", "history-schema", "history-timeout", "history-500", "dependency-404" })
        {
            Test("整理提交前：" + failure + " 明确未写且预览不可复用", () =>
            {
                using var fixture = new TransferSubmissionFixture();
                var preview = fixture.Preview();
                fixture.Transport.Failure = failure;
                var error = Assert.Catch<MoviePilotTransferBlockedException>(() => fixture.Submit(preview));
                Assert.NotNull(error.InnerException, "保留只读失败原因，不丢失诊断出处");
                if (error.InnerException is MoviePilotException cause) Assert.Equal(cause.Status, error.Status);
                Assert.Equal(0, fixture.Transport.Writes);
                Assert.False(preview.CanSubmit, "消费过的旧预览不能解除后重用");
                var reads = fixture.Transport.Reads;
                Assert.Throws<MoviePilotTransferBlockedException>(() => fixture.Submit(preview));
                Assert.Equal(reads, fixture.Transport.Reads, "旧预览必须在再次核验前拒绝");
                fixture.Transport.Failure = "";
                var fresh = fixture.Preview();
                Assert.True(fresh.CanSubmit);
                fixture.Submit(fresh);
                Assert.Equal(1, fixture.Transport.Writes, "未写失败不留下不可解除的操作账本");
                Assert.Equal(0, fixture.Transport.LoginRequests);
            });
        }
        foreach (var failure in new[] { "history-changed", "dependency-present" })
        {
            Test("整理提交前：原记录或软链接变化仍拦截 " + failure, () =>
            {
                using var fixture = new TransferSubmissionFixture();
                var preview = fixture.Preview();
                fixture.Transport.Failure = failure;
                Assert.Throws<MoviePilotTransferBlockedException>(() => fixture.Submit(preview));
                Assert.Equal(0, fixture.Transport.Writes);
                Assert.False(preview.CanSubmit);
            });
        }
        foreach (var failure in new[] { "write-lost", "write-canceled", "write-json" })
        {
            Test("整理提交后：" + failure + " 保留不明状态和跨预览防重", () =>
            {
                using var fixture = new TransferSubmissionFixture();
                var preview = fixture.Preview();
                fixture.Transport.Failure = failure;
                Assert.Throws<MoviePilotOperationUncertainException>(() => fixture.Submit(preview));
                Assert.Equal(1, fixture.Transport.Writes);
                Assert.False(preview.CanSubmit);
                fixture.Transport.Failure = "";
                var next = fixture.Preview();
                Assert.Throws<MoviePilotOperationBlockedException>(() => fixture.Submit(next));
                Assert.Equal(1, fixture.Transport.Writes, "重新预览不能解除已经发出请求的不明账本");
            });
        }
        foreach (var failure in new[] { "write-rejected", "write-500" })
        {
            Test("整理提交后：明确拒绝与服务错误不误标提交前 " + failure, () =>
            {
                using var fixture = new TransferSubmissionFixture();
                var preview = fixture.Preview();
                fixture.Transport.Failure = failure;
                var error = Assert.Catch<MoviePilotException>(() => fixture.Submit(preview));
                Assert.False(error is MoviePilotTransferBlockedException);
                Assert.Equal(1, fixture.Transport.Writes);
                if (failure == "write-rejected") Assert.Equal(HttpStatusCode.NotFound, error.Status);
                else Assert.True(error is MoviePilotOperationUncertainException);
            });
        }
        Test("整理提交前：调用方先取消仍保留取消类型且零写", () =>
        {
            using var fixture = new TransferSubmissionFixture();
            var preview = fixture.Preview();
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => fixture.Submit(preview, cancel.Token));
            Assert.Equal(0, fixture.Transport.Writes);
        });
        Test("整理提交前：只读期间取消与写后取消不混同", () =>
        {
            using var fixture = new TransferSubmissionFixture();
            var preview = fixture.Preview();
            using var cancel = new CancellationTokenSource();
            fixture.Transport.OnHistoryRead = cancel.Cancel;
            Assert.Throws<OperationCanceledException>(() => fixture.Submit(preview, cancel.Token));
            Assert.Equal(0, fixture.Transport.Writes);
            Assert.False(preview.CanSubmit);
        });
        Test("整理提交前：配置期间改变取消旧核验且不发请求", () =>
        {
            using var fixture = new TransferSubmissionFixture();
            var preview = fixture.Preview();
            fixture.Transport.OnHistoryRead = () => fixture.Settings.MoviePilot.Enabled = false;
            Assert.Throws<OperationCanceledException>(() => fixture.Submit(preview));
            Assert.Equal(0, fixture.Transport.Writes);
        });
        foreach (var background in new[] { false, true })
        {
            Test("整理正常提交：实际写一次并保留后台参数 " + background, () =>
            {
                using var fixture = new TransferSubmissionFixture();
                var preview = fixture.Preview();
                var result = fixture.Submit(preview, background: background);
                Assert.True(result.Success);
                Assert.Equal(1, fixture.Transport.Writes);
                Assert.Equal(background, fixture.Transport.LastBackground);
                Assert.False(preview.CanSubmit);
                Assert.Equal(0, fixture.Transport.LoginRequests);
            });
        }
    }
}

/// <summary>真实服务，匿名内存会话；绝不调用登录或密文保护器。</summary>
internal sealed class TransferSubmissionFixture : IDisposable
{
    public AppSettings Settings { get; } = new();
    public TransferSubmissionTransport Transport { get; } = new();
    private readonly MoviePilotClient _client;
    public MoviePilotService Service { get; }

    public TransferSubmissionFixture()
    {
        Settings.MoviePilot.Enabled = true;
        Settings.MoviePilot.Url = "http://192.0.2.10:3001";
        Settings.MoviePilot.Username = "anonymous-fixture";
        Settings.MoviePilot.ProtectedPassword = "not-a-secret-fixture";
        _client = new MoviePilotClient(Transport);
        Service = new MoviePilotService(_client, new MoviePilotCredentials(new RejectSecretAccess()), Settings);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var identity = typeof(MoviePilotService).GetMethod("CaptureIdentity", flags)!.Invoke(Service, null)!;
        var sessionType = typeof(MoviePilotService).GetNestedType("CachedSession", BindingFlags.NonPublic)!;
        var session = Activator.CreateInstance(sessionType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [identity, new MoviePilotSession(new Uri("http://192.0.2.10:3001/"), "anonymous-token", "anonymous-fixture", true)], null);
        typeof(MoviePilotService).GetField("_session", flags)!.SetValue(Service, session);
        typeof(MoviePilotService).GetField("_availableIdentity", flags)!.SetValue(Service, identity);
    }

    public MoviePilotTransferHistory History() => Complete(Service.FindTransferHistoriesAsync("Original", CancellationToken.None)).Single(history => history.Id == 1);

    public MoviePilotTransferPreview Preview(bool resolveHistoryFiles = false)
    {
        var history = History();
        var request = new MoviePilotTransferRequest
        {
            Files = [new("source", history.TargetPath)],
            Histories = [history],
            TargetStorage = "local",
            TargetPath = "/library",
            TransferType = "softlink",
            MediaSource = "themoviedb",
            MediaId = "1",
            Type = MoviePilotTransferRequest.TypeMovie,
            Reorganize = true
        };
        var files = resolveHistoryFiles
            ? Complete(Service.TransferHistoryFilesAsync(request, CancellationToken.None))
            : [history.TransferFile];
        var preview = Complete(Service.TransferPreviewAsync(request, files, CancellationToken.None));
        Assert.True(preview.CanSubmit, "夹具必须产生路径匹配且可提交的真实预览");
        return preview;
    }

    public MoviePilotTransferResult Submit(MoviePilotTransferPreview preview, CancellationToken cancellationToken = default,
        bool background = false) => Complete(Service.TransferSubmitAsync(preview, background, cancellationToken));

    // The in-memory handler completes immediately. Never block a continuation or use a timeout to wash green.
    public static T Complete<T>(Task<T> task)
    {
        Complete((Task)task);
        return task.Result;
    }

    public static void Complete(Task task)
    {
        if (!task.IsCompleted) throw new AssertionException("匿名内存夹具的任务未同步完成，不能拿阻塞等待掩盖调度变化");
        if (task.IsCanceled) throw new TaskCanceledException(task);
        if (task.Exception is { } error) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException!).Throw();
    }

    public void Dispose()
    {
        Service.Dispose();
        _client.Dispose();
        Transport.Dispose();
    }

    private sealed class RejectSecretAccess : ISecretProtector
    {
        public string Protect(string plainText) => throw new AssertionException("夹具不得保护真实或占位凭据");
        public string Unprotect(string cipherText) => throw new AssertionException("夹具不得解开凭据或进入登录");
    }
}

internal sealed class TransferSubmissionTransport : HttpMessageHandler
{
    public string Failure { get; set; } = "";
    public string? WriteReceipt { get; set; }
    public string? StorageListReply { get; set; }
    public bool SensitiveOptions { get; set; }
    public bool MultipleStorages { get; set; }
    public string MatchedStorage { get; set; } = "local";
    public string PreviewSourceStorage { get; set; } = "local";
    public JsonElement LastMatch { get; private set; }
    public bool DuplicateHistory { get; set; }
    public bool OtherSourceHistory { get; set; }
    public string TargetType { get; set; } = "file";
    public Action? OnHistoryRead { get; set; }
    public int Reads { get; private set; }
    public int StorageListReads { get; private set; }
    public int Previews { get; private set; }
    public int Writes { get; private set; }
    public int LoginRequests { get; private set; }
    public bool LastBackground { get; private set; }
    public JsonElement LastBody { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri ?? throw new AssertionException("夹具需要明确请求地址");
        cancellationToken.ThrowIfCancellationRequested();
        if (url.AbsolutePath.Contains("login", StringComparison.Ordinal))
        {
            LoginRequests++;
            throw new AssertionException("本夹具禁止登录；匿名内存会话必须已注入");
        }
        if (url.AbsolutePath == "/api/v1/history/transfer")
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Reads++;
            OnHistoryRead?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            var dependency = Uri.UnescapeDataString(url.Query).Contains("title=/library/original.mkv", StringComparison.Ordinal);
            if (Failure == "history-404" || Failure == "dependency-404" && dependency) return Reply("missing", HttpStatusCode.NotFound);
            if (Failure == "history-json") return Reply("{");
            if (Failure == "history-schema") return Reply("{\"success\":true,\"data\":{\"list\":[]}}");
            if (Failure == "history-500") return Reply("server-error", HttpStatusCode.InternalServerError);
            if (Failure == "history-timeout") throw new HttpRequestException("anonymous fixture read interrupted");
            var history = HistoryJson(changed: Failure == "history-changed");
            if (TargetType != "file")
                history = history.Replace("\"dest_fileitem\":{\"storage\":\"local\",\"type\":\"file\"",
                    "\"dest_fileitem\":{\"storage\":\"local\",\"type\":\"" + TargetType + "\"", StringComparison.Ordinal);
            if (OtherSourceHistory)
                return Reply("{\"success\":true,\"data\":{\"total\":2,\"list\":[" + history + "," +
                    history.Replace("\"id\":1,", "\"id\":2,", StringComparison.Ordinal)
                        .Replace("/library/original.mkv", "/library/other-unconfirmed.mkv", StringComparison.Ordinal) + "]}}");
            if (DuplicateHistory)
                return Reply("{\"success\":true,\"data\":{\"total\":2,\"list\":[" + history + "," +
                    history.Replace("\"id\":1,", "\"id\":2,", StringComparison.Ordinal) + "]}}");
            return Reply("{\"success\":true,\"data\":{\"total\":" + (Failure == "dependency-present" && dependency ? "2" : "1") +
                ",\"list\":[" + history + (Failure == "dependency-present" && dependency ? "," + HistoryJson(dependent: true) : "") + "]}}");
        }
        if (url.AbsolutePath == "/api/v1/storage/options")
        {
            if (Failure == "options-500") return Reply("server-error", HttpStatusCode.InternalServerError);
            if (MultipleStorages) return Reply("""
                [{"id":"local","name":"本地","type":"local"},
                 {"id":"storage-alfa","name":"影视甲","type":"smb"},
                 {"id":"storage-bravo","name":"影视乙","type":"smb"}]
                """);
            if (SensitiveOptions) return Reply("""
                {"success":true,"data":[{"name":"本地","type":"local"},
                 {"name":"api_token=test-private-q006","type":"fixture-cloud"}]}
                """);
            return Reply("""{"success":true,"data":[{"name":"本地","type":"local"}]}""");
        }
        if (url.AbsolutePath == "/api/v1/storage/directories" && MultipleStorages)
            return Reply("""
                [{"library_storage":"smb","library_path":"/library","transfer_type":"copy","library_category_folder":true},
                 {"library_storage":"storage-bravo","library_path":"/library","transfer_type":"copy","scraping":true,"library_type_folder":true}]
                """);
        if (url.AbsolutePath == "/api/v1/storage/directories")
            return SensitiveOptions ? Reply("""
                {"success":true,"data":[
                  {"library_storage":"fixture-cloud","library_path":"cloud/series","transfer_type":"copy"},
                  {"library_storage":"fixture-cloud","library_path":"cloud/token=test-private-q006"},
                  {"library_storage":"token=test-private-q006","library_path":"cloud/unlisted","transfer_type":"copy"}]}
                """) : Reply("""{"success":true,"data":[{"library_storage":"local","library_path":"/library","transfer_type":"softlink","scraping":true,"library_type_folder":true,"library_category_folder":false}]}""");
        if (url.AbsolutePath == "/api/v1/media/source")
            return Reply("""{"success":true,"data":[{"name":"TheMovieDb","media_source":"themoviedb","media_types":["电影","电视剧"]},{"name":"豆瓣","media_source":"douban","media_types":["电影","电视剧"]}]}""");
        if (url.AbsolutePath == "/api/v1/system/global/user")
            return Reply("""{"success":true,"data":{"RECOGNIZE_SOURCE":"douban"}}""");
        if (url.AbsolutePath == "/api/v1/transfer/manual/target-path")
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            LastMatch = body.RootElement.Clone();
            if (MultipleStorages) return Reply(JsonSerializer.Serialize(new
            {
                success = true,
                data = new { target_storage = MatchedStorage, target_path = "/library", transfer_type = "copy", scrape = true }
            }));
            return Reply("""{"success":true,"data":{"target_storage":"local","target_path":"/library","transfer_type":"softlink","scrape":true,"library_type_folder":true,"library_category_folder":false}}""");
        }
        if (url.AbsolutePath.StartsWith("/api/v1/media/groups/", StringComparison.Ordinal))
            return Reply("""{"success":true,"data":[{"id":"group-1","name":"播出顺序","group_count":1,"episode_count":12}]}""");
        if (url.AbsolutePath == "/api/v1/storage/list")
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            StorageListReads++;
            return Reply(StorageListReply ?? """{"success":true,"data":[{"storage":"local","type":"file","path":"/downloads/source.mkv"}]}""");
        }
        if (url.AbsolutePath == "/api/v1/transfer/manual")
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            LastBody = body.RootElement.Clone();
            var preview = body.RootElement.GetProperty("preview").GetBoolean();
            if (preview && Failure == "hidden-preview") return Reply("""
                {"success":true,"message":"test-private-q006","data":{"items":[{"source":"/downloads/source.mkv",
                 "target":"fixture/path%253Ftoken%253Dtest-private-q006","success":true,"message":"test-private-q006"}]}}
                """);
            if (preview) Previews++;
            else
            {
                Writes++;
                LastBackground = url.Query == "?background=true";
                if (Failure == "write-lost") throw new HttpRequestException("anonymous fixture write response lost");
                if (Failure == "write-canceled") throw new OperationCanceledException("anonymous fixture write interrupted");
                if (WriteReceipt is { } receipt) return Reply(receipt);
                if (Failure == "write-unknown-state") return Reply("""
                    {"success":true,"data":{"items":[{"source":"/downloads/source.mkv","state":"unspecified","success":true}]}}
                    """);
                if (Failure == "write-json") return Reply("{");
                if (Failure == "write-rejected") return Reply("missing", HttpStatusCode.NotFound);
                if (Failure == "write-500") return Reply("failed", HttpStatusCode.InternalServerError);
            }
            if (preview && MultipleStorages) return Reply(JsonSerializer.Serialize(new
            {
                success = true,
                data = new
                {
                    items = new[] { new { source = "/downloads/source.mkv", source_storage = PreviewSourceStorage,
                    source_item = new { path = "/downloads/source.mkv", storage = "local" }, target = "/library/new.mkv", success = true } }
                }
            }));
            return Reply("{\"success\":true,\"data\":{\"items\":[{\"source\":\"/downloads/source.mkv\",\"target\":\"/library/new.mkv\",\"success\":true,\"state\":\"completed\"}]}}");
        }
        throw new AssertionException("匿名夹具拒绝未登记接口：" + url.AbsolutePath);
    }

    private static string HistoryJson(bool changed = false, bool dependent = false) => JsonSerializer.Serialize(new
    {
        id = dependent ? 2 : 1,
        title = "Original",
        status = true,
        mode = "softlink",
        type = "电影",
        src = dependent ? "/library/original.mkv" : "/downloads/source.mkv",
        dest = dependent ? "/library/dependent.mkv" : "/library/original.mkv",
        media_source = "themoviedb",
        media_id = changed ? "2" : "1",
        seasons = "",
        episodes = "",
        src_fileitem = new { storage = "local", type = "file", path = dependent ? "/library/original.mkv" : "/downloads/source.mkv" },
        dest_fileitem = new { storage = "local", type = "file", path = dependent ? "/library/dependent.mkv" : "/library/original.mkv" }
    });

    private static HttpResponseMessage Reply(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };
}
