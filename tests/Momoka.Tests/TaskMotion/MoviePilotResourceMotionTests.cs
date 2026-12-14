using System.Xml.Linq;
using Momoka.Configuration;
using Momoka.MoviePilot;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MoviePilotResourceMotionTests
{
    internal static void Register()
    {
        Test("MoviePilot 资源卡勾号与既有加入下载描边共用回执，状态文字仍可读", () =>
        {
            DirectoryInfo? root = new(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "src/Momoka.Shell/Views/MoviePilotResourceBrowser.xaml")))
                root = root.Parent;
            var repositoryRoot = root ?? throw new DirectoryNotFoundException("测试无法定位仓库根目录。");
            var view = XDocument.Load(Path.Combine(repositoryRoot.FullName, "src/Momoka.Shell/Views/MoviePilotResourceBrowser.xaml"));
            XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            XElement Named(string name) => view.Descendants().Single(node => (string?)node.Attribute(x + "Name") == name);
            var mark = Named("DownloadSubmittedMark");
            var frame = Named("ResourceCard").Elements().Single(element => element.Name.LocalName == "Border"
                && (string?)element.Attribute("Visibility") == "{x:Bind SubmittedVisibility, Mode=OneWay}");
            Assert.Equal(frame.Attribute("Visibility")!.Value, mark.Attribute("Visibility")!.Value);
            Assert.Equal("False", mark.Attribute("IsHitTestVisible")!.Value);
            Assert.Equal("Raw", mark.Attribute("AutomationProperties.AccessibilityView")!.Value);
            Assert.Equal("{x:Bind StatusText, Mode=OneWay}", Named("DownloadStatus").Attribute("Text")!.Value);
            var codeBehind = File.ReadAllText(Path.Combine(repositoryRoot.FullName, "src/Momoka.Shell/Views/MoviePilotResourceBrowser.xaml.cs"));
            Assert.Contains("if (row?.State == MoviePilotDownloadState.Done) HomeMotion.Reveal(mark, 0, 180, 3)", codeBehind);
            Assert.Contains("else HomeMotion.Stop(mark)", codeBehind);
            Assert.Contains("panel.DataContextChanged -= OnContextChanged", codeBehind);
            Assert.Contains("panel.Unloaded -= OnUnloaded", codeBehind);
            var viewModels = Path.Combine(repositoryRoot.FullName, "src/Momoka.Shell/ViewModels");
            foreach (var type in new[] { "MoviePilotVersionsViewModel", "MoviePilotResourceViewModel" })
            {
                var source = File.ReadAllText(Path.Combine(viewModels, type + ".cs"));
                Assert.Contains($"class {type} : MoviePilotResourceListViewModel", source);
            }
            var shared = File.ReadAllText(Path.Combine(viewModels, "MoviePilotResourceViewModel.cs"));
            var start = shared.IndexOf("class MoviePilotResourceListViewModel :", StringComparison.Ordinal);
            var end = shared.IndexOf("class MoviePilotResourceViewModel :", StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start);
            var download = shared[start..end];
            var accepted = download.IndexOf("if (submission.Error is not { } error)", StringComparison.Ordinal);
            var done = download.IndexOf("row.State = MoviePilotDownloadState.Done", StringComparison.Ordinal);
            var uncertain = download.IndexOf("row.State = error is MoviePilotOperationUncertainException or MoviePilotOperationBlockedException", StringComparison.Ordinal);
            Assert.True(accepted >= 0 && done > accepted && uncertain > done,
                "资源和版本两入口的成功勾号不能早于无错误回执，也不能覆盖失败或结果不明分支");
        });

        foreach (var (response, expected) in new[]
        {
            ("{\"success\":true}", MoviePilotOperationState.Submitted),
            ("{\"success\":false,\"data\":{\"requires_confirmation\":true}}", MoviePilotOperationState.Idle),
            ("{\"success\":false}", MoviePilotOperationState.Uncertain)
        })
            Test($"MoviePilot 资源卡只对明确接收显示已加入下载，回执状态 {expected}", () =>
            {
                using var transport = new StubTransport()
                    .Answer("login/access-token", """{"access_token":"fixture"}""")
                    .Answer("search/title", """[{"torrent_info":{"title":"匿名条目","page_url":"https://site.invalid/1"}}]""")
                    .Answer("download/add", response);
                var settings = new AppSettings();
                settings.MoviePilot.Enabled = true;
                settings.MoviePilot.Url = "https://moviepilot.invalid:3001";
                settings.MoviePilot.Username = "fixture";
                var credentials = new MoviePilotCredentials(PassthroughSecretProtector.Instance);
                credentials.SetPassword(settings.MoviePilot, "fixture");
                using var service = new MoviePilotService(new MoviePilotClient(transport), credentials, settings);
                var resource = service.SearchByKeywordAsync("匿名条目", default).GetAwaiter().GetResult().Single();
                void Download() => service.DownloadAsync(resource, default).GetAwaiter().GetResult();
                if (expected == MoviePilotOperationState.Submitted) Download();
                else if (expected == MoviePilotOperationState.Idle) Assert.Throws<MoviePilotDownloadConfirmationRequiredException>(Download);
                else Assert.Throws<MoviePilotOperationUncertainException>(Download);
                Assert.Equal(expected, service.DownloadState(resource));
                Assert.Equal(1, transport.Count("download/add"));
            });
    }
}
