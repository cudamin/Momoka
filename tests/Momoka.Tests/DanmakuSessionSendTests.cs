using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using Momoka.Mpv;
using Momoka.Shell.Localization;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class DanmakuSessionTests
{
    private static void RegisterSendTests()
    {
        Test("弹幕会话：发送信封与正文按归属解析，协议放行非法正文以解除独占输入等待", () =>
        {
            const string context = "0123456789abcdef0123456789abcdef";
            var valid = SendPayload(context, "req-1", "中文; quit");
            var parsed = MpvDanmaku.ParseSend(valid);
            Assert.NotNull(parsed);
            Assert.Equal((context, "req-1", "中文; quit"), (parsed!.Context, parsed.RequestId, parsed.Text));
            Assert.NotNull(VideoWindowContract.Parse([MpvDanmaku.Send, valid]));

            var invalidText = SendPayload(context, "req-2", "bad\u0080");
            Assert.Null(MpvDanmaku.ParseSend(invalidText));
            var envelope = MpvDanmaku.ParseSendEnvelope(invalidText);
            Assert.NotNull(envelope);
            Assert.Equal("req-2", envelope!.RequestId);
            Assert.Equal("bad\u0080", envelope.Text);
            Assert.NotNull(VideoWindowContract.Parse([MpvDanmaku.Send, invalidText]),
                "非法正文仍需作为信封消息交给宿主发失败回执");
            Assert.Null(VideoWindowContract.Parse([MpvDanmaku.Send, """{"context":"short","requestId":"r","text":"x"}"""]));
            Assert.Null(MpvDanmaku.ParseSendEnvelope("not json"));
            Assert.Null(MpvDanmaku.ParseSendEnvelope(SendPayload(context, "bad\nid", "x")));
            Assert.Null(MpvDanmaku.ParseSend(SendPayload(context, "req-3", new string('a', 101))));
            var empty = MpvDanmaku.ParseSendEnvelope(SendPayload(context, "req-4", ""));
            Assert.NotNull(empty);
            Assert.Equal("", empty!.Text);
            Assert.Null(MpvDanmaku.ParseSend(SendPayload(context, "req-4", "")));
        });

        Test("弹幕会话：发送准入要求播放中、显示与输入开启且已加载弹弹play官方库", () =>
        {
            InFixture(f =>
            {
                f.Settings.Danmaku.ShowInput = true;
                f.Session.Reset(Episode());
                f.Session.OnScriptReady(1);
                Assert.False(f.Session.CanSend, "未加载弹幕库前不能发送");
                f.Session.LoadAsync(new DandanPlayEpisode(230001, "测试作品", "第1话")).GetAwaiter().GetResult();
                Assert.True(f.Session.InputVisible);
                Assert.True(f.Session.CanSend);
                Assert.True(f.Session.SendEnabled);
                CheckInputText(f.Session.InputPlaceholder, "发到弹弹play（最多100字）", "DandanPlay · max 100");

                f.Host.Playback = f.Host.Playback with { IsPlaying = false };
                Assert.False(f.Session.CanSend);
                Assert.False(f.Session.SendEnabled);
                f.Host.Playback = f.Host.Playback with { IsPlaying = true };

                f.Settings.Danmaku.Show = false;
                f.Session.OnSettingsChanged();
                Assert.False(f.Session.InputVisible);
                Assert.False(f.Session.CanSend);
                f.Settings.Danmaku.Show = true;
                f.Settings.Danmaku.ShowInput = false;
                f.Session.OnSettingsChanged();
                Assert.False(f.Session.InputVisible);
                f.Settings.Danmaku.ShowInput = true;
                f.Session.OnSettingsChanged();
                Assert.True(f.Session.InputVisible);

                f.Host.Playback = f.Host.Playback with { CanRender = false };
                Assert.False(f.Session.CanSend);
                f.Host.Playback = f.Host.Playback with { CanRender = true };

                f.Transport.Handler = (request, _) => Task.FromResult(f.DefaultResponse(request));
                f.Session.LoadAsync(new DandanPlayEpisode(330001, "在线作品", "第1话"), DanmakuSource.DanmuApi)
                    .GetAwaiter().GetResult();
                Assert.True(f.Session.Fetched);
                Assert.Null(f.Session.DandanEpisode, "Both 模式只加载 danmu_api 时不得把自定义库当官方库");
                Assert.NotNull(f.Session.DanmuApiEpisode);
                Assert.True(f.Session.SendSupported);
                Assert.True(f.Session.InputVisible);
                Assert.False(f.Session.CanSend);
                Assert.False(f.Session.SendEnabled);
                CheckInputText(f.Session.InputPlaceholder, "请先选择并加载弹弹play弹幕库", "Load DandanPlay comments first");

                f.Session.SendNativeAsync(SendPayload(f.Session.InputContext, "only-custom", "不能发送"))
                    .GetAwaiter().GetResult();
                var receipt = f.Host.Commands.OfType<DanmakuCommand.InputResult>().Last();
                Assert.False(receipt.Success);
                Assert.Equal("only-custom", receipt.RequestId);
                Assert.Equal("请先选择并加载弹幕库，或等待当前发送结束。", receipt.Message);
                Assert.Equal(0, f.Transport.Requests.Count(request => request.Method == HttpMethod.Post));

                f.Session.ChangePreferences(settings => settings.Source = DanmakuSourceMode.DanmuApi);
                f.Session.OnSettingsChanged();
                Assert.False(f.Session.SendSupported);
                Assert.False(f.Session.InputVisible);
                CheckInputText(f.Session.InputPlaceholder, "", "");
            });
        });

        Test("弹幕输入：仅显示官方库时简化占位，拒绝发送不回显服务端正文或翻译用户草稿", () =>
        {
            InFixture(f =>
            {
                PrepareOfficialLoaded(f);
                CheckInputText(f.Session.InputPlaceholder, "发条弹幕（最多100字）", "Danmaku · max 100");
                CheckInputText(f.Session.SendButtonText, "发送", "Send");
                f.Transport.Handler = (request, _) => request.Method == HttpMethod.Post
                    ? Task.FromResult(Reply("""{"success":false,"errorCode":1,"errorMessage":"server-only"}"""))
                    : Task.FromResult(f.DefaultResponse(request));
                f.Session.Draft = "已发送";
                f.Session.SendAsync().GetAwaiter().GetResult();
                CheckInputText(f.Session.SendStatus, "弹弹play 未接受这条弹幕，请检查应用的发送额度和权限。",
                    "DandanPlay rejected this comment. Check the app’s sending quota and permissions.");
                Assert.Equal("已发送", f.Session.Draft);
                var post = f.Transport.Requests.Single(request => request.Method == HttpMethod.Post);
                using var body = JsonDocument.Parse(post.Body);
                Assert.Equal("已发送", body.RootElement.GetProperty("comment").GetString());
            }, DanmakuSourceMode.DandanPlay);
        });

        Test("弹幕会话：输入上下文重置按需保留或清空草稿并推送新租约", () =>
        {
            InFixture(f =>
            {
                PrepareOfficialLoaded(f);
                var changes = new List<string>();
                f.Session.PropertyChanged += changes.Add;
                var firstContext = f.Session.InputContext;
                f.Session.Draft = "   ";
                f.Session.SendAsync().GetAwaiter().GetResult();
                CheckInputText(f.Session.SendStatus, "请输入 1～100 个字符的单行弹幕。", "Enter 1–100 characters on one line.");
                Assert.Equal("   ", f.Session.Draft, "校验失败保留草稿");

                f.Session.ResetInput(preserveDraft: true);
                Assert.True(firstContext != f.Session.InputContext);
                Assert.Equal("   ", f.Session.Draft);
                Assert.Equal("", f.Session.SendStatus);
                var preservedState = f.Host.Commands.OfType<DanmakuCommand.InputState>().Last();
                Assert.Equal(f.Session.InputContext, preservedState.Context);
                Assert.True(preservedState.PreserveDraft);
                Assert.False(preservedState.Busy);
                Assert.True(preservedState.Visible);
                Assert.True(preservedState.CanSend);
                Assert.True(changes.Contains(nameof(DanmakuSession.InputContext)));
                Assert.True(changes.Contains(nameof(DanmakuSession.Draft)));

                var beforeClear = f.Session.InputContext;
                f.Session.ResetInput();
                Assert.True(beforeClear != f.Session.InputContext);
                Assert.Equal("", f.Session.Draft);
                var clearedState = f.Host.Commands.OfType<DanmakuCommand.InputState>().Last();
                Assert.Equal(f.Session.InputContext, clearedState.Context);
                Assert.False(clearedState.PreserveDraft);

                f.Session.Draft = "换集保留";
                var beforeLoad = f.Session.InputContext;
                f.Session.LoadAsync(new DandanPlayEpisode(230002, "测试作品", "第2话")).GetAwaiter().GetResult();
                Assert.True(f.Session.Fetched);
                Assert.True(beforeLoad != f.Session.InputContext);
                Assert.Equal("换集保留", f.Session.Draft, "换弹幕库保留草稿");
                var reloadState = f.Host.Commands.OfType<DanmakuCommand.InputState>().Last();
                Assert.Equal(f.Session.InputContext, reloadState.Context);
                Assert.True(reloadState.PreserveDraft);
                Assert.True(reloadState.CanSend);

                f.Session.Draft = "换片清空";
                var beforeReset = f.Session.InputContext;
                f.Session.Reset(Episode(id: "ep-2"));
                Assert.True(beforeReset != f.Session.InputContext);
                Assert.Equal("", f.Session.Draft, "换片清空草稿");
                Assert.Equal("", f.Session.SendStatus);
                var resetState = f.Host.Commands.OfType<DanmakuCommand.InputState>().Last();
                Assert.Equal(f.Session.InputContext, resetState.Context);
                Assert.False(resetState.PreserveDraft);
                Assert.False(resetState.CanSend);
            });
        });

        Test("弹幕会话：非法正文与校验失败都回失败回执解除 pending 且不发请求", () =>
        {
            InFixture(f =>
            {
                PrepareOfficialLoaded(f);
                f.Transport.Handler = (request, _) => Task.FromResult(f.DefaultResponse(request));
                var badText = SendPayload(f.Session.InputContext, "bad-1", "bad\u0080");
                f.Session.SendNativeAsync(badText).GetAwaiter().GetResult();
                var first = f.Host.Commands.OfType<DanmakuCommand.InputResult>().Last();
                Assert.Equal(f.Session.InputContext, first.Context);
                Assert.Equal("bad-1", first.RequestId);
                Assert.False(first.Success);
                Assert.Equal("弹幕内容无效，请修改后重试。", first.Message);
                Assert.False(f.Session.Sending);
                Assert.False(f.Host.Commands.OfType<DanmakuCommand.InputState>().Last().Busy);

                var count = f.Host.Commands.OfType<DanmakuCommand.InputResult>().Count();
                f.Session.SendNativeAsync(badText).GetAwaiter().GetResult();
                Assert.Equal(count, f.Host.Commands.OfType<DanmakuCommand.InputResult>().Count(), "同一请求 ID 不重复回执");

                f.Session.SendNativeAsync(SendPayload(f.Session.InputContext, "blank-1", "   ")).GetAwaiter().GetResult();
                var second = f.Host.Commands.OfType<DanmakuCommand.InputResult>().Last();
                Assert.Equal("blank-1", second.RequestId);
                Assert.False(second.Success);
                Assert.Equal("请输入 1～100 个字符的单行弹幕。", second.Message);
                Assert.False(f.Session.Sending);
                CheckInputText(f.Session.SendStatus, "请输入 1～100 个字符的单行弹幕。", "Enter 1–100 characters on one line.");
                Assert.False(f.Host.Commands.OfType<DanmakuCommand.InputState>().Last().Busy);

                count = f.Host.Commands.OfType<DanmakuCommand.InputResult>().Count();
                f.Session.SendNativeAsync(SendPayload(new string('a', 32), "stale-1", "bad\u0080"))
                    .GetAwaiter().GetResult();
                Assert.Equal(count, f.Host.Commands.OfType<DanmakuCommand.InputResult>().Count(), "非当前上下文不回应");
                Assert.Equal(0, f.Transport.Requests.Count(request => request.Method == HttpMethod.Post));
            });
        });

        Test("弹幕会话：原生请求去重与发送门控串行化，成功后按位置延迟本地追加并推送图层", () =>
        {
            InFixture(f =>
            {
                PrepareOfficialLoaded(f);
                f.Host.Playback = f.Host.Playback with { Position = 100, Duration = 120 };
                f.Session.NudgeDelay(10);
                var commentsBefore = f.Session.Comments.Count;
                var heatBefore = f.Session.HeatRecomputations;
                var beginsBefore = f.Host.Count<DanmakuCommand.Begin>();
                var officialGets = f.Transport.Requests.Count(request => request.Uri.AbsolutePath == "/api/v2/comment/230001");
                Assert.True(Directory.GetFiles(f.CacheDirectory, "*.json").Length > 0, "加载后应写入缓存");
                var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                f.Transport.Handler = (request, _) => request.Method == HttpMethod.Post
                    ? pending.Task
                    : Task.FromResult(f.DefaultResponse(request));
                var payload = SendPayload(f.Session.InputContext, "req-1", "本地弹幕");
                var sending = f.Session.SendNativeAsync(payload);
                Assert.True(SpinWait.SpinUntil(
                    () => f.Transport.Requests.Any(request => request.Method == HttpMethod.Post), TimeSpan.FromSeconds(5)));
                Assert.True(f.Session.Sending);
                Assert.False(f.Session.SendEnabled);
                CheckInputText(f.Session.SendButtonText, "发送中", "Sending");
                CheckInputText(f.Session.SendStatus, "正在发送…", "Sending…");
                var busyState = f.Host.Commands.OfType<DanmakuCommand.InputState>().Last();
                Assert.True(busyState.Busy);

                f.Session.SendNativeAsync(payload).GetAwaiter().GetResult();
                f.Session.SendAsync().GetAwaiter().GetResult();
                Assert.Equal(1, f.Transport.Requests.Count(request => request.Method == HttpMethod.Post),
                    "重复请求 ID 与发送中的再次提交不得重复 POST");
                Assert.True(f.Session.Sending);
                CheckInputText(f.Session.SendStatus, "正在发送…", "Sending…");

                f.Session.Draft = "保留草稿";
                pending.SetResult(Reply("""{"success":true,"errorCode":0,"cid":42}"""));
                sending.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.False(f.Session.Sending);
                Assert.True(f.Session.SendEnabled);
                CheckInputText(f.Session.SendStatus, "已发送", "Sent");
                Assert.Equal("保留草稿", f.Session.Draft, "原生发送不改写宿主草稿");
                var success = f.Host.Commands.OfType<DanmakuCommand.InputResult>().Last();
                Assert.Equal(f.Session.InputContext, success.Context);
                Assert.Equal("req-1", success.RequestId);
                Assert.True(success.Success);
                Assert.Equal("已发送", success.Message);
                Assert.False(f.Host.Commands.OfType<DanmakuCommand.InputState>().Last().Busy);
                Assert.True(f.Host.Commands.OfType<DanmakuCommand.InputState>().Last().CanSend);

                var post = f.Transport.Requests.Single(request => request.Method == HttpMethod.Post);
                Assert.Equal("/api/v2/comment/230001/app", post.Uri.AbsolutePath);
                using (var body = JsonDocument.Parse(post.Body))
                {
                    Assert.Equal(90d, body.RootElement.GetProperty("time").GetDouble());
                    Assert.Equal("本地弹幕", body.RootElement.GetProperty("comment").GetString());
                }
                Assert.Equal(commentsBefore + 1, f.Session.Comments.Count);
                Assert.Equal(90d, f.Session.Comments[^1].Time);
                Assert.Equal("本地弹幕", f.Session.Comments[^1].Text);
                Assert.Equal(1, f.Session.Comments[^1].Mode);
                Assert.Equal(0xFFFFFF, f.Session.Comments[^1].Color);
                Assert.True(f.Session.HeatRecomputations > heatBefore, "成功后重算热力");
                Assert.Equal(3, f.Session.Heatmap.Total);
                Assert.Equal(1, f.Session.Heatmap.PerSecond[90]);
                Assert.Equal(officialGets, f.Transport.Requests.Count(request => request.Uri.AbsolutePath == "/api/v2/comment/230001"),
                    "成功后不重拉全库弹幕");
                Assert.Equal(beginsBefore + 1, f.Host.Count<DanmakuCommand.Begin>(), "成功后推送到当前图层");
                var begin = f.Host.Commands.OfType<DanmakuCommand.Begin>().Last();
                Assert.Equal(10d, begin.Options.Delay);
                Assert.True(f.Host.Commands.OfType<DanmakuCommand.Chunk>().Last().Comments.Any(comment => comment.Text == "本地弹幕"));
                Assert.Equal(begin.Transfer, f.Host.Commands.OfType<DanmakuCommand.Commit>().Last().Transfer);
                Assert.Equal(0, Directory.GetFiles(f.CacheDirectory, "*.json").Length, "发送请求发出后失效关联缓存");
            });
        });

        Test("弹幕会话：读回执失败提示结果未确认，保留草稿、清理缓存且不追加", () =>
        {
            InFixture(f =>
            {
                PrepareOfficialLoaded(f);
                var comments = f.Session.Comments.ToArray();
                Assert.True(Directory.GetFiles(f.CacheDirectory, "*.json").Length > 0);
                var posts = 0;
                f.Transport.Handler = (request, _) =>
                {
                    if (request.Method != HttpMethod.Post) return Task.FromResult(f.DefaultResponse(request));
                    Interlocked.Increment(ref posts);
                    return Task.FromResult(Reply("not-json"));
                };
                f.Session.Draft = "未确认弹幕";
                f.Session.SendAsync().GetAwaiter().GetResult();
                Assert.Equal(1, posts);
                Assert.False(f.Session.Sending);
                Assert.True(f.Session.SendEnabled);
                Assert.Contains("结果未确认", f.Session.SendStatus);
                Assert.Contains("可能已经送达", f.Session.SendStatus);
                CheckInputText(f.Session.SendStatus, "发送结果未确认，可能已经送达；请勿立即重复发送。",
                    "Delivery unconfirmed. Your comment may have arrived. Don’t send it again right away.");
                Assert.Equal("未确认弹幕", f.Session.Draft);
                Assert.Equal(comments.Length, f.Session.Comments.Count);
                Assert.Equal(comments[0], f.Session.Comments[0]);
                Assert.Equal(comments[^1], f.Session.Comments[^1]);
                Assert.Equal(0, Directory.GetFiles(f.CacheDirectory, "*.json").Length);
                var state = f.Host.Commands.OfType<DanmakuCommand.InputState>().Last();
                Assert.False(state.Busy);
                Assert.True(state.CanSend);
            });
        });

        Test("弹幕会话：发送超时同样提示结果未确认并保留草稿", () =>
        {
            InFixture(f =>
            {
                PrepareOfficialLoaded(f);
                f.Transport.Handler = (request, _) => request.Method == HttpMethod.Post
                    ? Task.FromException<HttpResponseMessage>(new TaskCanceledException("模拟发送超时"))
                    : Task.FromResult(f.DefaultResponse(request));
                f.Session.Draft = "超时弹幕";
                f.Session.SendAsync().GetAwaiter().GetResult();
                Assert.Equal(1, f.Transport.Requests.Count(request => request.Method == HttpMethod.Post));
                Assert.False(f.Session.Sending);
                Assert.Contains("结果未确认", f.Session.SendStatus);
                Assert.Contains("可能已经送达", f.Session.SendStatus);
                Assert.Equal("超时弹幕", f.Session.Draft);
                Assert.Equal(2, f.Session.Comments.Count);
                Assert.False(f.Host.Commands.OfType<DanmakuCommand.InputState>().Last().Busy);
            });
        });

        Test("弹幕会话：换片取消旧发送，迟到成功不污染新片也不追加旧库", () =>
        {
            InFixture(f =>
            {
                PrepareOfficialLoaded(f);
                f.Session.Draft = "旧片草稿";
                var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
                f.Transport.Handler = (request, _) => request.Method == HttpMethod.Post
                    ? pending.Task
                    : Task.FromResult(f.DefaultResponse(request));
                var sending = f.Session.SendAsync();
                Assert.True(SpinWait.SpinUntil(
                    () => f.Transport.Requests.Any(request => request.Method == HttpMethod.Post), TimeSpan.FromSeconds(5)));
                Assert.True(f.Session.Sending);
                f.Host.Playback = f.Host.Playback with { ActiveFileGeneration = 1 };
                f.Session.Reset(Episode(id: "ep-2"));
                Assert.False(f.Session.Sending);
                Assert.Equal("", f.Session.Draft);
                Assert.Equal("", f.Session.SendStatus);
                Assert.False(f.Session.CanSend);
                pending.SetResult(Reply("""{"success":true,"errorCode":0,"cid":9}"""));
                sending.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                Assert.Equal(0, f.Session.Comments.Count);
                Assert.Equal("", f.Session.SendStatus);
                Assert.False(f.Session.Sending);
            });
        });

        Test("弹幕会话：输入状态推送等待闸门时关闭会话立即取消且不抛异常", () =>
        {
            InFixture(f =>
            {
                PrepareOfficialLoaded(f);
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                f.Host.Intercept = command => command is DanmakuCommand.InputState
                    ? WaitAsync()
                    : Task.FromResult(true);
                async Task<bool> WaitAsync()
                {
                    entered.TrySetResult();
                    return await release.Task.ConfigureAwait(false);
                }

                var holding = f.Session.PushInputStateAsync();
                Await(entered.Task);
                var waiting = f.Session.PushInputStateAsync();
                f.Session.Dispose();
                try
                {
                    Assert.False(waiting.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(),
                        "关闭后等待输入闸门的推送应取消并返回 false");
                }
                finally
                {
                    release.TrySetResult(true);
                    Await(holding);
                }
            });
        });
    }

    private static void CheckInputText(string source, string chinese, string english)
    {
        Assert.Equal(chinese, source);
        var language = UiText.Language;
        try
        {
            UiText.Language = UiLanguages.English;
            Assert.Equal(english, UiText.Translate(source));
            UiText.Language = UiLanguages.Chinese;
            Assert.Equal(chinese, UiText.Translate(source));
        }
        finally { UiText.Language = language; }
    }

    private static void PrepareOfficialLoaded(SessionFixture f)
    {
        f.Settings.Danmaku.ShowInput = true;
        f.Session.Reset(Episode());
        f.Session.OnScriptReady(1);
        f.Session.LoadAsync(new DandanPlayEpisode(230001, "测试作品", "第1话")).GetAwaiter().GetResult();
        Assert.True(f.Session.Fetched);
        Assert.NotNull(f.Session.DandanEpisode);
    }

    private static string SendPayload(string context, string requestId, string text) =>
        JsonSerializer.Serialize(new { context, requestId, text });
}
