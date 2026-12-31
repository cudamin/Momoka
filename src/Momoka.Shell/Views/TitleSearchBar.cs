using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

/// <summary>标题栏的寿命长于页面，只向当前可见的搜索页转交编辑。窄窗由页面接回输入。</summary>
internal sealed class TitleSearchBar
{
    private readonly AutoSuggestBox _box;
    private readonly ComboBox _source;
    private readonly Func<LibraryPage?> _current;
    private readonly string _hint;
    private LibraryPage? _page;
    private bool _syncing;

    internal TitleSearchBar(AutoSuggestBox box, ComboBox source, Action activate, Func<LibraryPage?> current)
    {
        _box = box;
        _source = source;
        _current = current;
        _hint = box.PlaceholderText;
        source.SelectionChanged += (_, _) =>
        {
            if (_syncing || source.SelectedIndex < 0 || source.Visibility != Visibility.Visible) return;
            var selected = source.SelectedIndex;
            activate();
            current()?.ChooseSearchSource(selected);
        };
        source.DropDownClosed += (_, _) =>
        {
            if (_page is not null && source.Visibility == Visibility.Visible) box.Focus(FocusState.Programmatic);
        };
        box.Loaded += (_, _) => Refresh();
        box.SizeChanged += (_, _) => Refresh();
    }

    internal void Sync(bool shown, bool enabled)
    {
        var page = shown ? _current() : null;
        if (!ReferenceEquals(_page, page))
        {
            var previous = _page;
            _page = page;
            previous?.SetTitleInput(null, null);
            if (page is null)
            {
                _box.Text = string.Empty;
            }
            else page.SetTitleInput(_box, Refresh);
        }
        if (page is null) _box.PlaceholderText = enabled ? _hint : UiText.Translate("搜索媒体库");
        _source.Visibility = shown && enabled ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }

    private void Refresh()
    {
        _syncing = true;
        try
        {
            var selected = _page?.SelectedSearchSource ?? 0;
            if (_source.SelectedIndex != selected) _source.SelectedIndex = selected;
            SearchField.Layout(_box, _source, _box.Width);
        }
        finally { _syncing = false; }
    }
}

/// <summary>来源控件仅占用左端的编辑留白，清除、回车、查询键仍由原生模板处理。</summary>
internal static class SearchField
{
    internal static void Layout(AutoSuggestBox box, ComboBox source, double width)
    {
        if (!box.IsLoaded || box.Visibility != Visibility.Visible || !(width > 0)) return;
        SearchSiteSlot.ConfigureSubmit(box);
        if (SearchSiteSlot.Find<TextBox>(box, "TextBox") is not { } editor) return;
        var left = 10d;
        if (source.Visibility == Visibility.Visible)
        {
            AutomationProperties.SetName(source, UiText.Translate("搜索来源"));
            for (var i = 0; i < source.Items.Count; i++)
            {
                if (source.Items[i] is ComboBoxItem { Content: TextBlock text })
                    text.Text = SearchHeaderText.Label(i, width);
            }
            var moviePilot = source.SelectedIndex is 1 or 2 or 3;
            source.Width = !moviePilot || width < 340 ? 96 : width < 520 ? 112 : 148;
            left = source.Width + 12;
        }
        if (editor.Padding.Left != left) editor.Padding = new Thickness(left, 0, 6, 0);
    }
}
