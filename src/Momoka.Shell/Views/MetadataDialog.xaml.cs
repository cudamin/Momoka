using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

/// <summary>
/// 需求 6 的「编辑」：the form. Every rule about what the fields mean lives in
/// <see cref="ItemMetadataEdit"/>; this class only moves text between that record and the boxes, and
/// keeps 保存 switched off while the record says there is a problem.
/// <para>
/// The boxes are the state, not a copy of it — <see cref="Edit"/> is read out of them on demand rather
/// than kept in a field and synchronised. A field would have to be updated from nine
/// <c>TextChanged</c> handlers and would be wrong for exactly as long as one of them was missing.
/// </para>
/// </summary>
public sealed partial class MetadataDialog : ContentDialog
{
    private readonly Func<ItemMetadataEdit, Task<bool>> _save;
    private bool _saving;
    public bool Changed { get; private set; }
    /// <param name="item">
    /// The item being edited. Needed for two things the form cannot infer from the values: whose name to
    /// put in the subtitle, and whether 季号/集号 apply at all.
    /// </param>
    public MetadataDialog(EmbyItem item, ItemMetadataEdit edit, Func<ItemMetadataEdit, Task<bool>>? save = null)
    {
        _save = save ?? (_ => Task.FromResult(false));
        InitializeComponent();
        PrimaryButtonClick += OnSave;
        Closing += OnClosing;

        // 同 ConfirmDialog 里那段说明：对话框摆在 XamlRoot 的浮层根上，从提出它的那棵树上继承不到主题，不点明
        // 就按 Windows 的应用模式来 —— 用户在晴昼（唯一那套浅色）下会得到一张深色的表。
        RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;

        // The title says what is being done; this says what it is being done to. Worth the line: the
        // menu that opened this dialog is gone by the time it is up, and a form full of somebody else's
        // 简介 is easy to mistake for the right one.
        Title = $"{Title} — {item.Name}";

        NameBox.Text = edit.Name;
        OriginalTitleBox.Text = edit.OriginalTitle;
        SortNameBox.Text = edit.SortName;
        OverviewBox.Text = edit.Overview;
        OfficialRatingBox.Text = edit.OfficialRating;
        CommunityRatingBox.Text = edit.CommunityRating;
        CriticRatingBox.Text = edit.CriticRating;
        ProductionYearBox.Text = edit.ProductionYear;
        PremiereDateBox.Text = edit.PremiereDate;
        GenresBox.Text = edit.Genres;
        TagsBox.Text = edit.Tags;
        ParentIndexBox.Text = edit.ParentIndexNumber;
        IndexBox.Text = edit.IndexNumber;

        // A season numbers itself with IndexNumber, an episode with both; everything else has neither,
        // and offering a 集号 box on a film is offering to write a field the server will ignore.
        switch (item.Type)
        {
            case EmbyItemType.Episode:
                IndexRow.Visibility = Visibility.Visible;
                break;

            case EmbyItemType.Season:
                IndexRow.Visibility = Visibility.Visible;
                ParentIndexBox.Visibility = Visibility.Collapsed;

                // The one box a season shows is its own number, which lives in IndexNumber — the same
                // field an episode calls 集号. Relabelled rather than remapped, so what is saved is
                // still the field that was read.
                IndexBox.Header = ParentIndexBox.Header;
                Grid.SetColumn(IndexBox, 0);
                Grid.SetColumnSpan(IndexBox, 2);
                break;
        }

        Validate();
    }

    /// <summary>The form as it now stands, captured before each save and read by <see cref="Validate"/>.</summary>
    public ItemMetadataEdit Edit => new()
    {
        Name = NameBox.Text,
        OriginalTitle = OriginalTitleBox.Text,
        SortName = SortNameBox.Text,
        Overview = OverviewBox.Text,
        OfficialRating = OfficialRatingBox.Text,
        CommunityRating = CommunityRatingBox.Text,
        CriticRating = CriticRatingBox.Text,
        ProductionYear = ProductionYearBox.Text,
        PremiereDate = PremiereDateBox.Text,
        Genres = GenresBox.Text,
        Tags = TagsBox.Text,
        IndexNumber = IndexBox.Text,
        ParentIndexNumber = ParentIndexBox.Text
    };

    // ContentDialog 只设上限会随短标题缩到最小宽度，错误出现时又会伸长。沿用同类多列表单的正文限制。
    private void OnDialogSizeChanged(object sender, SizeChangedEventArgs args)
    {
        DialogBody.Width = Math.Clamp(args.NewSize.Width - 80, 0, 672);
    }

    private void OnEdited(object sender, TextChangedEventArgs e) => Validate();

    /// <summary>
    /// Disables 保存 rather than rejecting the click. A dialog that closes and then complains has
    /// already thrown the typing away, and there is no way to put it back.
    /// </summary>
    private void Validate()
    {
        if (_saving) return;
        var problem = Edit.Problem;

        Problem.Message = UiText.Translate(problem ?? string.Empty);
        Problem.IsOpen = problem is not null;
        IsPrimaryButtonEnabled = problem is null;
    }

    private async void OnSave(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_saving) return;
        var edit = Edit;
        if (edit.Problem is not null) { Validate(); return; }
        var deferral = args.GetDeferral();
        _saving = true;
        IsPrimaryButtonEnabled = false;
        EditorScroll.IsEnabled = false;
        SavingProgress.Visibility = Visibility.Visible;
        Problem.IsOpen = false;
        try
        {
            Changed = await _save(edit).ConfigureAwait(true);
            args.Cancel = false;
        }
        catch (Exception error)
        {
            Log.Warn("ui", "编辑元数据保存失败", error);
            Problem.Message = UiText.Format("保存失败：{0}。输入已保留，可以重试或取消。", Failure.Describe(error));
            Problem.IsOpen = true;
        }
        finally
        {
            _saving = false;
            EditorScroll.IsEnabled = true;
            SavingProgress.Visibility = Visibility.Collapsed;
            IsPrimaryButtonEnabled = Edit.Problem is null;
            deferral.Complete();
        }
    }

    private void OnClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (_saving) args.Cancel = true;
    }
}
