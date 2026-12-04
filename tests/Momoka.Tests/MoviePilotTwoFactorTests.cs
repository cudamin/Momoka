using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotTwoFactorTests
{
    public static void Register()
    {
        Test("MP 二步验证：要求验证码后后台不重试，验证成功复用会话", () =>
        {
            using var transport = new MfaTransport();
            using var service = Service(transport, out var settings);
            Assert.Throws<MoviePilotTwoFactorRequiredException>(() => service.TestConnectionAsync(default).GetAwaiter().GetResult());
            Assert.True(service.RequiresTwoFactor);
            Assert.False(service.Available);
            Assert.False(service.RefreshAvailabilityAsync().GetAwaiter().GetResult());
            Assert.Equal(1, transport.Logins);
            service.TestConnectionAsync(default, "012345").GetAwaiter().GetResult();
            Assert.True(service.Available);
            Assert.False(service.RequiresTwoFactor);
            service.MediaSourcesAsync(default).GetAwaiter().GetResult();
            Assert.Equal(2, transport.Logins, "后续读取不能重新发起没有验证码的登录");
            Assert.DoesNotContain("012345", JsonSerializer.Serialize(settings));
            Assert.True(transport.Requests.All(request => !request.Url.Contains("012345", StringComparison.Ordinal)));
            Assert.True(transport.Requests.Where(request => !request.Url.EndsWith("login/access-token", StringComparison.Ordinal))
                .All(request => !request.Body.Contains("012345", StringComparison.Ordinal)));
        });
        Test("MP 二步验证：验证码错误不重发，正确的新码可恢复", () =>
        {
            using var transport = new MfaTransport();
            using var service = Service(transport, out _);
            var error = Assert.Catch<MoviePilotException>(() => service.TestConnectionAsync(default, "999999").GetAwaiter().GetResult());
            Assert.Equal(1, transport.Logins);
            Assert.Contains("验证码", error.Message);
            Assert.DoesNotContain("999999", error.ToString());
            Assert.DoesNotContain("private-server-marker", error.ToString());
            service.TestConnectionAsync(default, "012345").GetAwaiter().GetResult();
            Assert.True(service.Available);
        });
        foreach (var invalid in new[] { "123", "1234567", "abcdef", "１２３４５６" })
            Test("MP 二步验证：非法码不发请求 " + invalid, () =>
            {
                using var transport = new MfaTransport();
                using var client = new MoviePilotClient(transport);
                Assert.Throws<MoviePilotException>(() => client.SignInAsync(new Uri("https://mfa.invalid/"), "fixture", "fixture-password", default, invalid).GetAwaiter().GetResult());
                Assert.Equal(0, transport.Logins);
            });
        Test("MP 二步验证：换账号后清除挑战，迟到成功不得激活", () =>
        {
            using var transport = new MfaTransport();
            using var service = Service(transport, out var settings);
            Assert.Throws<MoviePilotTwoFactorRequiredException>(() => service.TestConnectionAsync(default).GetAwaiter().GetResult());
            settings.MoviePilot.Username = "other";
            Assert.False(service.RequiresTwoFactor);
            transport.OnLogin = () => settings.MoviePilot.Username = "late";
            Assert.Throws<OperationCanceledException>(() => service.TestConnectionAsync(default, "012345").GetAwaiter().GetResult());
            Assert.False(service.Available);
        });
        foreach (var cancel in new[] { false, true })
        {
            Test("MP 二步验证：仪表盘失败或取消不发布候选令牌与资源 Cookie cancel=" + cancel, () =>
            {
                using var transport = new MfaTransport();
                using var service = Service(transport, out _);
                Assert.Throws<MoviePilotTwoFactorRequiredException>(() => service.TestConnectionAsync(default).GetAwaiter().GetResult());
                using var cancellation = new CancellationTokenSource();
                transport.FailDashboard = !cancel;
                if (cancel) transport.OnDashboard = cancellation.Cancel;

                if (cancel)
                    Assert.Throws<OperationCanceledException>(() => service.TestConnectionAsync(cancellation.Token, "012345").GetAwaiter().GetResult());
                else
                    Assert.Throws<MoviePilotException>(() => service.TestConnectionAsync(cancellation.Token, "012345").GetAwaiter().GetResult());

                transport.OnDashboard = null;
                transport.FailDashboard = false;
                Assert.False(service.Available);
                Assert.False(service.IsSuperUser);
                Assert.True(service.RequiresTwoFactor);
                Assert.False(service.RefreshAvailabilityAsync().GetAwaiter().GetResult());
                Assert.Equal(2, transport.Logins);
                service.FetchImageAsync("https://image.invalid/fixture.jpg", default).GetAwaiter().GetResult();
                Assert.Equal("", transport.Requests.Last().Cookie);

                service.TestConnectionAsync(default, "012345").GetAwaiter().GetResult();
                Assert.True(service.Available);
                Assert.True(service.IsSuperUser);
                Assert.False(service.RequiresTwoFactor);
                service.FetchImageAsync("https://image.invalid/fixture.jpg", default).GetAwaiter().GetResult();
                Assert.Contains("fixture-3", transport.Requests.Last().Cookie);
            });
        }
        Test("MP 二步验证：失败的重新登录不覆盖已发布会话的令牌和 Cookie", () =>
        {
            using var transport = new MfaTransport();
            using var service = Service(transport, out _);
            service.TestConnectionAsync(default, "012345").GetAwaiter().GetResult();
            transport.FailDashboard = true;
            Assert.Throws<MoviePilotException>(() => service.TestConnectionAsync(default, "012345").GetAwaiter().GetResult());
            Assert.False(service.Available);
            Assert.False(service.IsSuperUser);
            transport.FailDashboard = false;

            service.MediaSourcesAsync(default).GetAwaiter().GetResult();
            Assert.Equal(2, transport.Logins);
            Assert.Equal("fixture-1", transport.Requests.Last().Token);
            Assert.True(service.IsSuperUser);
            service.FetchImageAsync("https://image.invalid/fixture.jpg", default).GetAwaiter().GetResult();
            Assert.Contains("fixture-1", transport.Requests.Last().Cookie);
            Assert.DoesNotContain("fixture-2", transport.Requests.Last().Cookie);
        });
        Test("MP 二步验证：自动登录、设置重登及再次自动登录隔离各自的资源 Cookie", () =>
        {
            using var transport = new MfaTransport { AllowPasswordOnly = true };
            using var service = Service(transport, out _);
            Assert.True(service.RefreshAvailabilityAsync().GetAwaiter().GetResult());
            service.FetchImageAsync("https://image.invalid/fixture.jpg", default).GetAwaiter().GetResult();
            Assert.Contains("fixture-1", transport.Requests.Last().Cookie);

            service.TestConnectionAsync(default, "012345").GetAwaiter().GetResult();
            service.FetchImageAsync("https://image.invalid/fixture.jpg", default).GetAwaiter().GetResult();
            Assert.Contains("fixture-2", transport.Requests.Last().Cookie);

            transport.ExpiredToken = "fixture-2";
            transport.OmitCookie = true;
            transport.OnLogin = () =>
            {
                service.FetchImageAsync("https://image.invalid/refresh.jpg", default).GetAwaiter().GetResult();
                Assert.Equal("", transport.Requests.Last().Cookie, "失效令牌等待重登时，图片请求不能回退到第一次登录的 Cookie");
            };
            service.MediaSourcesAsync(default).GetAwaiter().GetResult();
            Assert.Equal(3, transport.Logins);
            Assert.Equal("fixture-3", transport.Requests.Last().Token);
            Assert.Equal("", transport.Requests.Last().Cookie, "新令牌不能继承任何旧 Cookie");
            service.FetchImageAsync("https://image.invalid/fixture.jpg", default).GetAwaiter().GetResult();
            Assert.Equal("", transport.Requests.Last().Cookie);
        });
        Test("MP 二步验证：令牌过期重新要求输入，不重用一次性码", () =>
        {
            using var transport = new MfaTransport();
            using var service = Service(transport, out _);
            service.TestConnectionAsync(default, "012345").GetAwaiter().GetResult();
            transport.Expire = true;
            Assert.False(service.RefreshAvailabilityAsync().GetAwaiter().GetResult());
            Assert.True(service.RequiresTwoFactor);
            Assert.Equal(2, transport.Logins);
            Assert.False(transport.Requests.Last().Body.Contains("otp_password", StringComparison.Ordinal));
        });
    }

    private static MoviePilotService Service(MfaTransport transport, out AppSettings settings)
    {
        settings = new AppSettings();
        settings.MoviePilot.Enabled = true;
        settings.MoviePilot.Url = "https://mfa.invalid:3001";
        settings.MoviePilot.Username = "fixture";
        settings.MoviePilot.ProtectedPassword = "fixture-password";
        return new(new MoviePilotClient(transport), new MoviePilotCredentials(PassthroughSecretProtector.Instance), settings);
    }

    private sealed class MfaTransport : HttpMessageHandler
    {
        public int Logins { get; private set; }
        public bool Expire { get; set; }
        public bool AllowPasswordOnly { get; init; }
        public bool OmitCookie { get; set; }
        public string? ExpiredToken { get; set; }
        public Action? OnLogin { get; set; }
        public Action? OnDashboard { get; set; }
        public bool FailDashboard { get; set; }
        public List<(string Url, string Body, string Token, string Cookie)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var cookie = request.Headers.TryGetValues("Cookie", out var values) ? string.Join("; ", values) : "";
            Requests.Add((request.RequestUri!.AbsoluteUri, body, request.Headers.Authorization?.Parameter ?? "", cookie));
            if (request.RequestUri.AbsolutePath.EndsWith("login/access-token", StringComparison.Ordinal))
            {
                Logins++;
                OnLogin?.Invoke();
                if (AllowPasswordOnly || body.Contains("otp_password=012345", StringComparison.Ordinal))
                {
                    var value = $"fixture-{Logins}";
                    var signedIn = Reply(HttpStatusCode.OK, JsonSerializer.Serialize(new { access_token = value, super_user = true }));
                    if (!OmitCookie) signedIn.Headers.Add("Set-Cookie", $"fixture={value}; Path=/; Secure");
                    return signedIn;
                }
                var response = Reply(HttpStatusCode.Unauthorized, "{\"message\":\"private-server-marker\"}");
                if (!body.Contains("otp_password=", StringComparison.Ordinal)) response.Headers.Add("X-MFA-Required", "true");
                return response;
            }
            if (Expire || ExpiredToken is not null && request.Headers.Authorization?.Parameter == ExpiredToken)
                return Reply(HttpStatusCode.Unauthorized, "{}");
            if (request.RequestUri.AbsolutePath.EndsWith("dashboard/system", StringComparison.Ordinal))
            {
                OnDashboard?.Invoke();
                if (FailDashboard) return Reply(HttpStatusCode.BadGateway, "{}");
                return Reply(HttpStatusCode.OK, "{\"version\":\"fixture\"}");
            }
            return Reply(HttpStatusCode.OK, "[]");
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, string body) => new(status)
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
