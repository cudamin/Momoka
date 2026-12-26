using System.Net;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 下载确认栏：点「开始下载」后弹窗留住并转「正在添加下载」，提交结果回填资源卡；
/// 卡片底栏的站点详情/更多来源按下去不能顺带再打开下载栏。
/// </summary>
internal static class DownloadSubmissionTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static void Register(string sourceRoot)
    {
        Test("下载确认保留原片名，做种和下载数各自与箭头同排", () =>
        {
            using var fixture = new ResourceFixture(allowDownload: true);
            var vm = fixture.Create(null);
            ResourceFixture.Complete(vm.SearchAsync());
            foreach (var (seeders, peers) in new[] { (12, 5), (0, int.MaxValue), (int.MaxValue, 0) })
            {
                var resource = vm.Resources[0].Resource with { Seeders = seeders, Peers = peers };
                var dialog = new MoviePilotDownloadViewModel();
                dialog.Attach(fixture.Service, resource);
                Assert.Equal(resource.Title, dialog.ResourceTitle);
                Assert.Equal($"↑\u00A0{seeders}", dialog.SeedersText);
                Assert.Equal($"↓\u00A0{peers}", dialog.PeersText);
            }
            Assert.Equal(0, fixture.Transport.Downloads.Count);
            var probe = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/ShellNavigationProbe.ResourceOptions.cs"));
            Assert.Contains("RequireDownloadCounts(dialog)", probe);
            Assert.Contains("ContentStart.GetCharacterRect", probe);
            Assert.Contains("ContentEnd.GetCharacterRect", probe);
            Assert.Contains("RequireDownloadCounts(download)", File.ReadAllText(Path.Combine(sourceRoot,
                "src/Momoka.Shell/ShellNavigationProbe.PosterMoviePilot.cs")));
        });

        Test("下载确认栏：提交期间 Submitting 亮起并禁用编辑，成功后转出并释放", () =>
        {
            using var fixture = new ResourceFixture(allowDownload: true);
            var vm = fixture.Create(null);
            ResourceFixture.Complete(vm.SearchAsync());
            var dialog = new MoviePilotDownloadViewModel();
            dialog.Attach(fixture.Service, vm.Resources[0].Resource);

            var sawSubmitting = false;
            var disabledWhileSubmitting = false;
            dialog.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != nameof(MoviePilotDownloadViewModel.Submitting) || !dialog.Submitting) return;
                sawSubmitting = true;
                disabledWhileSubmitting = !dialog.CanSubmit && !dialog.CanEdit;
            };

            var submit = dialog.SubmitAsync(CancellationToken.None);
            ResourceFixture.Complete(submit);

            Assert.Null(submit.Result);
            Assert.True(sawSubmitting, "提交期间没有亮出「正在添加下载」");
            Assert.True(disabledWhileSubmitting, "提交期间仍允许再次提交或改选项");
            Assert.False(dialog.Submitting, "提交结束没有收起转圈");
            Assert.True(dialog.CanEdit && dialog.CanSubmit, "提交结束没有恢复编辑与提交");
            Assert.Equal(1, fixture.Transport.Downloads.Count);
        });

        Test("下载确认栏：提交失败带回异常并收起转圈，弹窗仍可再提交", () =>
        {
            using var fixture = new ResourceFixture(allowDownload: true, downloadStatus: HttpStatusCode.BadRequest);
            var vm = fixture.Create(null);
            ResourceFixture.Complete(vm.SearchAsync());
            var dialog = new MoviePilotDownloadViewModel();
            dialog.Attach(fixture.Service, vm.Resources[0].Resource);

            var submit = dialog.SubmitAsync(CancellationToken.None);
            ResourceFixture.Complete(submit);

            Assert.NotNull(submit.Result);
            Assert.False(dialog.Submitting);
            Assert.True(dialog.CanEdit && dialog.CanSubmit);
        });

        Test("资源卡：下载确认的结果决定卡片状态和提示", () =>
        {
            using var fixture = new ResourceFixture();
            var vm = fixture.Create(null);
            ResourceFixture.Complete(vm.SearchAsync());
            var row = vm.Resources[0];

            vm.UseDownloadPicker((_, _) => Task.FromResult<MoviePilotDownloadSubmission?>(null));
            ResourceFixture.Complete(row.DownloadCommand.ExecuteAsync(null));
            Assert.Equal(MoviePilotDownloadState.Idle, row.State, "取消确认不应改行状态");

            vm.UseDownloadPicker((_, _) => Task.FromResult<MoviePilotDownloadSubmission?>(
                new(new("fixture", "/fixture"), null)));
            ResourceFixture.Complete(row.DownloadCommand.ExecuteAsync(null));
            Assert.Equal(MoviePilotDownloadState.Done, row.State);
            Assert.Equal(InfoBarSeverity.Success, vm.NoticeSeverity);

            foreach (var (error, expected) in new (Exception, MoviePilotDownloadState)[]
            {
                (new MoviePilotOperationUncertainException("fixture"), MoviePilotDownloadState.Uncertain),
                (new MoviePilotOperationBlockedException("fixture"), MoviePilotDownloadState.Uncertain),
                (new MoviePilotException("fixture"), MoviePilotDownloadState.Failed)
            })
            {
                row.State = MoviePilotDownloadState.Idle;
                vm.UseDownloadPicker((_, _) => Task.FromResult<MoviePilotDownloadSubmission?>(
                    new(new("fixture", "/fixture"), error)));
                ResourceFixture.Complete(row.DownloadCommand.ExecuteAsync(null));
                Assert.Equal(expected, row.State);
                Assert.Equal(InfoBarSeverity.Error, vm.NoticeSeverity);
            }
            Assert.Equal(0, fixture.Transport.Writes, "只回填结果，不应在此重复提交下载");
        });

        Test("下载确认栏模板：转圈与「正在添加下载」绑定真实提交状态", () =>
        {
            var xml = XDocument.Load(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/MoviePilotDownloadDialog.xaml"));
            var ring = xml.Descendants().Single(node => node.Name.LocalName == "ProgressRing");
            Assert.Equal("{x:Bind ViewModel.Submitting, Mode=OneWay}", ring.Attribute("IsActive")?.Value);
            var text = xml.Descendants().Single(node => node.Attribute("Text")?.Value == "{x:Bind ViewModel.SubmittingText, Mode=OneWay}");
            Assert.Equal("{x:Bind ViewModel.SubmittingVisibility, Mode=OneWay}", text.Parent?.Attribute("Visibility")?.Value);
            Assert.Equal("Polite", text.Parent?.Attribute("AutomationProperties.LiveSetting")?.Value,
                "读屏软件需要听到开始提交");

            var previous = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                Assert.Equal("Adding download…", UiText.Translate("正在添加下载…"));
            }
            finally { UiText.Language = previous; }
        });

        Test("下载确认栏接线：提交期间关不掉，结果回来才收起", () =>
        {
            var code = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/MoviePilotDownloadDialog.xaml.cs"));
            Assert.Contains("if (dialog.ViewModel.Submitting) args.Cancel = true;", code, "提交期间必须留住弹窗");
            Assert.Contains("error = await dialog.ViewModel.SubmitAsync(token);", code, "主按钮没有等提交结果");
            Assert.Contains("dialog.Hide();", code, "提交有结果后没有收起弹窗");
            Assert.Contains("submitted && !token.IsCancellationRequested", code, "离页取消不应回填成功结果");
        });

        Test("资源卡接线：站点详情与更多来源按下去只做自己的动作", () =>
        {
            var xml = XDocument.Load(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/MoviePilotResourceBrowser.xaml"));
            var details = xml.Descendants().Single(node => node.Attribute(Xaml + "Name")?.Value == "OpenTorrentPage");
            Assert.Equal("OnOpenDetails", details.Attribute("Click")?.Value, "站点详情按钮没有留下自己的标记");
            Assert.Equal("{x:Bind}", details.Attribute("Tag")?.Value, "站点详情按钮拿不到是哪一张卡");
            var more = xml.Descendants().Single(node => node.Attribute(Xaml + "Name")?.Value == "MoreSources");
            Assert.Equal("OnMoreSources", more.Attribute("Click")?.Value);

            var code = File.ReadAllText(Path.Combine(sourceRoot, "src/Momoka.Shell/Views/MoviePilotResourceBrowser.xaml.cs"));
            Assert.Contains("if (ConsumeActionInvoke(row)) return false;", code, "卡片调用没有先吞掉按钮之后紧跟的那一次");
            Assert.Contains("Environment.TickCount64 - _lastActionAt < 400", code, "吞调用没有限定时窗");
        });
    }
}
