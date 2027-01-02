using Momoka.Emby;
using Momoka.Infrastructure;
using Momoka.MoviePilot;
using Momoka.Shell.Media;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.ViewModels;

public sealed partial class HomeViewModel
{
    private MoviePilotHomeSubscriptions? _librarySubscriptions;
    private Action<string>? _openSubscriptionLibrary;
    private readonly Dictionary<string, MoviePilotLibraryEntry> _moviePilotLibraries = new(StringComparer.Ordinal);

    /// <summary>
    /// 一张订阅入口卡和它那份海报来源。封面预设要的逐张海报与合成封面共用同一组去重后的地址；
    /// 取图任务随卡片一起取消；临时离页保留已解码图片，换连接或弃卡时整份释放。
    /// </summary>
    private sealed class MoviePilotLibraryEntry(string key, CardItem card, IReadOnlyList<string> urls,
        Func<string, CancellationToken, Task<byte[]>> fetch)
    {
        internal string Key { get; } = key;
        internal CardItem Card { get; } = card;
        internal IReadOnlyList<string> Urls { get; } = urls;
        internal Func<string, CancellationToken, Task<byte[]>> Fetch { get; } = fetch;

        /// <summary>预设用的一组小海报；null 表示还没取到。</summary>
        internal IReadOnlyList<BitmapImage>? Tiles { get; set; }
        internal int TileWidth { get; set; }

        /// <summary>在途的那一趟，同一张卡不重复下载。</summary>
        internal Task<IReadOnlyList<BitmapImage>>? TileLoad { get; set; }

        internal CancellationTokenSource? TileLifetime { get; set; }

        /// <summary>上一次一张都没取到的时刻；冷却期内不再反复请求同一批坏地址。</summary>
        internal DateTime TileFailedAt { get; set; }

        internal void CancelTiles()
        {
            TileLifetime?.Cancel();
            TileLifetime = null;
            TileLoad = null;
        }

        /// <summary>暂时离页只停止请求和显示，已解码海报留给同一连接的暖返回。</summary>
        internal void Suspend()
        {
            CancelTiles();
            Card.AbandonPoster();
        }

        /// <summary>换连接或这张入口不再需要时整份放掉。</summary>
        internal void Release()
        {
            Suspend();
            Tiles = null;
        }
    }

    internal void UseMoviePilotLibrary(MoviePilotHomeSubscriptions subscriptions, Action<string>? open)
    {
        if (!ReferenceEquals(subscriptions, _librarySubscriptions))
            ClearMoviePilotLibraries();
        _librarySubscriptions = subscriptions;
        _openSubscriptionLibrary = open;
        RefreshMoviePilotLibrary();
    }

    private void ClearMoviePilotLibraries()
    {
        foreach (var entry in _moviePilotLibraries.Values) entry.Release();
        _moviePilotLibraries.Clear();
    }

    internal void RefreshMoviePilotLibrary()
    {
        if (!_active || !SyncMoviePilotLibrary()) return;
        PublishShelfLayout();
        ShowEmptyNotice = Shelves.Count == 0 && LibraryShelf is null;
    }

    // Two local navigation cards share the already-loaded subscriptions. Neither becomes a server
    // library or enters a media snapshot; missing artwork does not remove the category entrance.
    private bool SyncMoviePilotLibrary()
    {
        var entry = _all.FirstOrDefault(entry => entry.Row.Key == HomeLayout.Libraries);
        if (entry.Shelf is null || _images is not { } images) return false;
        var cards = entry.Shelf.Cards;
        if (_active && entry.Row.Visible && _openSubscriptionLibrary is not null
            && _librarySubscriptions is { Service: { Available: true } service } owner)
        {
            var fetch = service.CaptureImageFetcher();
            foreach (var category in new[] { owner.Movies, owner.Series })
            {
                var key = category.Key;
                var current = category.Cards.Where(row => owner.ViewModel.Owns(row) && row.UsesImages(fetch)
                    && service.IsCurrentSubscription(row.Subscription)).ToArray();
                _moviePilotLibraries.TryGetValue(key, out var kept);
                // 合成封面只要前四张；九宫格预设最多要九张。两组地址同源，卡片按预设各取所需。
                // Attach 会先清空订阅行再重读。这个过渡空态不能抹掉同连接已成功的封面；
                // 成功读回的空分类仍按空列表更新，换连接也绝不借用上一份图片。
                var urls = current.Length == 0 && kept is not null && ReferenceEquals(kept.Fetch, fetch)
                    && (!owner.ViewModel.IsReady || owner.ViewModel.WallListFailed) ? kept.Urls
                    : MoviePilotLibraryArtwork.Select(current.Select(row => row.Subscription),
                        MoviePilotLibraryArtwork.WallPosters);
                if (kept is null
                    || !kept.Urls.SequenceEqual(urls, StringComparer.Ordinal) || !ReferenceEquals(kept.Fetch, fetch))
                {
                    kept?.Release();
                    var coverUrls = urls.Take(MoviePilotLibraryArtwork.CoverPosters).ToArray();
                    var card = new CardItem(new EmbyItem
                    {
                        Id = key,
                        Name = category.Title,
                        Type = EmbyItemType.CollectionFolder
                    }, images, CardSize.LibraryWidth, wide: true, subtitle: "", indicators: false,
                        navigate: () =>
                        {
                            if (Current()) _openSubscriptionLibrary?.Invoke(key);
                        },
                        fetchPoster: coverUrls.Length == 0 ? null : async token =>
                        {
                            if (!Current()) throw new OperationCanceledException();
                            var bytes = await MoviePilotLibraryCoverLoader.LoadAsync(coverUrls, async (url, ct) =>
                            {
                                if (!Current()) throw new OperationCanceledException(ct);
                                return await fetch(url, ct).ConfigureAwait(true);
                            }, token).ConfigureAwait(true);
                            if (!Current()) throw new OperationCanceledException();
                            return bytes;
                        });
                    _moviePilotLibraries[key] = new MoviePilotLibraryEntry(key, card, urls, fetch);
                }

                bool Current() => _active && ReferenceEquals(_librarySubscriptions, owner)
                    && ReferenceEquals(owner.Service, service) && service.Available
                    && ReferenceEquals(service.CaptureImageFetcher(), fetch);
            }
        }
        else ClearMoviePilotLibraries();

        var changed = false;
        for (var index = cards.Count - 1; index >= 0; index--)
        {
            if (!cards[index].IsNavigation || !IsSubscriptionLibrary(cards[index].Item.Id)) continue;
            var replacement = _moviePilotLibraries.GetValueOrDefault(cards[index].Item.Id)?.Card;
            if (ReferenceEquals(cards[index], replacement)) continue;
            cards[index].AbandonPoster();
            if (replacement is null) cards.RemoveAt(index);
            else cards[index] = replacement;
            changed = true;
        }
        foreach (var library in _moviePilotLibraries.Values.ToArray())
        {
            if (cards.Contains(library.Card)) continue;
            cards.Add(library.Card);
            changed = true;
        }
        return ReorderLibraryEntries(cards) || changed;
    }

    private bool ReorderLibraryEntries(CardCollection cards)
    {
        var directory = HomeLibraryLayout.FromItems(_libraryViews)
            .Append(new HomeRowPlan(HomeLibraryLayout.SubscriptionLibraryKey, "MP 订阅库", Visible: true));
        var order = HomeLibraryLayout.Plan(_settings?.Settings.Ui.HomeLibraryEntries, directory)
            .Where(row => row.Visible).Select(row => row.Key)
            .Append(HomeLibraryLayout.SubscriptionLibraryKey).Distinct(StringComparer.Ordinal)
            .SelectMany(key => key == HomeLibraryLayout.SubscriptionLibraryKey
                ? new[] { key, HomeLayout.MoviePilotMovies, HomeLayout.MoviePilotSeries }
                : new[] { key })
            .Index().ToDictionary(pair => pair.Item, pair => pair.Index, StringComparer.Ordinal);

        // 目录外的库维持相对次序，非库卡始终在最后。相同顺序不向 WinUI 发送换位通知。
        int Rank(CardItem card)
        {
            if (card.IsNavigation) return IsSubscriptionLibrary(card.Item.Id) ? order[card.Item.Id] : int.MaxValue;
            return card.Item.Source is null ? int.MaxValue : order.GetValueOrDefault(HomeLayout.LibraryKey(card.Item), order.Count);
        }

        var sorted = cards.OrderBy(Rank).ToArray();
        var changed = false;
        for (var index = 0; index < sorted.Length; index++)
        {
            if (index >= cards.Count || ReferenceEquals(cards[index], sorted[index])) continue;
            var from = cards.IndexOf(sorted[index]);
            if (from < 0) continue;
            cards.Move(from, index);
            changed = true;
        }
        return changed;
    }

    private static bool IsSubscriptionLibrary(string key) =>
        key is HomeLayout.MoviePilotMovies or HomeLayout.MoviePilotSeries or HomeLibraryLayout.SubscriptionLibraryKey;
}
