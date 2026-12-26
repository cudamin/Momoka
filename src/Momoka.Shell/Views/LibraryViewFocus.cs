using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Momoka.Shell.Views;

/// <summary>显示设置切换视图时，阻止 ItemsView 把面板焦点移给正在回收的旧容器。</summary>
internal static class LibraryViewFocus
{
    internal static void Apply(ItemsView wall, bool keepPanelFocus, Action apply)
    {
        if (keepPanelFocus) wall.GettingFocus += PreventRecycledFocus;
        try { apply(); }
        finally
        {
            if (keepPanelFocus) wall.GettingFocus -= PreventRecycledFocus;
        }
    }

    private static void PreventRecycledFocus(object sender, GettingFocusEventArgs args)
    {
        if (args.NewFocusedElement is ItemContainer && args.FocusState == FocusState.Programmatic) args.TryCancel();
    }
}
