using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.FnNas;

namespace Momoka.Shell.Views;

/// <summary>
/// 飞牛「编辑库封面」表（官方 0.9.8 的 Xhe/Jhe/Yhe/Ghe）：读 <c>mdb/getPoster</c>，选图上传
/// <c>image/temp/upload</c>（<c>image_type=poster</c>），保存 <c>mdb/setPoster</c>。
/// 协议解析与校验在 Core（<see cref="FnNasLibraryPoster"/> / <see cref="FnNasPosterUpload"/>），这里只搬状态。
/// </summary>
public sealed partial class FnNasLibraryPosterDialog : ContentDialog
{
    private readonly Func<Task<JsonObject>> _load;
    private readonly Func<byte[], string, Task<string>> _upload;
    private readonly Func<int, string?, Task> _save;
    private FnNasLibraryPoster? _current;
    private string _poster = "";
    private string _uploaded = "";
    private bool _busy;
    private bool _saving;
    public bool Changed { get; private set; }

    public FnNasLibraryPosterDialog(string libraryName, Func<Task<JsonObject>> load,
        Func<byte[], string, Task<string>> upload, Func<int, string?, Task> save)
    {
        InitializeComponent();
        RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        Title = "编辑库封面 · " + libraryName;
        AutomationProperties.SetAutomationId(this, "FnNasLibraryPosterDialog");
        _load = load;
        _upload = upload;
        _save = save;
        Opened += async (_, _) => await LoadAsync();
        Closing += (_, args) => { if (_saving) args.Cancel = true; };
    }

    private int SelectedType => SingleOption.IsChecked == true ? FnNasLibraryPoster.Single : FnNasLibraryPoster.Multiple;

    private async Task LoadAsync()
    {
        SetBusy(true);
        try
        {
            _current = FnNasLibraryPoster.Read(await _load());
            _poster = _current.Poster;
            MultipleOption.IsChecked = !_current.IsSingle;
            SingleOption.IsChecked = _current.IsSingle;
            PosterText.Text = _current.Summary;
            UploadText.Text = "";
            Problem.IsOpen = false;
        }
        catch (Exception error)
        {
            Problem.Message = $"读取库封面失败：{Failure.Describe(error)}";
            Problem.IsOpen = true;
        }
        finally { SetBusy(false); }
    }

    private void OnModeChanged(object sender, RoutedEventArgs e) => RefreshSave();

    private void RefreshSave()
    {
        if (_current is null) { IsPrimaryButtonEnabled = false; return; }
        var poster = _uploaded.Length > 0 ? _uploaded : _poster;
        IsPrimaryButtonEnabled = !_busy && FnNasLibraryPoster.Problem(SelectedType, poster) is null;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BusyBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        MultipleOption.IsEnabled = SingleOption.IsEnabled = PickButton.IsEnabled = !busy;
        RefreshSave();
    }

    private async void OnPick(object sender, RoutedEventArgs e)
    {
        if (_busy || _current is null) return;
        try
        {
            var picked = await FnNasPosterFile.PickAsync(XamlRoot);
            if (picked is null) return;
            SetBusy(true);
            UploadText.Text = $"正在上传 {picked.Value.Name}…";
            _uploaded = await _upload(picked.Value.Bytes, picked.Value.Name);
            UploadText.Text = $"已选择 {picked.Value.Name}，保存后生效";
            Problem.IsOpen = false;
        }
        catch (Exception error)
        {
            UploadText.Text = "";
            Problem.Message = $"选择图片失败：{Failure.Describe(error)}";
            Problem.IsOpen = true;
        }
        finally { SetBusy(false); }
    }

    private async void OnSave(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_saving || _busy || _current is null) return;
        var type = SelectedType;
        var poster = _uploaded.Length > 0 ? _uploaded : _poster;
        if (FnNasLibraryPoster.Problem(type, poster) is { } problem)
        {
            Problem.Message = problem;
            Problem.IsOpen = true;
            return;
        }

        var deferral = args.GetDeferral();
        _saving = true;
        SetBusy(true);
        try
        {
            await _save(type, poster);
            Changed = true;
            _saving = false;
            Hide();
        }
        catch (FnNasApiException error)
        {
            Problem.Message = FnNasLibraryPoster.SaveFailure(error.Code, $"保存失败：{Failure.Describe(error)}");
            Problem.IsOpen = true;
        }
        catch (Exception error)
        {
            Problem.Message = $"保存失败：{Failure.Describe(error)}";
            Problem.IsOpen = true;
        }
        finally
        {
            _saving = false;
            SetBusy(false);
            deferral.Complete();
        }
    }
}
