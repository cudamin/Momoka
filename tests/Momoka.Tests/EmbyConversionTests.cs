using System.Net;
using System.Text.Json;
using Momoka.Emby;
using Momoka.Infrastructure;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>服务器后台转换的协议、可选回执与结果未知边界；全程使用内存 HTTP。</summary>
internal static class EmbyConversionTests
{
    private const string Choices = """
        {"Targets":[{"Id":"target","Name":"离线转换目标"}],
         "Options":["Profile","Quality","UnwatchedOnly","ItemLimit"],
         "ProfileOptions":[{"Id":"mobile","Name":"移动设备","EnableQualityOptions":true},
             {"Id":"custom","Name":"自定义","EnableQualityOptions":true},
             {"Id":"fixed","Name":"固定质量","EnableQualityOptions":false}],
         "QualityOptions":[{"Id":"high","Name":"高"},{"Id":"custom","Name":"自定义"}]}
        """;

    internal static void Register()
    {
        Test("Emby转换：读取目标限定ConvertSyncProvider并保留服务器配置", () => Run(async () =>
        {
            var handler = new StubTransport().Answer("Sync/Options", Choices);
            using var http = new EmbyHttp(handler);
            var client = new EmbyClient(http, Connection());
            var options = await client.GetConversionOptionsAsync(["movie", "episode"], "target", default);
            var request = handler.Only("Sync/Options");
            Assert.Equal("GET", request.Method);
            Assert.Contains("UserId=user", request.Url);
            Assert.Contains("ItemIds=movie%2Cepisode", request.Url);
            Assert.Contains("IncludeProviders=ConvertSyncProvider", request.Url);
            Assert.Contains("TargetId=target", request.Url);
            Assert.DoesNotContain("placeholder-token", request.Url);
            Assert.Equal("target", options.Targets.Single().Id);
            Assert.Equal(3, options.ProfileOptions.Count);
            Assert.Equal(2, options.QualityOptions.Count);
            EmbyConversion.Validate(options, new("target", Profile: "mobile", Quality: "high", ItemLimit: 2));
        }));

        Test("Emby转换：选项读取失败或取消不产生任务写入，重新打开可以恢复", () => Run(async () =>
        {
            var rejected = new StubTransport().Fail("Sync/Options", HttpStatusCode.Forbidden);
            using (var http = new EmbyHttp(rejected))
                Assert.Throws<EmbyApiException>(() => new EmbyClient(http, Connection())
                    .GetConversionOptionsAsync(["movie"], null, default).GetAwaiter().GetResult());
            Assert.Equal(1, rejected.Count("Sync/Options"));
            Assert.Equal(0, rejected.Count("Sync/Jobs"));

            var malformed = new StubTransport().Sequence("Sync/Options",
                (HttpStatusCode.OK, "not-json"), (HttpStatusCode.OK, Choices));
            using (var http = new EmbyHttp(malformed))
            {
                var client = new EmbyClient(http, Connection());
                Assert.Throws<EmbyApiException>(() => client.GetConversionOptionsAsync(["movie"], null, default)
                    .GetAwaiter().GetResult());
                var recovered = await client.GetConversionOptionsAsync(["movie"], null, default);
                Assert.Equal("target", recovered.Targets.Single().Id);
            }
            Assert.Equal(2, malformed.Count("Sync/Options"));
            Assert.True(malformed.SentTo("Sync/Options").All(request => !request.Url.Contains("TargetId=", StringComparison.Ordinal)));
            Assert.Equal(0, malformed.Count("Sync/Jobs"));

            using var cancel = new CancellationTokenSource();
            var canceled = new StubTransport().Answer("Sync/Options", Choices).When("Sync/Options", cancel.Cancel);
            using (var http = new EmbyHttp(canceled))
                Assert.Throws<OperationCanceledException>(() => new EmbyClient(http, Connection())
                    .GetConversionOptionsAsync(["movie"], null, cancel.Token).GetAwaiter().GetResult());
            Assert.Equal(1, canceled.Count("Sync/Options"));
            Assert.Equal(0, canceled.Count("Sync/Jobs"));
        }));

        Test("Emby转换：一次POST携带用户和选项，成功头先确认再读取任务回执", () => Run(async () =>
        {
            var handler = new StubTransport().Answer("Sync/Jobs", """
                {"Job":{"Id":"job-1","Status":"Queued"},"JobItems":[{"Id":"work-1","ItemId":"movie","Status":"Queued"}]}
                """);
            using var http = new EmbyHttp(handler);
            var client = new EmbyClient(http, Connection());
            var stages = new List<string>();
            var receipt = await client.CreateConversionJobAsync(["movie", "episode"],
                new("target", Profile: "mobile", Quality: "high", UnwatchedOnly: true, ItemLimit: 2), default,
                confirmed: () => stages.Add("confirmed"), beforeWrite: () =>
                {
                    Assert.Equal(0, handler.Total);
                    stages.Add("before");
                });
            Assert.Equal("before,confirmed", string.Join(',', stages));
            Assert.Equal("job-1", receipt.Job!.Id);
            Assert.Equal("Queued", receipt.Job.Status);
            Assert.Equal("movie", receipt.JobItems.Single().ItemId);
            var sent = handler.Only("Sync/Jobs");
            Assert.Equal("POST", sent.Method);
            using var json = JsonDocument.Parse(sent.Body);
            var body = json.RootElement;
            Assert.Equal("user", body.GetProperty("UserId").GetString());
            Assert.Equal("movie,episode", body.GetProperty("ItemIds").GetString());
            Assert.Equal("target", body.GetProperty("TargetId").GetString());
            Assert.Equal("mobile", body.GetProperty("Profile").GetString());
            Assert.Equal("high", body.GetProperty("Quality").GetString());
            Assert.True(body.GetProperty("UnwatchedOnly").GetBoolean());
            Assert.Equal(2, body.GetProperty("ItemLimit").GetInt32());
            foreach (var name in new[] { "Container", "VideoCodec", "AudioCodec", "Bitrate", "SyncNewContent" })
                Assert.False(body.TryGetProperty(name, out _), "未选择字段不应写入：" + name);
        }));

        Test("Emby转换：自定义转换原样提交编码码率与显式关闭选项，204确认一次", () => Run(async () =>
        {
            var handler = new StubTransport().Answer("Sync/Jobs", HttpStatusCode.NoContent, "");
            using var http = new EmbyHttp(handler);
            var options = JsonSerializer.Deserialize<EmbyConversionOptions>(Choices)!;
            options.Options.Add("SyncNewContent");
            var selection = new EmbyConversionSelection("target", Profile: "custom", Quality: "custom",
                Bitrate: 2_000_000, Container: "mkv", VideoCodec: "hevc,h264", AudioCodec: "aac,mp3,ac3",
                UnwatchedOnly: false, SyncNewContent: false);
            EmbyConversion.Validate(options, selection);
            var confirmations = 0;
            var receipt = await new EmbyClient(http, Connection()).CreateConversionJobAsync(["movie"], selection,
                default, confirmed: () => confirmations++);
            Assert.Equal(1, confirmations);
            Assert.Null(receipt.Job);
            using var json = JsonDocument.Parse(handler.Only("Sync/Jobs").Body);
            var body = json.RootElement;
            Assert.Equal(2_000_000, body.GetProperty("Bitrate").GetInt32());
            Assert.Equal("mkv", body.GetProperty("Container").GetString());
            Assert.Equal("hevc,h264", body.GetProperty("VideoCodec").GetString());
            Assert.Equal("aac,mp3,ac3", body.GetProperty("AudioCodec").GetString());
            Assert.False(body.GetProperty("UnwatchedOnly").GetBoolean());
            Assert.False(body.GetProperty("SyncNewContent").GetBoolean());
        }));

        Test("Emby转换：目标过期、未知配置和不支持选项拒绝，自定义配置遵守服务器能力", () =>
        {
            var options = JsonSerializer.Deserialize<EmbyConversionOptions>(Choices)!;
            foreach (var invalid in new[]
            {
                new EmbyConversionSelection("unknown", Profile: "mobile", Quality: "high"),
                new EmbyConversionSelection("target", Profile: "unknown", Quality: "high"),
                new EmbyConversionSelection("target", Profile: "mobile", Quality: "unknown"),
                new EmbyConversionSelection("target", Profile: "mobile", Quality: "high", SyncNewContent: true),
                new EmbyConversionSelection("target", Profile: "mobile", Quality: "high", ItemLimit: 0),
                new EmbyConversionSelection("target", Profile: "fixed", Quality: "high"),
                new EmbyConversionSelection("target", Profile: "mobile", Quality: "custom"),
                new EmbyConversionSelection("target", Profile: "mobile", Quality: "high", Bitrate: 1000),
                new EmbyConversionSelection("target", Profile: "mobile", Quality: "high", Container: "mp4"),
                new EmbyConversionSelection("target", Profile: "custom", Quality: "high", Container: "avi",
                    VideoCodec: "h264", AudioCodec: "aac")
            })
                Assert.Throws<InvalidOperationException>(() => EmbyConversion.Validate(options, invalid));
            EmbyConversion.Validate(options, new("target", Profile: "fixed"));
            EmbyConversion.Validate(options, new("target", Profile: "custom", Quality: "custom", Bitrate: 2_000_000,
                Container: "mp4", VideoCodec: "h264", AudioCodec: "aac"));
            var previouslyValid = new EmbyConversionSelection("target", Profile: "mobile", Quality: "high");
            EmbyConversion.Validate(options, previouslyValid);
            options.Targets.Clear();
            Assert.Throws<InvalidOperationException>(() => EmbyConversion.Validate(options, previouslyValid),
                "重新读取时目标已消失，不能沿用旧选项提交");
        });

        foreach (var body in new[] { "", "not-json", "{}" })
            Test("Emby转换：2xx附属回执不可用仍确认一次且不重发 / " + body, () => Run(async () =>
            {
                var handler = new StubTransport().Answer("Sync/Jobs", body);
                using var http = new EmbyHttp(handler);
                var count = 0;
                var receipt = await new EmbyClient(http, Connection()).CreateConversionJobAsync(["movie"],
                    new("target"), default, confirmed: () => count++);
                Assert.Equal(1, count);
                Assert.Null(receipt.Job);
                Assert.Equal(1, handler.Count("Sync/Jobs"));
            }));

        Test("Emby转换：确认回调失败或取消不能抹去已接收任务", () => Run(async () =>
        {
            foreach (var cancelAfterHeader in new[] { false, true })
            {
                var handler = new StubTransport().Answer("Sync/Jobs", "{\"Job\":{\"Id\":\"job\"}}");
                using var http = new EmbyHttp(handler);
                using var cancel = new CancellationTokenSource();
                var confirmed = 0;
                await new EmbyClient(http, Connection()).CreateConversionJobAsync(["movie"], new("target"), cancel.Token,
                    confirmed: () =>
                    {
                        confirmed++;
                        if (cancelAfterHeader) cancel.Cancel();
                        else throw new IOException("anonymous presentation failure");
                    });
                Assert.Equal(1, confirmed);
                Assert.Equal(1, handler.Count("Sync/Jobs"));
            }
        }));

        foreach (var failure in new Exception[] { new HttpRequestException("offline"), new IOException("offline"), new TaskCanceledException() })
            Test("Emby转换：已发POST无回执返回未知结果且不重试 / " + failure.GetType().Name, () =>
            {
                var handler = new StubTransport().Throw("Sync/Jobs", failure);
                using var http = new EmbyHttp(handler);
                var confirmed = 0;
                Assert.Throws<EmbyConversionWriteUncertainException>(() => new EmbyClient(http, Connection())
                    .CreateConversionJobAsync(["movie"], new("target"), default, confirmed: () => confirmed++).GetAwaiter().GetResult());
                Assert.Equal(0, confirmed);
                Assert.Equal(1, handler.Count("Sync/Jobs"));
            });

        foreach (var status in new[] { HttpStatusCode.Forbidden, HttpStatusCode.InternalServerError })
            Test("Emby转换：明确403拒绝与500未知结果分开处理 / " + status, () =>
            {
                var handler = new StubTransport().Fail("Sync/Jobs", status);
                using var http = new EmbyHttp(handler);
                var client = new EmbyClient(http, Connection());
                if (status == HttpStatusCode.Forbidden)
                    Assert.Throws<EmbyApiException>(() => client.CreateConversionJobAsync(["movie"], new("target"), default).GetAwaiter().GetResult());
                else
                    Assert.Throws<EmbyConversionWriteUncertainException>(() => client.CreateConversionJobAsync(["movie"], new("target"), default).GetAwaiter().GetResult());
                Assert.Equal(1, handler.Count("Sync/Jobs"));
            });

        Test("Emby转换：取消与失效授权在发送前拒绝零写", () =>
        {
            var handler = new StubTransport();
            using var http = new EmbyHttp(handler);
            var client = new EmbyClient(http, Connection());
            Assert.Throws<OperationCanceledException>(() => client.CreateConversionJobAsync(["movie"], new("target"),
                new CancellationToken(true)).GetAwaiter().GetResult());
            Assert.Throws<UnauthorizedAccessException>(() => client.CreateConversionJobAsync(["movie"], new("target"), default,
                beforeWrite: () => throw new UnauthorizedAccessException("anonymous permission revoked")).GetAwaiter().GetResult());
            Assert.Equal(0, handler.Total);
        });

        Test("Emby转换：权限明确授权且只接受Emby，危险标识与无效数量拒绝零请求", () =>
        {
            var handler = new StubTransport();
            using var http = new EmbyHttp(handler);
            foreach (var allowed in new bool?[] { null, false })
            {
                var client = new EmbyClient(http, Connection() with { CanConvertMedia = allowed });
                Assert.Throws<UnauthorizedAccessException>(() => client.GetConversionOptionsAsync(["movie"], null, default).GetAwaiter().GetResult());
                Assert.Throws<UnauthorizedAccessException>(() => client.CreateConversionJobAsync(["movie"], new("target"), default).GetAwaiter().GetResult());
            }
            foreach (var kind in new[] { MediaServerKind.Jellyfin, MediaServerKind.Plex, MediaServerKind.FnNas })
            {
                var client = new EmbyClient(http, Connection() with { ServerKind = kind });
                Assert.Throws<NotSupportedException>(() => client.GetConversionOptionsAsync(["movie"], null, default).GetAwaiter().GetResult());
                Assert.Throws<NotSupportedException>(() => client.CreateConversionJobAsync(["movie"], new("target"), default).GetAwaiter().GetResult());
            }
            var emby = new EmbyClient(http, Connection());
            foreach (var invalid in new[] { "", ".", "..", "a/b", "a\\b", "a?b", "a#b", "a,b" })
            {
                Assert.Throws<ArgumentException>(() => emby.GetConversionOptionsAsync([invalid], null, default).GetAwaiter().GetResult());
                Assert.Throws<ArgumentException>(() => emby.CreateConversionJobAsync([invalid], new("target"), default).GetAwaiter().GetResult());
            }
            Assert.Throws<ArgumentException>(() => emby.GetConversionOptionsAsync([], null, default).GetAwaiter().GetResult());
            foreach (var invalid in new[] { new EmbyConversionSelection(""),
                new EmbyConversionSelection("target", Bitrate: 0), new EmbyConversionSelection("target", ItemLimit: 0) })
                Assert.Throws<ArgumentException>(() => emby.CreateConversionJobAsync(["movie"], invalid, default).GetAwaiter().GetResult());
            Assert.Equal(0, handler.Total);
        });
    }

    private static EmbyConnection Connection() => new(new Uri("https://conversion.invalid/emby/"),
        "placeholder-token", "user", "anonymous", "anonymous", DeviceIdentity.Create("conversion-test", "1"))
    { ServerKind = MediaServerKind.Emby, IsAdministrator = true, CanConvertMedia = true };

    private static void Run(Func<Task> action) => action().GetAwaiter().GetResult();
}
