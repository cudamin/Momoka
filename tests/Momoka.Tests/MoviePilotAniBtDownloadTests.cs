using System.Text.Json;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotAniBtDownloadTests
{
    public static void Register()
    {
        Test("AniBT 下载默认值：按服务地址和账号隔离，单项更新保留另一项", () =>
        {
            var settings = Configured();
            using var service = Service(settings, new StubTransport());

            Assert.Equal("", service.AniBtDownloadPreference().Downloader);
            Assert.Equal("", service.AniBtDownloadPreference().SavePath);

            service.SetAniBtDownloadPreference(downloader: "qBittorrent", savePath: "/downloads/anime");
            Assert.Equal("qBittorrent", service.AniBtDownloadPreference().Downloader);
            Assert.Equal("/downloads/anime", service.AniBtDownloadPreference().SavePath);

            service.SetAniBtDownloadPreference(savePath: "/downloads/tv");
            Assert.Equal("qBittorrent", service.AniBtDownloadPreference().Downloader);
            Assert.Equal("/downloads/tv", service.AniBtDownloadPreference().SavePath);

            service.SetAniBtDownloadPreference(downloader: "默认下载器");
            Assert.Equal("默认下载器", service.AniBtDownloadPreference().Downloader);
            Assert.Equal("/downloads/tv", service.AniBtDownloadPreference().SavePath);

            settings.MoviePilot.Username = "another-user";
            Assert.Equal("", service.AniBtDownloadPreference().Downloader, "另一个账号不能继承前一个账号的默认值");

            settings.MoviePilot.Username = "fixture";
            settings.MoviePilot.Url = "https://other.invalid:3001";
            Assert.Equal("", service.AniBtDownloadPreference().Downloader, "另一台服务器不能继承前一台的默认值");

            settings.MoviePilot.Url = "https://moviepilot.invalid:3001";
            Assert.Equal("默认下载器", service.AniBtDownloadPreference().Downloader);
            Assert.Equal("/downloads/tv", service.AniBtDownloadPreference().SavePath);
        });

        Test("AniBT 下载默认值：服务器没有的下载器退回默认，保存目录原样保留", () =>
        {
            var choices = new MoviePilotDownloadChoices(["qBittorrent", "Transmission"], ["/downloads", "/tv"]);

            var kept = MoviePilotAniBtDownloadDefaults.Choose(choices,
                new MoviePilotAniBtDownloadPreference { Downloader = "Transmission", SavePath = " /tv " });
            Assert.Equal("Transmission", kept.Downloader);
            Assert.Equal("/tv", kept.SavePath);

            var missing = MoviePilotAniBtDownloadDefaults.Choose(choices,
                new MoviePilotAniBtDownloadPreference { Downloader = "Aria2", SavePath = "/custom" });
            Assert.Equal("", missing.Downloader);
            Assert.Equal("/custom", missing.SavePath);

            var empty = MoviePilotAniBtDownloadDefaults.Choose(new MoviePilotDownloadChoices([], []), new());
            Assert.Equal("", empty.Downloader);
            Assert.Equal("", empty.SavePath);

            var damaged = MoviePilotAniBtDownloadDefaults.Choose(choices,
                new MoviePilotAniBtDownloadPreference { Downloader = null!, SavePath = null! });
            Assert.Equal("", damaged.Downloader);
            Assert.Equal("", damaged.SavePath);
        });

        Test("AniBT 下载选项：设置页按当前连接读取，不绑定资源，AniBT 关闭时不发请求", () =>
        {
            using var transport = new StubTransport()
                .Answer("login/access-token", """{"access_token":"fixture-token","super_user":true}""")
                .Answer("search/title", "[]")
                .Answer("download/clients", """
                    [{"name":"qBittorrent","id":1},{"name":"qBittorrent","id":2},{"name":"Transmission"},{"name":""}]
                    """)
                .Answer("download/paths", """[{"save_path":"/downloads"},{"save_path":"/tv"},{"save_path":""}]""");
            var settings = Configured();
            using var service = Service(settings, transport);

            service.SearchByKeywordAsync("词", CancellationToken.None).GetAwaiter().GetResult();
            var choices = service.DownloadChoicesAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal("qBittorrent,Transmission", string.Join(',', choices.Downloaders));
            Assert.Equal("/downloads,/tv", string.Join(',', choices.Paths));
            Assert.Equal(1, transport.SentTo("download/clients").Count);
            Assert.Equal(1, transport.SentTo("download/paths").Count);

            settings.MoviePilot.AniBtEnabled = false;
            Assert.Throws<MoviePilotOperationBlockedException>(() =>
                service.DownloadChoicesAsync(CancellationToken.None).GetAwaiter().GetResult());
            Assert.Equal(1, transport.SentTo("download/clients").Count);
        });

        Test("AniBT 资源标记：只认带 AniBT 代次的资源，站点名相同不算", () =>
        {
            var torrent = JsonDocument.Parse("{}").RootElement.Clone();
            Assert.True(new MoviePilotResource { Title = "甲", TorrentInfo = torrent, AniBtGeneration = 1 }.IsAniBt);
            Assert.False(new MoviePilotResource { Title = "乙", TorrentInfo = torrent, SiteName = "AniBT" }.IsAniBt);
        });
    }

    private static AppSettings Configured() => new()
    {
        MoviePilot = { Enabled = true, Url = "https://moviepilot.invalid:3001", Username = "fixture" }
    };

    private static MoviePilotService Service(AppSettings settings, StubTransport transport)
    {
        var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
        credentials.SetPassword(settings.MoviePilot, "fixture-password");
        return new MoviePilotService(new MoviePilotClient(transport), credentials, settings);
    }
}
