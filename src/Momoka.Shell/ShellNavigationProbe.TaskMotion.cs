using System.Net.Http;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;
using Momoka.Shell.Views;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    private async Task TaskMotionAsync()
    {
        var server = new ResourceOptionsServer();
        using var fixture = CreateFixture(server);
        await fixture.SelectAsync();
        fixture.Settings.MoviePilot.Enabled = true;
        fixture.Settings.MoviePilot.Url = "https://moviepilot.invalid:3001";
        fixture.Settings.MoviePilot.Username = "fixture";
        new MoviePilotCredentials(PassthroughSecretProtector.Instance).SetPassword(fixture.Settings.MoviePilot, "fixture");
        var service = (MoviePilotService)fixture.Services.GetService(typeof(MoviePilotService))!;
        var view = new MoviePilotVersionsView();
        var preference = HomeMotion.PreferenceEnabled;
        MoviePilotDownloadDialog? dialog = null;
        _root.Children.Add(view);
        try
        {
            ResizeProbeClient(1100, 880);
            HomeMotion.ApplyPreference(true);
            view.Attach(service, fixture.Launcher);
            await view.SearchAsync("测试资源");
            await LayoutAsync(view);
            var list = Get<ItemsView>(Get<MoviePilotResourceBrowser>(view, "Browser"), "ResourceList");
            var rows = view.ViewModel.Browser.Rows;
            Require(rows.Count == 3, "匿名下载列表缺少测试条目");
            await CheckAsync(rows[0], MoviePilotDownloadState.Idle);
            await CheckAsync(rows[0], MoviePilotDownloadState.Failed);
            await CheckAsync(rows[0], MoviePilotDownloadState.Done);
            await CheckAsync(rows[1], MoviePilotDownloadState.Uncertain);
            HomeMotion.ApplyPreference(false);
            await CheckAsync(rows[2], MoviePilotDownloadState.Done);
            HomeMotion.ApplyPreference(true);
            await view.SearchAsync("测试资源");
            await LayoutAsync(view);
            var acceptedAgain = view.ViewModel.Browser.Rows[0];
            var acceptedCard = await FindCardAsync(acceptedAgain);
            var acceptedMark = Descendants(acceptedCard).OfType<FontIcon>().Single(icon => icon.Name == "DownloadSubmittedMark");
            await UntilAsync(() => acceptedMark.Visibility == Visibility.Visible && acceptedMark.Opacity == 1);
            Require(acceptedAgain.State == MoviePilotDownloadState.Done && HomeMotion.CurrentBoard(acceptedMark) is null,
                "搜索结果回填已加入状态不应重复播放成功动效");
            await SaveRenderAsync(view, "micro-download-render.png");

            async Task<ItemContainer> FindCardAsync(MoviePilotResourceRow row)
            {
                ItemContainer? card = null;
                await UntilAsync(() => (card = Descendants(list).OfType<ItemContainer>()
                    .FirstOrDefault(item => item.IsLoaded && Descendants(item).OfType<Button>()
                        .Any(button => button.Name == "OpenTorrentPage" && ReferenceEquals(button.Tag, row)))) is not null);
                return card!;
            }

            async Task CheckAsync(MoviePilotResourceRow row, MoviePilotDownloadState expected)
            {
                var card = await FindCardAsync(row);
                var mark = Descendants(card!).OfType<FontIcon>().Single(icon => icon.Name == "DownloadSubmittedMark");
                var label = Descendants(card!).OfType<TextBlock>().Single(text => text.Name == "DownloadStatus");
                var before = server.Downloads.Count;
                var reply = server.PendingDownload = Pending<bool>();
                new ItemContainerAutomationPeer(card!).Invoke();
                await UntilAsync(() => (dialog = VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
                    .SelectMany(popup => Descendants(popup.Child)).OfType<MoviePilotDownloadDialog>()
                    .FirstOrDefault()) is { IsPrimaryButtonEnabled: true });
                var operation = row.DownloadCommand.ExecutionTask!;
                var cancel = expected == MoviePilotDownloadState.Idle;
                await InvokeMediaCardDialogAsync(dialog!, cancel ? "CloseButton" : "PrimaryButton");
                if (!cancel)
                {
                    await UntilAsync(() => server.Downloads.Count == before + 1);
                    Require(mark.Visibility == Visibility.Collapsed && HomeMotion.CurrentBoard(mark) is null,
                        "等待加入下载回执时提前出现成功勾号");
                    if (expected == MoviePilotDownloadState.Failed) reply.TrySetException(new MoviePilotDownloadConfirmationRequiredException());
                    else if (expected == MoviePilotDownloadState.Uncertain) reply.TrySetException(new HttpRequestException("fixture"));
                    else reply.TrySetResult(true);
                }
                await operation;
                dialog = null;
                var submitted = expected == MoviePilotDownloadState.Done;
                await UntilAsync(() => mark.Visibility == (submitted ? Visibility.Visible : Visibility.Collapsed)
                    && label.Text == row.StatusText);
                Require(row.State == expected && server.Downloads.Count == before + (cancel ? 0 : 1)
                    && (mark.Visibility == Visibility.Visible) == submitted && label.Text == row.StatusText,
                    $"加入下载状态不符，预期 {expected}，实际 {row.State}，标记 {mark.Visibility}");
                if (submitted && HomeMotion.AnimationsEnabled)
                    await SampleLibraryMotionAsync("资源加入下载", mark, () => mark.Opacity);
                else Require(HomeMotion.CurrentBoard(mark) is null, "无回执或已关闭动画时仍在播放");
                await UntilAsync(() => HomeMotion.CurrentBoard(mark) is null && mark.Opacity == 1);
            }
        }
        finally
        {
            server.PendingDownload?.TrySetCanceled();
            dialog?.Hide();
            view.Release();
            _root.Children.Remove(view);
            HomeMotion.ApplyPreference(preference);
        }
    }
}
