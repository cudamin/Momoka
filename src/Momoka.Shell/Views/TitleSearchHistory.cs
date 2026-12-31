using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Momoka.Emby;
using Momoka.Services;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

/// <summary>标题框只显示本机关键词，不为最近打开的作品下载海报或跳转详情。</summary>
public sealed partial class TitleSearchSuggestion
{
    internal TitleSearchSuggestion(EmbySessionScope scope, RecentSearchEntry entry, Action<TitleSearchSuggestion> remove)
    {
        Scope = scope;
        Entry = entry;
        RemoveCommand = new RelayCommand(() => remove(this));
    }

    internal TitleSearchSuggestion() { }
    internal EmbySessionScope? Scope { get; }
    internal RecentSearchEntry? Entry { get; }
    public string Term => Entry?.Term ?? string.Empty;
    public string Label => Entry?.Term ?? UiText.Translate("暂无最近搜索");
    public string RemoveLabel => UiText.Format("移除最近搜索：{0}", Term);
    public Visibility RemoveVisibility => Entry is null ? Visibility.Collapsed : Visibility.Visible;
    public IRelayCommand? RemoveCommand { get; }
    public override string ToString() => Label;
}

/// <summary>浏览页先在本地筛选，提交后才把编辑交给搜索页。标题框整个生命周期只订阅一次。</summary>
internal sealed class TitleSearchHistory
{
    private readonly AutoSuggestBox _box;
    private readonly TitleSearchBar _bar;
    private readonly EmbySession _session;
    private readonly ISettingsService _settings;
    private readonly Action _saveFailed;
    private readonly ObservableCollection<TitleSearchSuggestion> _items = [];
    private readonly SearchInputGuard _guard;
    private bool _filtering;

    internal TitleSearchHistory(AutoSuggestBox box, TitleSearchBar bar, EmbySession session,
        ISettingsService settings, Action saveFailed)
    {
        _box = box;
        _bar = bar;
        _session = session;
        _settings = settings;
        _saveFailed = saveFailed;
        _guard = new SearchInputGuard(() => _bar.Page?.CancelTyping(), Edit, Submit);
        box.ItemsSource = _items;
        box.GotFocus += (_, args) => _guard.Watch(args.OriginalSource);
        box.LostFocus += (_, _) => _filtering = false;
        box.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Windows.System.VirtualKey.Escape || _guard.IsComposing || !box.IsSuggestionListOpen) return;
            Close();
            args.Handled = true;
        };
        box.TextChanged += (_, args) =>
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput && args.CheckCurrent() && !_guard.IsComposing)
                Edit(box.Text);
        };
        box.QuerySubmitted += (_, args) =>
        {
            if (!_guard.TakeQuerySubmitted()) return;
            if (args.ChosenSuggestion is TitleSearchSuggestion selected)
            {
                if (selected.Scope?.IsAvailable == true && _items.Contains(selected)) Submit(selected.Term);
            }
            else Submit(args.QueryText ?? box.Text);
        };
    }

    internal void Show()
    {
        if (!_session.IsSignedIn || !_box.IsLoaded || _box.Visibility != Visibility.Visible) return;
        _box.Focus(FocusState.Programmatic);
        _filtering = true;
        Populate(string.Empty);
    }

    private void Edit(string text)
    {
        // 无匹配时列表暂时收起，退格回到匹配词后仍须继续筛选。
        if (_bar.Page is null || _filtering) Populate(text.Trim());
        _bar.Page?.ApplySearchEdit(text);
    }

    private void Populate(string filter)
    {
        // 与 EgPicker 一样，亚克力要和下方页面在同一窗口中才能模糊页面内容。
        if (!_box.IsSuggestionListOpen && SearchSiteSlot.Find<Popup>(_box, "SuggestionsPopup") is { } popup)
            popup.ShouldConstrainToRootBounds = true;
        _items.Clear();
        foreach (var scope in _session.Sources.Where(source => source.IsAvailable))
        {
            foreach (var entry in RecentSearch.Read(_settings.Settings.Ui, scope.Connection))
                if (entry.Term.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    _items.Add(new TitleSearchSuggestion(scope, entry, Remove));
        }
        if (_items.Count == 0 && filter.Length == 0) _items.Add(new TitleSearchSuggestion());
        _box.IsSuggestionListOpen = _items.Count > 0;
    }

    private void Remove(TitleSearchSuggestion suggestion)
    {
        if (suggestion.Scope is not { IsAvailable: true } scope || suggestion.Entry is not { } entry
            || !_items.Remove(suggestion)) return;
        var page = _bar.Page?.ViewModel;
        var row = page?.RecentSearches.FirstOrDefault(item => item.Entry == entry
            && ReferenceEquals(item.Card.Scope?.UserStateOwner, scope.UserStateOwner));
        RecentSearch.Remove(_settings.Settings.Ui, scope.Connection, entry);
        if (page is not null && row is not null) page.ForgetRecentRow(row);
        if (!_settings.TrySave()) _saveFailed();
        if (_items.Count == 0) Populate(_box.Text.Trim());
    }

    private void Submit(string text)
    {
        if (!_session.IsSignedIn || _box.Visibility != Visibility.Visible) return;
        Close();
        _bar.Submit(text);
    }

    private void Close()
    {
        _filtering = false;
        _box.IsSuggestionListOpen = false;
        _items.Clear();
    }

    internal void Reset(bool detach = false)
    {
        Close();
        if (detach) _bar.Sync(false, false);
        _bar.ClearDraft();
    }
}
