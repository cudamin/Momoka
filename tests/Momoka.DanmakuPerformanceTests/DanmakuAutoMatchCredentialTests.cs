using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Danmaku;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class DanmakuAutoMatchOwnershipTests
{
    private static void RegisterCredentialWorkflows()
    {
        foreach (var (failure, kind) in new[]
        {
            ("429", DandanPlayErrorKind.RateLimited),
            ("连接", DandanPlayErrorKind.Network),
            ("读取", DandanPlayErrorKind.Network),
            ("超时", DandanPlayErrorKind.Timeout),
            ("401", DandanPlayErrorKind.AuthFailed),
            ("403", DandanPlayErrorKind.AuthFailed)
        })
        {
            Test($"DM-005：内置凭据{failure}保留错误分类与脱敏提示", () =>
                CredentialFailureClassifiedAsync(failure, kind).GetAwaiter().GetResult());
            Test($"DM-005：真实自动匹配遇凭据{failure}只请求端点一次", () =>
                CredentialFailureStopsFallbackAsync(failure).GetAwaiter().GetResult());
            Test($"DM-005：凭据{failure}仍可回退有效缓存，到期后拒绝", () =>
                CredentialCacheFallbackAsync(failure, kind).GetAwaiter().GetResult());
        }
        Test("DM-005：凭据请求预取消不发 HTTP、不改为业务错误", () =>
            CredentialPreCancelledAsync().GetAwaiter().GetResult());
    }

    private static async Task CredentialFailureClassifiedAsync(string failure, DandanPlayErrorKind expected)
    {
        using var transport = new CredentialFailureTransport(failure);
        using var source = NewCredentialSource(transport);
        DandanPlayException? observed = null;
        try { await source.GetAsync(); }
        catch (DandanPlayException error) { observed = error; }
        Assert.NotNull(observed);
        Assert.Equal(expected, observed!.Kind);
        Assert.DoesNotContain(CredentialFailureTransport.Sentinel, observed.Message);
        Assert.Equal(1, transport.Requests);
    }

    private static async Task CredentialFailureStopsFallbackAsync(string failure)
    {
        using var context = new FifoContext();
        var settings = new AppSettings
        { Danmaku = new() { Enabled = true, AutoMatch = false, Source = DanmakuSourceMode.DandanPlay } };
        using var endpoint = new CredentialFailureTransport(failure);
        using var credentials = NewCredentialSource(endpoint);
        using var transport = new MatchTransport(settings);
        await using var client = new DandanPlayClient(settings,
            Path.Combine(Program.OutputRoot, "credential-auto-" + Guid.NewGuid().ToString("N")),
            transport, credentials: credentials);
        using var vm = new PlayerViewModel(client, settings, transport.Session);
        await context.InvokeAsync(async () =>
        {
            var item = Movie("Anonymous movie");
            item.ProviderIds["Tmdb"] = "209867";
            vm.SwitchForFixture(item);
            await vm.MatchForFixture(item).WaitAsync(Deadline);
            Assert.Equal(1, endpoint.Requests, "凭据失败不能换标题再次获取同一端点");
            Assert.Equal(0, transport.Calls.Count, "凭据失败未派发官方 API 或媒体读取");
            Assert.False(vm.Fetched);
            Assert.Contains("凭据", vm.DanmakuStatus);
            Assert.DoesNotContain(CredentialFailureTransport.Sentinel, vm.DanmakuStatus);
            return true;
        }).WaitAsync(Deadline);
    }

    private static async Task CredentialCacheFallbackAsync(string failure, DandanPlayErrorKind expected)
    {
        var now = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
        var root = Path.Combine(Program.OutputRoot, "credential-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var cache = Path.Combine(root, "credential.bin");
        var protector = new CredentialFixtureProtector();
        const string appId = "anonymous-app";
        const string secret = "anonymous-cache-secret";
        await File.WriteAllTextAsync(cache, protector.Protect(JsonSerializer.Serialize(new
        {
            kid = "anonymous-kid",
            appId,
            appSecret = secret,
            exp = now.AddHours(1).ToUnixTimeSeconds(),
            refreshAt = now.AddMinutes(-1).ToUnixTimeSeconds()
        })));
        using var transport = new CredentialFailureTransport(failure);
        using var source = new DandanPlayBuiltInCredentialSource(protector, cache,
            "https://credential.fixture.invalid/credential", CredentialFixtureKey, transport, () => now);
        var credential = await source.GetAsync();
        Assert.Equal(appId, credential.AppId);
        Assert.Equal(secret, credential.Secret);
        Assert.Equal(1, transport.Requests);
        Assert.DoesNotContain(secret, await File.ReadAllTextAsync(cache));
        now = now.AddHours(2);
        DandanPlayException? observed = null;
        try { await source.GetAsync(); }
        catch (DandanPlayException error) { observed = error; }
        Assert.NotNull(observed, "过期缓存不能掩盖端点错误");
        Assert.Equal(expected, observed!.Kind);
        Assert.Equal(2, transport.Requests);
    }

    private static async Task CredentialPreCancelledAsync()
    {
        using var transport = new CredentialFailureTransport("429");
        using var source = NewCredentialSource(transport);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try { await source.GetAsync(cancellation.Token); throw new AssertionException("预取消必须保留取消异常"); }
        catch (OperationCanceledException) { }
        Assert.Equal(0, transport.Requests);
    }

    private const string CredentialFixtureKey = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";

    private static DandanPlayBuiltInCredentialSource NewCredentialSource(HttpMessageHandler transport) =>
        new(new CredentialFixtureProtector(),
            Path.Combine(Program.OutputRoot, "credential-" + Guid.NewGuid().ToString("N"), "credential.bin"),
            "https://credential.fixture.invalid/credential", CredentialFixtureKey, transport);

    private sealed class CredentialFixtureProtector : ISecretProtector
    {
        public string Protect(string plainText) => "fixture:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plainText));
        public string Unprotect(string cipherText) => Encoding.UTF8.GetString(Convert.FromBase64String(cipherText[8..]));
    }

    private sealed class CredentialFailureTransport(string failure) : HttpMessageHandler
    {
        internal const string Sentinel = "anonymous-error-body-marker";
        internal int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            Assert.Equal("credential.fixture.invalid", request.RequestUri!.Host);
            Assert.Equal("", request.RequestUri.Query);
            Assert.False(request.Headers.Contains("X-AppId"));
            Assert.False(request.Headers.Contains("X-Signature"));
            return failure switch
            {
                "连接" => throw new HttpRequestException(Sentinel),
                "超时" => throw new TaskCanceledException(Sentinel),
                "读取" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StreamContent(new CredentialReadFailureStream()) }),
                _ => Task.FromResult(new HttpResponseMessage(failure switch
                { "401" => HttpStatusCode.Unauthorized, "403" => HttpStatusCode.Forbidden, _ => HttpStatusCode.TooManyRequests })
                { Content = new StringContent(Sentinel) })
            };
        }
    }

    private sealed class CredentialReadFailureStream : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException(CredentialFailureTransport.Sentinel));
    }
}
