using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.FnNas;

namespace Momoka.Shell.Views;

/// <summary>
/// 飞牛的人物编辑表。字段校验与整份对象回写归 <see cref="FnNasPersonEdit"/>，这里只搬文字和开关；
/// 锁定的字段保持禁用，保存时由 Core 跳过，不会把服务器上的原值改坏。
/// </summary>
public sealed partial class FnNasPersonEditDialog : ContentDialog
{
    private readonly JsonObject _original;
    private readonly Func<JsonObject, Task> _save;
    private bool _saving;
    public bool Changed { get; private set; }

    public FnNasPersonEditDialog(JsonObject detail, Func<JsonObject, Task> save)
    {
        InitializeComponent();
        RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        _original = (JsonObject)detail.DeepClone();
        _save = save;
        Closing += (_, args) => { if (_saving) args.Cancel = true; };

        Edit = FnNasPersonEdit.Read(detail);
        NameBox.Text = Edit.Name;
        BiographyBox.Text = Edit.Biography;
        OfficialBox.IsChecked = Edit.IsOfficial;
        NameBox.IsEnabled = !Edit.NameLocked;
        BiographyBox.IsEnabled = !Edit.BiographyLocked;
    }

    /// <summary>表上最后通过校验的那一份；保存前读到的一定是用户眼下看到的。</summary>
    public FnNasPersonEdit Edit { get; private set; }

    private void OnDialogSizeChanged(object sender, SizeChangedEventArgs args) =>
        FormBody.Width = DialogFormLayout.BodyWidth(args.NewSize.Width, (double)Resources["ContentDialogMaxWidth"]);

    private async void OnSave(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_saving) return;
        var edit = new FnNasPersonEdit(NameBox.Text, BiographyBox.Text, OfficialBox.IsChecked == true,
            Edit.NameLocked, Edit.BiographyLocked, Edit.ProfilePathLocked);
        if (edit.Problem is { } problem)
        {
            Problem.Message = problem;
            Problem.IsOpen = true;
            return;
        }

        Problem.IsOpen = false;
        var body = (JsonObject)_original.DeepClone();
        if (!edit.ApplyTo(body)) { Hide(); return; }
        var deferral = args.GetDeferral();
        _saving = true;
        IsPrimaryButtonEnabled = false;
        try
        {
            await _save(body).ConfigureAwait(true);
            Edit = edit;
            Changed = true;
            _saving = false;
            Hide();
        }
        catch (Exception error)
        {
            Problem.Message = $"保存失败：{Momoka.Diagnostics.Failure.Describe(error)}。输入已保留，可以重试或取消。";
            Problem.IsOpen = true;
        }
        finally
        {
            _saving = false;
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }
}
