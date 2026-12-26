using Momoka.Shell.Localization;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

internal static class MoviePilotSearchDiagnosticsDialog
{
    internal static async Task ShowAsync(FrameworkElement owner, MoviePilotSearchDiagnosticsViewModel viewModel)
    {
        if (owner.XamlRoot is not { } root || !viewModel.TryGet(out var snapshot, out var service)) return;
        var panel = new StackPanel { Spacing = 8 };
        AddText(snapshot.PageOnly ? "仅统计最近完成的一页" : "统计本次完整搜索", "EgBodyStyle");
        AddText(UiText.Format("服务端候选 {0:N0} 项，保留 {1:N0} 项。", snapshot.Candidates, snapshot.Retained),
            "EgBodyStyle", translate: false);

        if (snapshot.Sites.Count > 0)
        {
            AddText("搜索站点", "EgPanelGroupHeadingStyle");
            foreach (var site in snapshot.Sites)
            {
                var outcome = UiText.Translate(site.Outcome switch
                {
                    "cooldown" => "冷却中，已跳过",
                    _ when !site.Attempted => "未发起请求",
                    "success" => "搜索成功",
                    "empty" => "未返回资源",
                    "error" => "请求失败",
                    _ => "结果未知"
                });
                var name = site.Name.Length > 0 ? site.Name : UiText.Translate("未知站点");
                AddText(UiText.Format("{0} · {1} · 返回 {2:N0} 项", name, outcome, site.RawCount),
                    "EgBodyStyle", translate: false);
            }
        }
        if (snapshot.Rejections.Count > 0)
        {
            AddText("资源排除原因", "EgPanelGroupHeadingStyle");
            foreach (var rejection in snapshot.Rejections)
            {
                var reason = UiText.Translate(rejection.Code switch
                {
                    "filter_params" => "不符合搜索筛选条件",
                    "filter_rules" => "未通过过滤规则",
                    "title_missing" => "缺少资源标题",
                    "scope_mismatch" => "季或集不在搜索范围",
                    "identity_mismatch" => "作品身份不匹配",
                    "type_mismatch" => "媒体类型不匹配",
                    "caller_filter" => "调用方筛选条件不符",
                    "duplicate" => "重复资源",
                    _ => "其他排除原因"
                });
                AddText(UiText.Format("{0} · {1:N0} 项", reason, rejection.Count),
                    "EgBodyStyle", translate: false);
            }
        }
        if (snapshot.Warnings.Count > 0)
        {
            AddText("搜索提醒", "EgPanelGroupHeadingStyle");
            foreach (var warning in snapshot.Warnings)
            {
                var message = UiText.Translate(warning.Code switch
                {
                    "rule_group_not_applicable" => "规则组不适用于本次搜索，已跳过。",
                    "rule_group_missing" => "未找到所选规则组，请检查 MoviePilot 配置。",
                    "rule_id_invalid" => "规则编号格式不正确，请检查 MoviePilot 配置。",
                    "rule_id_missing" => "规则组引用了不存在的规则，请检查 MoviePilot 配置。",
                    "rule_syntax_invalid" => "规则表达式有误，请检查 MoviePilot 配置。",
                    "provider_error" => "有站点请求失败。",
                    "provider_cooldown" => "有站点处于冷却中。",
                    "provider_outcome_unknown" => "未能确认部分站点的结果。",
                    _ => "MoviePilot 返回了其他搜索提醒。"
                });
                AddText(warning.RuleGroup.Length > 0 ? UiText.Format("{0} · {1}", warning.RuleGroup, message) : message,
                    "EgBodyStyle", translate: false);
            }
        }

        var scroll = new ScrollViewer { Padding = DialogControls.ScrollBarLane, Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var dialog = new ContentDialog
        {
            Style = (Style)Application.Current.Resources["EgPosterDialogStyle"],
            XamlRoot = root,
            RequestedTheme = owner.ActualTheme,
            Title = UiText.Translate("搜索诊断"),
            CloseButtonText = UiText.Translate("关闭对话框"),
            DefaultButton = ContentDialogButton.Close,
            Content = scroll
        };
        AutomationProperties.SetAutomationId(dialog, "MoviePilotSearchDiagnosticsDialog");
        AutomationProperties.SetAutomationId(panel, "MoviePilotSearchDiagnosticsContent");
        Resize();
        root.Changed += OnSizeChanged;
        viewModel.PropertyChanged += OnChanged;
        try { await MoviePilotDialog.ShowAsync(dialog, service); }
        finally
        {
            root.Changed -= OnSizeChanged;
            viewModel.PropertyChanged -= OnChanged;
        }

        void OnSizeChanged(XamlRoot sender, XamlRootChangedEventArgs args) => Resize();
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (!viewModel.TryGet(out var current, out _) || !ReferenceEquals(current, snapshot)) dialog.Hide();
        }
        void Resize() => scroll.MaxHeight = Math.Max(100, root.Size.Height - 210);
        void AddText(string value, string style, bool translate = true) => panel.Children.Add(new TextBlock
        {
            Text = translate ? UiText.Translate(value) : value,
            Style = (Style)Application.Current.Resources[style],
            TextWrapping = TextWrapping.Wrap
        });
    }
}
