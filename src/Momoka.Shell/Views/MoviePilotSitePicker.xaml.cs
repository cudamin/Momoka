using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotSitePicker : UserControl
{
    private MoviePilotSitePickerViewModel _viewModel = new();
    private string _label = "搜索站点";
    private Task<ContentDialogResult>? _opening;
    private int _visit;
    private bool _confirming;

    // 同一次提交只允许一个调用者消费确认。换页、换源或切换连接时废弃尚未返回的选择。
    internal async Task<bool> ConfirmSearchAsync()
    {
        if (_confirming || _opening is { IsCompleted: false }) return false;
        var visit = _visit;
        var owner = ViewModel;
        if (!owner.IsCurrentConnection) return false;
        _confirming = true;
        try
        {
            if (owner.DirectSearchWithDefaultSites)
            {
                owner.RefreshSelection();
                return owner.IsCurrentConnection; // 搜索视图模型负责校验站点目录、提示失败及重试。
            }
            else
            {
                SearchOnConfirm = true;
                if (await OpenAsync() != ContentDialogResult.Primary) return false;
            }
            return visit == _visit && ReferenceEquals(owner, ViewModel) && owner.IsCurrentConnection && owner.HasSelection;
        }
        catch (InvalidOperationException error)
        {
            Momoka.Diagnostics.Log.Warn("moviepilot", "站点选择暂不可用", error);
            return false;
        }
        finally { _confirming = false; }
    }

    public bool SearchOnConfirm { get; set; }

    /// <summary>独立站点表的旧双按钮模式。搜索提交只使用 SearchOnConfirm。</summary>
    public bool SearchNow { get; set; }

    public event EventHandler? SearchRequested;
    internal MoviePilotSiteDialog? CurrentDialog { get; private set; }

    public MoviePilotSitePicker() => InitializeComponent();

    /// <summary>
    /// 这一颗选择器用的视图模型。搜索时的弹窗宿主由页面/窗口在 <c>Attach</c> 里交进来；设置页那张卡是
    /// 模板里的控件，只能靠 <c>x:Bind</c> 把行的这一份写进来，所以它得是可设的。
    /// </summary>
    public MoviePilotSitePickerViewModel ViewModel
    {
        get => _viewModel;
        set
        {
            if (ReferenceEquals(_viewModel, value)) return;
            ClosePopup();
            _viewModel = value;
            Bindings.Update();
        }
    }

    /// <summary>
    /// 左边那行字。默认是「搜索站点」；设置页那一条要说清它管的是默认值，所以写「默认搜索站点」。
    /// 属性直接落到控件上而不是走绑定：它只在建模板时写一次，包一层依赖属性换不来什么。
    /// </summary>
    public string Label
    {
        get => _label;
        set
        {
            _label = value;
            if (SiteLabel is not null) SiteLabel.Text = value;
        }
    }

    internal void Attach(MoviePilotSitePickerViewModel viewModel) => ViewModel = viewModel;

    private async void OnChooseSites(object sender, RoutedEventArgs args) => await OpenAsync();

    /// <summary>用户按钮和运行探针共用同一路径；重复打开共享在飞任务，不叠两张模态表。</summary>
    internal Task<ContentDialogResult> OpenAsync()
    {
        if (_opening is { IsCompleted: false }) return _opening;
        return _opening = ShowDialogAsync();
    }

    private async Task<ContentDialogResult> ShowDialogAsync()
    {
        ViewModel.RefreshConnection();
        if (XamlRoot is null || !ViewModel.IsCurrentConnection) return ContentDialogResult.None;
        var owner = ViewModel;
        var searchOnConfirm = SearchOnConfirm;
        var searchNow = SearchNow;
        owner.RefreshSelection();
        // 选择器通常从搜索浮层继承主题。独立弹窗离开原树后要显式传入已生效的值。
        var dialog = new MoviePilotSiteDialog(owner, searchOnConfirm, searchNow) { XamlRoot = XamlRoot, RequestedTheme = ActualTheme };
        CurrentDialog = dialog;
        try
        {
            var result = await dialog.ShowAsync();
            // 换宿主/连接、离页关闭均不能借用旧弹窗的确认发起新搜索。
            var searched = searchOnConfirm ? result == ContentDialogResult.Primary : searchNow && dialog.Searched;
            if (searched && ReferenceEquals(owner, ViewModel) && dialog.ViewModel.IsDraftOwnerCurrent)
                SearchRequested?.Invoke(this, EventArgs.Empty);
            return result == ContentDialogResult.Primary && !dialog.ViewModel.IsDraftOwnerCurrent
                ? ContentDialogResult.None : result;
        }
        finally
        {
            dialog.ViewModel.Dispose();
            if (ReferenceEquals(CurrentDialog, dialog)) CurrentDialog = null;
        }
    }

    internal void ClosePopup()
    {
        _visit++;
        CurrentDialog?.Hide();
    }
}
