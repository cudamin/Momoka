using Momoka.Shell.ViewModels;
using Windows.System;

namespace Momoka.Shell.Views;

/// <summary>资源卡与其他来源行共用。按钮可能先处理按下事件，整行调用却在打开网页之后才到。</summary>
internal sealed class MoviePilotResourceInput
{
    private readonly MoviePilotCardActionGuard _guard = new();

    internal MoviePilotResourceInput(FrameworkElement list)
    {
        list.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) => Begin(e.OriginalSource)), handledEventsToo: true);
        list.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => _guard.Press(null)), handledEventsToo: true);
        // 在按钮处理激活键前记录来源，Tab 或方向键移开焦点时清除上次操作。
        list.PreviewKeyDown += (_, e) => BeginKey(e.Key, e.OriginalSource);
        list.Unloaded += (_, _) => _guard.Press(null);
    }

    internal void BeginKey(VirtualKey key, object source)
    {
        if (key is VirtualKey.Enter or VirtualKey.Space or VirtualKey.GamepadA) Begin(source);
        else _guard.Press(null);
    }

    internal void Begin(object source)
    {
        // 命中的可能是按钮里的图标或文字，按实际模板取当前绑定行。
        for (var node = source as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not Button { Tag: MoviePilotResourceRow row }) continue;
            _guard.Press(row);
            return;
        }
        _guard.Press(null);
    }

    internal bool Consume(MoviePilotResourceRow row) => _guard.Consume(row);
}
