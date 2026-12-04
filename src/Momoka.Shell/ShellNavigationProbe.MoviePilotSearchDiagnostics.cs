using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.MoviePilot;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotSearchDiagnosticsAsync()
    {
        var server = new SearchDiagnosticsServer();
        using var fixture = CreateFixture(server);
        await fixture.SelectAsync();
        await ConnectMoviePilotAsync(fixture);
        var service = (MoviePilotService)fixture.Services.GetService(typeof(MoviePilotService))!;
        var panel = new MoviePilotResourcePanel();
        var versions = new MoviePilotVersionsView();
        try
        {
            _root.Children.Add(panel);
            panel.Open(service, new MoviePilotMedia
            {
                Title = "匿名影片",
                Type = "电视剧",
                Season = 1,
                MediaSource = "themoviedb",
                MediaId = "42",
                ConnectionStamp = service.ConnectionStamp
            }, fixture.Launcher);
            await LayoutAsync(panel);
            var retry = Get<Button>(panel, "RetrySearch");
            Invoke(retry);
            await UntilAsync(() => panel.ViewModel.IsReady && server.Searches == 1);
            await LayoutAsync(panel);
            await InspectAsync(panel, "测试站 · 搜索成功 · 返回 3 项");
            var more = Get<Button>(panel, "LoadMoreMoviePilotResources");
            Require(more.Visibility == Visibility.Visible && more.IsEnabled, "空结果没有可操作的续页入口");
            Invoke(more);
            await UntilAsync(() => panel.ViewModel.IsReady && server.Searches == 2);
            await LayoutAsync(panel);
            Require(more.Visibility == Visibility.Collapsed, "最后一页仍显示续页入口");
            await InspectAsync(panel, "测试站 · 冷却中，已跳过 · 返回 0 项");
            panel.Release();
            _root.Children.Remove(panel);

            _root.Children.Add(versions);
            versions.Attach(service, fixture.Launcher);
            await LayoutAsync(versions);
            var input = Get<AutoSuggestBox>(versions, "SearchInput");
            input.Text = "匿名关键词";
            var query = Descendants(input).OfType<Button>().Single(button => button.Name == "QueryButton");
            Invoke(query);
            await UntilAsync(() => versions.ViewModel.IsReady && server.Searches == 3);
            await LayoutAsync(versions);
            await InspectAsync(versions, "测试站 · 搜索成功 · 返回 3 项");

            server.Legacy = true;
            input.Text = "兼容搜索";
            Invoke(query);
            await UntilAsync(() => versions.ViewModel.IsReady && server.Searches == 4);
            await LayoutAsync(versions);
            Require(Get<Button>(versions, "SearchDiagnosticsButton").Visibility == Visibility.Collapsed,
                "旧服务端搜索显示了上一批诊断");
            Require(fixture.Actions.Plays == 0 && server.Writes == 0, "诊断流程产生了写入或播放");
        }
        finally
        {
            OpenDialog()?.Hide();
            versions.Release();
            panel.Release();
            _root.Children.Remove(versions);
            _root.Children.Remove(panel);
        }

        ContentDialog? OpenDialog() => VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .SelectMany(popup => Descendants(popup.Child)).OfType<ContentDialog>()
            .FirstOrDefault(dialog => AutomationProperties.GetAutomationId(dialog) == "MoviePilotSearchDiagnosticsDialog");

        async Task InspectAsync(FrameworkElement owner, string expectedSite)
        {
            var entry = Get<Button>(owner, "SearchDiagnosticsButton");
            Require(entry.Visibility == Visibility.Visible && entry.IsEnabled, "完成搜索后没有可操作的诊断入口");
            var reads = server.Searches;
            Invoke(entry);
            await UntilAsync(() => OpenDialog() is not null);
            var dialog = OpenDialog()!;
            await LayoutAsync(dialog);
            var lines = Descendants((DependencyObject)dialog.Content).OfType<TextBlock>().Select(block => block.Text).ToArray();
            Require(lines.Contains(expectedSite), "弹窗没有展示本页来源事实");
            Require(expectedSite.Contains("冷却中", StringComparison.Ordinal)
                || lines.Any(line => line.Contains("未通过过滤规则", StringComparison.Ordinal)), "弹窗没有展示排除原因");
            Require(lines.Any(line => line.Contains("规则表达式有误", StringComparison.Ordinal)), "弹窗没有展示配置异常");
            Require(lines.All(line => !line.Contains("diagnostics-private", StringComparison.Ordinal)), "弹窗包含原始响应或敏感字段");
            Require(server.Searches == reads, "查看诊断触发了新的搜索");
            await SaveProbeScreenAsync($"mp-search-diagnostics-{reads}.png", PopupContaining(dialog));
            await UntilAsync(() => DialogDismiss.TemplatePart(dialog, "CloseButton") is Button { IsEnabled: true });
            Invoke((Button)DialogDismiss.TemplatePart(dialog, "CloseButton")!);
            await UntilAsync(() => OpenDialog() is null);
        }

        static void Invoke(Button button)
        {
            var peer = new ButtonAutomationPeer(button);
            Require(peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider, "控件没有有效的调用入口");
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        }
    }

    private sealed class SearchDiagnosticsServer : HttpMessageHandler
    {
        private int _searches;
        private int _writes;
        internal int Searches => Volatile.Read(ref _searches);
        internal int Writes => Volatile.Read(ref _writes);
        internal bool Legacy { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            if (uri.Host != "moviepilot.invalid") return Task.FromResult(FakeTransport.Standard(request));
            if (uri.AbsolutePath.EndsWith("login/access-token", StringComparison.Ordinal))
                return Task.FromResult(Json(new { access_token = "fixture" }));
            if (request.Method != HttpMethod.Get)
            {
                Interlocked.Increment(ref _writes);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            }
            if (uri.AbsolutePath.EndsWith("/dashboard/system", StringComparison.Ordinal))
                return Task.FromResult(Json(new { version = "v3.3.0" }));
            if (!uri.AbsolutePath.Contains("/search/", StringComparison.Ordinal) || !uri.AbsolutePath.EndsWith("/stream", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            Require(uri.Query.Contains("manual_paging=true", StringComparison.Ordinal), "搜索未使用诊断分页协议");
            Interlocked.Increment(ref _searches);
            var next = uri.Query.Contains("source=fixture-next", StringComparison.Ordinal);
            if (next) Require(uri.Query.Contains("page=1", StringComparison.Ordinal), "续页未保留页号");
            var diagnosis = new
            {
                version = 1,
                search_id = "fixture",
                scope = "page",
                stage_counts = new { candidates = next ? 0 : 3, retained = 0 },
                searched_sites = new[] { new { site_name = "测试站", attempted = !next,
                    outcome = next ? "cooldown" : "success", raw_count = next ? 0 : 3,
                    error = "https://diagnostics-private.invalid" } },
                rejection_reasons = next ? [] : new[] { new { code = "filter_rules", count = 3 } },
                warnings = new[] { new { code = "rule_syntax_invalid", rule_group = "测试规则",
                    rule_ids = new[] { "diagnostics-private" } } }
            };
            object[] sources = uri.AbsolutePath.Contains("/media/", StringComparison.Ordinal) && !next
                ? [new { source = "fixture-next", page = 0, can_continue = true }] : [];
            var data = JsonSerializer.Serialize(new
            {
                type = "done",
                total_items = 0,
                items = Array.Empty<object>(),
                sources,
                diagnostics = Legacy ? null : diagnosis
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("data: " + data + "\n\n", Encoding.UTF8, "text/event-stream")
            });
        }
    }
}
