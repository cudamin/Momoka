using Microsoft.UI.Xaml.Markup;
using Windows.UI;

namespace Momoka.Shell;

/// <summary>主题字典加载时按自己的深浅档取色，不依赖尚未完成初始化的应用资源。</summary>
[MarkupExtensionReturnType(ReturnType = typeof(Color))]
public sealed class PaletteRoleExtension : MarkupExtension
{
    public string Theme { get; set; } = "";
    public string Role { get; set; } = "";

    protected override object ProvideValue() => ThemeHost.InitialColor(Theme, Role);
}
