using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

/// <summary>搜索框保留原生查询键的输入与提交行为，站点选择在提交时单独处理。</summary>
internal static class SearchSiteSlot
{
    internal static bool ConfigureSubmit(AutoSuggestBox box)
    {
        box.ApplyTemplate();
        if (Find<Button>(box, "QueryButton") is not { } query) return false;
        // WinUI 原生模板把 QueryButton 固定为 32 DIP；只拓宽点击区，不替换 Icon 或 Click，
        // AutoSuggestBox 仍负责回车、清除和 QuerySubmitted（模板重建后也要重新应用）。
        query.Width = 64;
        query.MinWidth = 64;
        query.Height = 32;
        query.IsTabStop = true;
        AutomationProperties.SetAccessibilityView(query, AccessibilityView.Content);
        AutomationProperties.SetAutomationId(query, "SearchSubmit");
        var label = UiText.Translate("搜索");
        AutomationProperties.SetName(query, label);
        ToolTipService.SetToolTip(query, label);
        return true;
    }

    /// <summary>视觉树里第一个这种东西。找不到就是 null —— 模板还没建出来不是错。</summary>
    internal static T? Find<T>(DependencyObject node, string name) where T : FrameworkElement
    {
        if (node is T hit && hit.Name == name) return hit;

        var children = VisualTreeHelper.GetChildrenCount(node);
        for (var index = 0; index < children; index++)
            if (Find<T>(VisualTreeHelper.GetChild(node, index), name) is { } found) return found;

        return null;
    }
}
