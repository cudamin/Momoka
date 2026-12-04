using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task MoviePilotStorageInstancesAsync()
    {
        var transport = new MoviePilotStorageProbeServer();
        using var fixture = CreateFixture(transport);
        await fixture.SelectAsync();
        await ConnectMoviePilotAsync(fixture);
        var movie = new EmbyItem
        {
            Id = "mp-storage-probe",
            Name = MoviePilotStorageProbeServer.Title,
            Type = EmbyItemType.Movie,
            Path = MoviePilotStorageProbeServer.OldTarget
        };
        fixture.Transport.Reply = (request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath.EndsWith("/Items/mp-storage-probe", StringComparison.Ordinal)
                ? MoviePilotStorageProbeServer.Json(movie, envelope: false)
                : FakeTransport.Standard(request));
        var shell = new ShellPage();
        shell.Attach(fixture.Services);
        var anchor = new Button
        {
            Content = "手动整理离线入口",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 40, 0, 0)
        };
        _root.Children.Add(shell);
        _root.Children.Add(anchor);
        MoviePilotReorganizeDialog? dialog = null;
        MenuFlyout? menu = null;
        ResizeInspect(1040, 920);
        try
        {
            await OpenFromItemMenuAsync();
            var path = Get<ComboBox>(dialog!, "TargetPathBox");
            var storage = Get<ComboBox>(dialog!, "TargetStorageBox");
            path.Text = "/library";
            await SettleAsync();
            Require(storage.SelectedIndex == 0 && Get<InfoBar>(dialog!, "Problem").IsOpen,
                "同路径跨实例录入未要求选择目的存储");
            InvokeStorageProbeButton(dialog!, "PreviewButton");
            await SettleAsync();
            Require(transport.Previews.Count == 0 && transport.Writes.Count == 0, "歧义路径仍发出预览或整理请求");

            var storageChoices = (IEnumerable<MoviePilotStorage>)storage.ItemsSource;
            storage.SelectedItem = storageChoices.Single(item => item.Reference == "storage-alfa");
            await SettleAsync();
            Require(Get<ToggleSwitch>(dialog!, "CategoryFolderToggle").IsOn, "手填路径未应用甲实例目录配置");
            var pathChoices = (IEnumerable<string>)path.ItemsSource;
            path.SelectedItem = pathChoices.Single(item => item.Contains("影视乙", StringComparison.Ordinal));
            await SettleAsync();
            Require(storage.SelectedItem is MoviePilotStorage { Reference: "storage-bravo" } &&
                Get<ToggleSwitch>(dialog!, "TypeFolderToggle").IsOn && !Get<ToggleSwitch>(dialog!, "CategoryFolderToggle").IsOn,
                "同路径第二存储没有带出对应实例及目录配置");
            await PreviewAndRequireConfirmationAsync();
            Require(transport.Previews is [var preview] && preview.GetProperty("target_storage").GetString() == "storage-bravo" &&
                preview.GetProperty("target_path").GetString() == "/library" &&
                Get<TextBlock>(dialog!, "ConfirmationText").Text.Contains("影视乙", StringComparison.Ordinal),
                "预览没有保持所选实例、原始路径及可核对的存储名");
            await SaveProbeScreenAsync("mp-storage-instance-preview-screen.png", PopupContaining(dialog!));
            InvokeStorageProbeButton(dialog!, "DismissReorganize");
            await UntilAsync(() => Get<ContentDialog?>(shell, "_moviePilotDialog") is null);
            Require(transport.Writes.Count == 0, "取消多实例预览发出了写请求");

            await OpenFromItemMenuAsync();
            storage = Get<ComboBox>(dialog!, "TargetStorageBox");
            storage.SelectedItem = ((IEnumerable<MoviePilotStorage>)storage.ItemsSource).Single(item => item.Reference == "storage-bravo");
            await UntilAsync(() => Get<Button>(dialog!, "UseMatchedPathButton").Visibility == Visibility.Visible &&
                Get<TextBlock>(dialog!, "MatchedPathText").Text.Contains("影视乙", StringComparison.Ordinal));
            Require(transport.Matches[^1].GetProperty("target_storage").GetString() == "storage-bravo", "自动匹配请求丢失实例 ID");
            InvokeStorageProbeButton(dialog!, "UseMatchedPathButton");
            await UntilAsync(() => Get<ComboBox>(dialog!, "TargetPathBox").Text.Contains("/library", StringComparison.Ordinal));
            await PreviewAndRequireConfirmationAsync();
            var check = Get<CheckBox>(dialog!, "ConfirmChanges");
            ((IToggleProvider)new CheckBoxAutomationPeer(check).GetPattern(PatternInterface.Toggle)).Toggle();
            InvokeStorageProbeButton(dialog!, "ReorganizeButton");
            await UntilAsync(() => transport.Writes.Count == 1 && !Get<bool>(dialog!, "_busy"));
            Require(transport.Writes is [var write] && write.GetProperty("target_storage").GetString() == "storage-bravo" &&
                write.GetProperty("target_path").GetString() == "/library" && fixture.Actions.Plays == 0,
                "确认后没有对第二个实例准确提交一次");
        }
        finally
        {
            menu?.Hide();
            dialog?.Hide();
            _root.Children.Remove(anchor);
            _root.Children.Remove(shell);
            ResizeInspect(1420, 980);
        }

        async Task PreviewAndRequireConfirmationAsync()
        {
            var form = dialog!;
            var revision = Get<int>(form, "_revision");
            var previews = transport.Previews.Count;
            InvokeStorageProbeButton(form, "PreviewButton");
            await UntilAsync(() => Get<int>(form, "_revision") != revision && !Get<bool>(form, "_busy"));
            var problem = Get<InfoBar>(form, "Problem").Message;
            var selectedStorage = Get<ComboBox>(form, "TargetStorageBox").SelectedItem as MoviePilotStorage;
            var path = Get<ComboBox>(form, "TargetPathBox").Text;
            Require(Get<FrameworkElement>(form, "ConfirmationPanel").Visibility == Visibility.Visible,
                $"预览完成后未打开确认区。提示：{problem}；预览请求：{transport.Previews.Count - previews}；" +
                $"存储：{selectedStorage?.Reference}；目录：{path}；版本变化：{Get<int>(form, "_revision") - revision}");
        }

        async Task OpenFromItemMenuAsync()
        {
            await LayoutAsync(anchor);
            var card = new CardItem(fixture.Session.Capture().Bind(movie), fixture.Images, 170);
            menu = ItemCommands.Build(fixture.Session, shell, anchor, card);
            menu.ShowAt(anchor);
            var reorganize = menu.Items.OfType<MenuFlyoutSubItem>().Single(item => item.Tag is ItemCommand.MoviePilotReorganizeMenu);
            await LayoutAsync(anchor);
            ((IExpandCollapseProvider)FrameworkElementAutomationPeer.CreatePeerForElement(reorganize)
                .GetPattern(PatternInterface.ExpandCollapse)).Expand();
            await LayoutAsync(anchor);
            var manual = reorganize.Items.OfType<MenuFlyoutItem>().Single(item => item.Tag is ItemCommand.MoviePilotReorganize);
            ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(manual)
                .GetPattern(PatternInterface.Invoke)).Invoke();
            await UntilAsync(() => Get<ContentDialog?>(shell, "_moviePilotDialog") is MoviePilotReorganizeDialog form &&
                Get<Button>(form, "PreviewButton").IsEnabled);
            dialog = (MoviePilotReorganizeDialog)Get<ContentDialog>(shell, "_moviePilotDialog");
            await LayoutAsync(dialog);
        }
    }

    private static void InvokeStorageProbeButton(MoviePilotReorganizeDialog dialog, string name) =>
        ((IInvokeProvider)new ButtonAutomationPeer(Get<Button>(dialog, name)).GetPattern(PatternInterface.Invoke)).Invoke();

    private sealed class MoviePilotStorageProbeServer : HttpMessageHandler
    {
        internal const string Title = "离线多存储电影";
        private const string Source = "/downloads/fixture.mkv";
        internal const string OldTarget = "/old/fixture.mkv";
        internal List<JsonElement> Matches { get; } = [];
        internal List<JsonElement> Previews { get; } = [];
        internal List<JsonElement> Writes { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.RequestUri!.Host == "moviepilot.invalid", "多存储夹具拒绝真实网络");
            var path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("login/access-token", StringComparison.Ordinal)) return Json(new { access_token = "fixture" }, envelope: false);
            if (path.EndsWith("dashboard/system", StringComparison.Ordinal)) return Json(new { version = "v3.3.0" });
            if (path.EndsWith("user/current", StringComparison.Ordinal)) return Json(new { is_superuser = false });
            if (path.EndsWith("storage/options", StringComparison.Ordinal)) return Json(new[]
            {
                new { id = "local", name = "本地", type = "local" },
                new { id = "storage-alfa", name = "影视甲", type = "smb" },
                new { id = "storage-bravo", name = "影视乙", type = "smb" }
            }, envelope: false);
            if (path.EndsWith("storage/directories", StringComparison.Ordinal)) return Json(new[]
            {
                new { library_storage = "smb", library_path = "/library", transfer_type = "copy",
                    library_category_folder = true, library_type_folder = false, scraping = false },
                new { library_storage = "storage-bravo", library_path = "/library", transfer_type = "copy",
                    library_category_folder = false, library_type_folder = true, scraping = true }
            });
            if (path.EndsWith("media/source", StringComparison.Ordinal)) return Json(new[]
                { new { name = "TheMovieDb", media_source = "themoviedb", media_types = new[] { "电影", "电视剧" } } });
            if (path.EndsWith("system/global/user", StringComparison.Ordinal)) return Json(new { RECOGNIZE_SOURCE = "themoviedb" });
            if (path.EndsWith("history/transfer", StringComparison.Ordinal)) return Json(new
            {
                total = 1,
                list = new[] { new
                {
                    id = 77, title = Title, type = "电影", status = true, mode = "copy", src = Source, dest = OldTarget,
                    src_fileitem = new { storage = "local", type = "file", path = Source },
                    dest_fileitem = new { storage = "local", type = "file", path = OldTarget }
                } }
            });
            if (path.EndsWith("storage/list", StringComparison.Ordinal))
                return Json(new[] { new { storage = "local", type = "file", path = Source } }, envelope: false);
            if (path.EndsWith("transfer/manual/target-path", StringComparison.Ordinal))
            {
                var body = await BodyAsync(request, token);
                Matches.Add(body);
                var storage = body.TryGetProperty("target_storage", out var selected) ? selected.GetString() : "smb";
                return Json(new
                {
                    target_storage = storage,
                    target_path = "/library",
                    transfer_type = "copy",
                    library_type_folder = storage == "storage-bravo",
                    scrape = storage == "storage-bravo"
                });
            }
            if (path.EndsWith("transfer/manual", StringComparison.Ordinal))
            {
                var body = await BodyAsync(request, token);
                Require(body.GetProperty("logid").GetInt64() == 77, "整理未绑定原记录");
                var preview = body.GetProperty("preview").GetBoolean();
                (preview ? Previews : Writes).Add(body);
                return Json(new
                {
                    items = new[] { new { source = Source, source_storage = "local",
                    target = "/library/fixture.mkv", success = true, state = preview ? "preview" : "completed" } }
                });
            }
            throw new InvalidOperationException("未登记的多存储测试请求：" + path);
        }

        private static async Task<JsonElement> BodyAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            return json.RootElement.Clone();
        }

        internal static HttpResponseMessage Json(object data, bool envelope = true) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(envelope ? new { success = true, data } : data), Encoding.UTF8, "application/json") };
    }
}
