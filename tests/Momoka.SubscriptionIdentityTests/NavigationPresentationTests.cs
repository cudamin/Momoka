using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Media;
using Momoka.Shell.ViewModels;

namespace Momoka.SubscriptionWallFixture;

internal static class NavigationPresentationTests
{
    internal static async Task<int> RunAsync(List<string> failures)
    {
        await KeepsPresentationAndRevokesAccess(failures, reattach: false);
        await KeepsPresentationAndRevokesAccess(failures, reattach: true);
        await CancelsImagesAndRejectsLateFetch(failures);
        await CancelsImagesAndRejectsLateDecode(failures);
        await CancelsPendingMaintenance(failures);
        return 5;
    }

    private static async Task KeepsPresentationAndRevokesAccess(List<string> failures, bool reattach)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions = [new { id = 1, name = "连续封面", type = "电视剧", state = "R", media_source = "themoviedb", media_id = "1", season = 1 }];
        await wall.Vm.ReloadAsync();
        var card = wall.Vm.Series.Single();
        var poster = new BitmapImage();
        var backdrop = new BitmapImage();
        var avatar = new BitmapImage();
        card.Poster = poster;
        card.Backdrop = backdrop;
        card.SubscriberAvatar = avatar;
        var mutations = 0;
        wall.Vm.Series.CollectionChanged += (_, _) => mutations++;
        wall.Vm.Wall.CollectionChanged += (_, _) => mutations++;
        if (!wall.Vm.Owns(card) || !wall.Vm.CanManage) failures.Add("navigation: live control was not active");

        wall.Vm.CancelForNavigation();

        if (mutations != 0 || wall.Vm.Series.Count != 1 || wall.Vm.Wall.Count != 1
            || !ReferenceEquals(card, wall.Vm.Series[0]) || !ReferenceEquals(card, wall.Vm.Wall[0]))
            failures.Add("navigation: removed the original source collection/card before animation capture");
        if (!ReferenceEquals(poster, card.Poster) || !ReferenceEquals(backdrop, card.Backdrop) || !ReferenceEquals(avatar, card.SubscriberAvatar)
            || wall.Vm.SeriesVisibility != Visibility.Visible)
            failures.Add("navigation: source artwork/section disappeared before animation capture");
        if (wall.Vm.Owns(card) || wall.Vm.CanManage || wall.Vm.Busy || wall.Vm.Working)
            failures.Add("navigation: departed source retained input or work permission");
        var reads = wall.Handler.Requests.Count;
        wall.Vm.SetWallActive(true);
        await wall.Vm.PollWallExecutionAsync();
        await wall.Vm.ReloadAsync();
        await wall.Vm.ManageAsync(card, MoviePilotSubscriptionAction.Search);
        if (wall.Handler.Requests.Count != reads) failures.Add("navigation: inactive source issued network work");

        if (reattach) wall.Vm.Attach(wall.Service);
        else wall.Vm.Cancel();
        if (wall.Vm.Series.Count != 0 || wall.Vm.Wall.Count != 0 || card.Poster is not null
            || card.Backdrop is not null || card.SubscriberAvatar is not null)
            failures.Add("navigation: next attach/full release retained the departed presentation");
    }

    private static async Task CancelsImagesAndRejectsLateFetch(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions = [new { id = 1, name = "在途封面", type = "电视剧", media_source = "themoviedb", media_id = "1", season = 1 }];
        await wall.Vm.ReloadAsync();
        var subscription = wall.Vm.Series.Single().Subscription;
        var card = new MoviePilotSubscriptionCard(subscription with
        {
            Media = subscription.Media with { PosterUrl = "https://wall.invalid/poster", BackdropUrl = "https://wall.invalid/backdrop" },
            ShowSubscriber = true,
            SubscriberAvatar = "https://wall.invalid/avatar"
        });
        wall.Vm.Series[0] = card;
        var pending = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokens = new List<CancellationToken>();
        card.BindImages((_, token) => { tokens.Add(token); return pending.Task; });
        PosterLoader.DecodeEndpoint = (_, _) => Task.FromResult(new BitmapImage());
        try
        {
            var loading = Task.WhenAll(card.LoadPosterAsync(wall.Service), card.LoadBackdropAsync(wall.Service), card.LoadSubscriberAvatarAsync(wall.Service));
            if (tokens.Count != 3) failures.Add("navigation image fetch: did not exercise all three pending requests");
            wall.Vm.CancelForNavigation();
            if (tokens.Any(token => !token.IsCancellationRequested)) failures.Add("navigation image fetch: source retained a pending image request");
            pending.SetResult([1]);
            await loading;
            if (card.Poster is not null || card.Backdrop is not null || card.SubscriberAvatar is not null)
                failures.Add("navigation image fetch: departed request published artwork after a late fetch");
        }
        finally { PosterLoader.DecodeEndpoint = null; }
    }

    private static async Task CancelsImagesAndRejectsLateDecode(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions = [new { id = 1, name = "解码中封面", type = "电视剧", media_source = "themoviedb", media_id = "1", season = 1 }];
        await wall.Vm.ReloadAsync();
        var subscription = wall.Vm.Series.Single().Subscription;
        var card = new MoviePilotSubscriptionCard(subscription with
        {
            Media = subscription.Media with { PosterUrl = "https://wall.invalid/poster", BackdropUrl = "https://wall.invalid/backdrop" },
            ShowSubscriber = true,
            SubscriberAvatar = "https://wall.invalid/avatar"
        });
        wall.Vm.Series[0] = card;
        var tokens = new List<CancellationToken>();
        card.BindImages((url, token) =>
        {
            tokens.Add(token);
            return Task.FromResult(new byte[] { url.EndsWith("/poster", StringComparison.Ordinal) ? (byte)0
                : url.EndsWith("/backdrop", StringComparison.Ordinal) ? (byte)1 : (byte)2 });
        });
        var decodes = Enumerable.Range(0, 3).Select(_ => new TaskCompletionSource<BitmapImage>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var started = new int[3];
        PosterLoader.DecodeEndpoint = (bytes, _) =>
        {
            started[bytes[0]]++;
            return decodes[bytes[0]].Task;
        };
        Task[] loading = [];
        try
        {
            loading = [card.LoadPosterAsync(wall.Service), card.LoadBackdropAsync(wall.Service), card.LoadSubscriberAvatarAsync(wall.Service)];
            if (tokens.Count != 3 || started.Any(count => count != 1) || loading.Any(task => task.IsCompleted))
                failures.Add("navigation image decode: all three decoders must be pending before cancellation");
            if (!wall.Service.IsCurrentSubscription(card.Subscription))
                failures.Add("navigation image decode: subscription identity was stale before cancellation");
            var artworkChanges = new List<string?>();
            card.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is nameof(card.Poster) or nameof(card.Backdrop) or nameof(card.SubscriberAvatar))
                    artworkChanges.Add(args.PropertyName);
            };

            wall.Vm.CancelForNavigation();

            if (!wall.Service.IsCurrentSubscription(card.Subscription))
                failures.Add("navigation image decode: navigation changed service identity instead of cancelling the image work");
            if (tokens.Any(token => !token.IsCancellationRequested)) failures.Add("navigation image decode: source retained an active image request");
            var labels = new[] { "poster", "backdrop", "avatar" };
            for (var index = 0; index < decodes.Length; index++)
            {
                decodes[index].SetResult(new BitmapImage());
                await loading[index];
                if (card.Poster is not null || card.Backdrop is not null || card.SubscriberAvatar is not null)
                    failures.Add("navigation image decode: late " + labels[index] + " decode repopulated departed artwork");
            }
            if (artworkChanges.Count != 0) failures.Add("navigation image decode: departed artwork emitted a late publication notification");
        }
        finally
        {
            foreach (var decode in decodes) decode.TrySetResult(new BitmapImage());
            await Task.WhenAll(loading);
            PosterLoader.DecodeEndpoint = null;
        }
    }

    private static async Task CancelsPendingMaintenance(List<string> failures)
    {
        using var wall = new WallHarness(HomeLayout.MoviePilotSeries);
        wall.Handler.Subscriptions = [new { id = 1, name = "在途维护", type = "电视剧", media_source = "themoviedb", media_id = "1", season = 1 }];
        await wall.Vm.ReloadAsync();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        wall.Handler.WaitForRefresh = pending.Task;
        var refresh = wall.Vm.WallRefreshResourcesAsync();
        if (!wall.Vm.WallRefreshBusy) failures.Add("navigation maintenance: pending request control was not active");
        var card = wall.Vm.Series.Single();
        wall.Vm.CancelForNavigation();
        await refresh;
        pending.TrySetResult();
        if (wall.Vm.WallRefreshBusy || !ReferenceEquals(card, wall.Vm.Series.FirstOrDefault()))
            failures.Add("navigation maintenance: cancelled request altered retained source");
    }
}
