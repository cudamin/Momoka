using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Momoka.Emby;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>页面持有权限订阅，回收的海报按当前卡片重新核对更多入口。</summary>
internal sealed class ItemMenuAvailability : IDisposable
{
    private static readonly ConditionalWeakTable<FrameworkElement, ItemMenuAvailability> Owners = new();
    private readonly FrameworkElement _page;
    private readonly EmbySession _session;
    private readonly IShellActions _shell;
    private readonly Func<CardItem, bool>? _canSelect;
    private readonly Func<CardItem, bool>? _listContext;
    private readonly Action? _header;
    private readonly Dictionary<PosterCard, CardItem> _posters = [];
    private bool _disposed;

    private ItemMenuAvailability(FrameworkElement page, EmbySession session, IShellActions shell,
        Func<CardItem, bool>? canSelect, Func<CardItem, bool>? listContext, Action? header)
    {
        _page = page;
        _session = session;
        _shell = shell;
        _canSelect = canSelect;
        _listContext = listContext;
        _header = header;
        session.PermissionsChanged += OnPermissionsChanged;
        session.SourcesChanged += OnChanged;
        shell.MoviePilotAvailabilityChanged += OnChanged;
        shell.VideoQueueChanged += OnChanged;
    }

    internal static void Attach(FrameworkElement page, EmbySession session, IShellActions shell,
        Func<CardItem, bool>? canSelect = null, Func<CardItem, bool>? listContext = null, Action? header = null)
    {
        Detach(page);
        var watch = new ItemMenuAvailability(page, session, shell, canSelect, listContext, header);
        Owners.Add(page, watch);
        watch.Refresh();
    }

    internal static void Detach(FrameworkElement page)
    {
        if (Owners.TryGetValue(page, out var watch)) watch.Dispose();
        Owners.Remove(page);
    }

    internal static void RefreshHeader(FrameworkElement page)
    {
        if (Owners.TryGetValue(page, out var watch)) watch._header?.Invoke();
    }

    internal static void RefreshPage(FrameworkElement page)
    {
        if (Owners.TryGetValue(page, out var watch)) watch.Refresh();
    }

    internal static void Refresh(PosterCard poster)
    {
        for (DependencyObject? node = poster; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is FrameworkElement owner && Owners.TryGetValue(owner, out var watch))
            {
                watch.UpdatePoster(poster);
                return;
            }
    }

    private void OnPermissionsChanged(object? sender, EmbySessionScope source) => QueueRefresh();
    private void OnChanged(object? sender, EventArgs args) => QueueRefresh();
    private void OnCardChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(CardItem.Watched)) QueueRefresh();
    }
    private void QueueRefresh() => _page.DispatcherQueue.TryEnqueue(() =>
    {
        if (!_disposed) Refresh();
    });

    private void Refresh()
    {
        var realized = new HashSet<PosterCard>();
        Visit(_page, realized);
        foreach (var poster in _posters.Keys.Where(poster => !realized.Contains(poster)).ToArray())
            Untrack(poster);
        _header?.Invoke();
    }

    private void Visit(DependencyObject parent, HashSet<PosterCard> realized)
    {
        if (parent is PosterCard poster)
        {
            realized.Add(poster);
            UpdatePoster(poster);
            return;
        }
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            Visit(VisualTreeHelper.GetChild(parent, index), realized);
    }

    private void UpdatePoster(PosterCard poster)
    {
        var card = poster.Card;
        if (_posters.TryGetValue(poster, out var previous) && !ReferenceEquals(previous, card))
            Untrack(poster);
        if (card is null) return;
        if (!_posters.ContainsKey(poster))
        {
            var observed = _posters.ContainsValue(card);
            _posters.Add(poster, card);
            if (!observed) card.PropertyChanged += OnCardChanged;
        }
        Refresh(card);
    }

    private void Untrack(PosterCard poster)
    {
        if (!_posters.Remove(poster, out var card)) return;
        if (!_posters.ContainsValue(card)) card.PropertyChanged -= OnCardChanged;
    }

    private void Refresh(CardItem? card)
    {
        if (card is null) return;
        card.SetMenuAvailability(card.IsCurrent && ItemCommands.HasCommands(_shell, card,
            canSelect: _canSelect?.Invoke(card) == true, listContext: _listContext?.Invoke(card) == true));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.PermissionsChanged -= OnPermissionsChanged;
        _session.SourcesChanged -= OnChanged;
        _shell.MoviePilotAvailabilityChanged -= OnChanged;
        _shell.VideoQueueChanged -= OnChanged;
        foreach (var card in _posters.Values.Distinct()) card.PropertyChanged -= OnCardChanged;
        _posters.Clear();
    }
}
