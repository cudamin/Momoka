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

        Test("资源卡：站点详情只打开网页，卡片重复调用不弹确认，下一次点击仍可取消下载", () =>
        {
            using var fixture = new ResourceFixture();
            var vm = fixture.Create(null);
            ResourceFixture.Complete(vm.SearchAsync());
            var row = vm.Resources[0];
            Assert.True(row.DownloadCommand.CanExecute(null) && row.CanOpenDetails);
            var confirmations = 0;
            vm.UseDownloadPicker((_, _) =>
            {
                confirmations++;
                return Task.FromResult<MoviePilotDownloadSubmission?>(null);
            });
            var guard = new MoviePilotCardActionGuard();
            guard.Press(row);
            row.OpenDetailsCommand.Execute(null);
            if (!guard.Consume(row)) ResourceFixture.Complete(row.DownloadCommand.ExecuteAsync(null));
            Assert.Equal(row.Resource.DetailsUri!.AbsoluteUri, fixture.Launcher.Urls.Single());
            Assert.Equal(0, confirmations, "点详情同时打开了下载确认");
            Assert.False(guard.Consume(row), "同一动作只能拦截一次");
            ResourceFixture.Complete(row.DownloadCommand.ExecuteAsync(null));
            Assert.Equal(1, confirmations);
            Assert.Equal(0, fixture.Transport.Writes);
        });

        Test("资源卡：换卡调用或重新按下后，旧按钮标记不能吞掉同卡回车", () =>
        {
            using var fixture = new ResourceFixture();
            var vm = fixture.Create(null);
            ResourceFixture.Complete(vm.SearchAsync());
            var first = vm.Resources[0];
            var second = vm.Resources[1];
            var guard = new MoviePilotCardActionGuard();
            guard.Press(first);
            Assert.False(guard.Consume(second), "误拦另一张卡");
            Assert.False(guard.Consume(first), "换卡后仍吞掉旧卡的独立调用");
            guard.Press(first);
            guard.Press(null);
            Assert.False(guard.Consume(first), "卡片主体的新输入仍被上一次按钮操作拦截");
            guard.Press(first);
            guard.Press(second);
            Assert.True(guard.Consume(second));
            Assert.False(guard.Consume(first));
        });

        Test("资源卡输入：列表接收已处理的按钮按下，预览按键重判来源，取消或离页清除标记", () =>
        {
            // 控件探针用 UIA 激活，不产生指针事件。这里单独检查原生事件到同一入口的接线。
            var views = Path.Combine(sourceRoot, "src/Momoka.Shell/Views");
            var input = File.ReadAllText(Path.Combine(views, "MoviePilotResourceInput.cs"));
            Assert.Contains("UIElement.PointerPressedEvent", input);
            Assert.Contains("Begin(e.OriginalSource)), handledEventsToo: true", input);
            Assert.Contains("PreviewKeyDown += (_, e) => BeginKey(e.Key, e.OriginalSource)", input);
            Assert.Contains("key is VirtualKey.Enter or VirtualKey.Space or VirtualKey.GamepadA", input, "Tab 和方向键不能被当作点击按钮");
            Assert.Contains("UIElement.PointerCanceledEvent", input);
            Assert.Contains("list.Unloaded", input);
            Assert.Contains("new MoviePilotResourceInput(ResourceList)", File.ReadAllText(Path.Combine(views, "MoviePilotResourceBrowser.xaml.cs")));
            Assert.Contains("new MoviePilotResourceInput(SourceList)", File.ReadAllText(Path.Combine(views, "MoviePilotMoreSourcesDialog.xaml.cs")));
        });

        Test("资源卡接线：详情、更多来源与弹窗内的站点详情和整行下载分开处理", () =>
        {
            var views = Path.Combine(sourceRoot, "src/Momoka.Shell/Views");
            foreach (var (view, names) in new[]
            {
                ("MoviePilotResourceBrowser", new[] { "OpenTorrentPage", "MoreSources" }),
                ("MoviePilotMoreSourcesDialog", new[] { "OpenSourcePage" })
            })
            {
                var xml = XDocument.Load(Path.Combine(views, view + ".xaml"));
                foreach (var name in names)
                {
                    var button = xml.Descendants().Single(node => node.Attribute(Xaml + "Name")?.Value == name);
                    Assert.Equal("{x:Bind}", button.Attribute("Tag")?.Value, name + " 没有关联当前行");
                    if (name == "MoreSources") Assert.Equal("OnMoreSources", button.Attribute("Click")?.Value);
                    else Assert.Equal("{x:Bind OpenDetailsCommand}", button.Attribute("Command")?.Value);
                }
                var code = File.ReadAllText(Path.Combine(views, view + ".xaml.cs"));
                Assert.Contains("CardActions.Consume(row)", code, view + " 的整行调用没有隔离按钮操作");
                Assert.DoesNotContain("Environment.TickCount64", code, "不应依赖外部浏览器启动时长");
            }
        });
    }
}
