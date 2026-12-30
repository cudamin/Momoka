using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Momoka.Shell;
using Momoka.Shell.Views;
using Windows.UI;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class SettingsCardPopupTests
{
    internal static void Register(Action<string, Action> test)
    {
        test("设置下拉：系统资源切换即撤普通叠层，释放后不再监听边框", () =>
        {
            var (combo, _, _) = Create();
            ComboBoxPopupChrome.SetSettingsCardMaterial(combo, true); combo.Load();
            var frame = (Border)combo.Parts["PopupBorder"];
            Assert.Equal(1, frame.PropertyCallbackCount);
            Windows.UI.ViewManagement.AccessibilitySettings.Contrast = true;
            frame.Background = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0));
            Assert.Null(Backdrop(combo).SystemBackdrop); Assert.Equal((byte)0, Fill(combo).A);
            Windows.UI.ViewManagement.AccessibilitySettings.Contrast = false;
            frame.Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
            Assert.True(Backdrop(combo).SystemBackdrop is MicaBackdrop);
            combo.Unload(); Assert.Equal(0, frame.PropertyCallbackCount);
        });
        test("设置下拉：同一 Popup 替换边框也恢复旧内容并连接新边框", () =>
        {
            var (combo, _, _) = Create();
            ComboBoxPopupChrome.SetSettingsCardMaterial(combo, true); combo.Load();
            var oldFrame = (Border)combo.Parts["PopupBorder"];
            var oldBackdrop = Backdrop(combo);
            combo.Parts["PopupBorder"] = new Border { Child = new Panel() };
            combo.SetValue(Control.TemplateProperty, new object());
            Assert.Null(oldBackdrop.SystemBackdrop); Assert.Equal(0, oldFrame.PropertyCallbackCount);
            Assert.True(oldFrame.Child is Panel and not Grid);
            Assert.True(Backdrop(combo).SystemBackdrop is MicaBackdrop);
            combo.Unload();
        });
        test("设置下拉：主岛只公布实际连接的底材，撤除时公布无底材", () =>
        {
            using var host = new Momoka.Shell.Windowing.HostWindow(); host.InitializeForTest();
            var root = (FrameworkElement)host.SourceForTest.Content!;
            Assert.Equal(MicaKind.BaseAlt, (MicaKind)root.Resources[SettingsCardPopupMaterial.WindowMicaKey]);
            host.UseBackdrop = false;
            Assert.Equal(false, root.Resources[SettingsCardPopupMaterial.WindowMicaKey]);
            MaterialFaults.MicaSupported = false; host.UseBackdrop = true;
            Assert.Equal(false, root.Resources[SettingsCardPopupMaterial.WindowMicaKey]);
        });
        test("设置下拉：加载才订阅，卸载释放且重入只订阅一次", () =>
        {
            var (combo, popup, _) = Create();
            ComboBoxPopupChrome.SetSettingsCardMaterial(combo, true);
            Assert.Equal(0, ThemeHost.Subscribers);
            combo.Load(); combo.Open(); combo.Open();
            Assert.Equal(1, ThemeHost.Subscribers);
            Assert.Equal(1, Backdrop(combo).Writes);
            Assert.Equal(MicaKind.Base, ((MicaBackdrop)Backdrop(combo).SystemBackdrop!).Kind);
            Assert.Null(popup.SystemBackdrop);
            var oldBackdrop = Backdrop(combo);
            combo.Unload(); Assert.Null(oldBackdrop.SystemBackdrop); Assert.Equal(0, ThemeHost.Subscribers);
            combo.Load(); combo.Open(); Assert.Equal(1, ThemeHost.Subscribers);
            ComboBoxPopupChrome.SetSettingsCardMaterial(combo, false);
            Assert.Null(popup.SystemBackdrop); Assert.Equal(0, combo.Resources.MergedDictionaries.Count);
            Assert.True(((Border)combo.Parts["PopupBorder"]).Child is Panel and not Grid);
            Assert.Equal(0, combo.PropertyCallbackCount);
        });
        test("设置下拉：页内画布合并一次并采用宿主 BaseAlt", () =>
        {
            var (combo, popup, root) = Create();
            root.Resources[SettingsCardPopupMaterial.WindowMicaKey] = MicaKind.BaseAlt;
            root.Background = new SolidColorBrush(Color.FromArgb(153, 20, 30, 40));
            ComboBoxPopupChrome.SetSettingsCardMaterial(combo, true); combo.Load();
            Assert.Equal(MicaKind.BaseAlt, ((MicaBackdrop)Backdrop(combo).SystemBackdrop!).Kind);
            var fill = Fill(combo);
            Assert.Equal((byte)158, fill.A);
            Assert.True(fill.R < 42 && fill.R > 20);
            combo.Unload();
        });
        test("设置下拉：实色卡片不再重复铺白，透明关闭摘底材", () =>
        {
            var (combo, popup, _) = Create();
            var card = (Border)combo.Parent!;
            card.Background = new SolidColorBrush(Color.FromArgb(255, 33, 44, 55));
            ThemeHost.SetTransparency(false);
            ComboBoxPopupChrome.SetSettingsCardMaterial(combo, true); combo.Load();
            Assert.Null(Backdrop(combo).SystemBackdrop);
            Assert.Equal(Color.FromArgb(255, 33, 44, 55), Fill(combo));
            combo.Unload();
        });
        test("设置下拉：宿主无底材与连接抛错均先落不透明回退，重开可恢复", () =>
        {
            var (combo, popup, root) = Create();
            root.Resources[SettingsCardPopupMaterial.WindowMicaKey] = false;
            ComboBoxPopupChrome.SetSettingsCardMaterial(combo, true); combo.Load();
            Assert.Null(Backdrop(combo).SystemBackdrop); Assert.Equal((byte)255, Fill(combo).A);
            root.Resources[SettingsCardPopupMaterial.WindowMicaKey] = MicaKind.Base;
            MaterialFaults.FailOnce("popup.Assign"); combo.Open();
            Assert.Null(Backdrop(combo).SystemBackdrop); Assert.Equal((byte)255, Fill(combo).A);
            combo.Open(); Assert.True(Backdrop(combo).SystemBackdrop is MicaBackdrop);
            Assert.Equal((byte)13, Fill(combo).A);
            combo.Unload();
        });
        test("设置下拉：高对比不涂普通主题，主题与模板替换后继续跟随", () =>
        {
            var (combo, popup, _) = Create();
            ComboBoxPopupChrome.SetSettingsCardMaterial(combo, true); combo.Load();
            Windows.UI.ViewManagement.AccessibilitySettings.Contrast = true;
            ThemeHost.Apply(ThemeHost.Palette(1));
            Assert.Null(Backdrop(combo).SystemBackdrop); Assert.Equal((byte)0, Fill(combo).A);
            Windows.UI.ViewManagement.AccessibilitySettings.Contrast = false;
            ((Border)combo.Parent!).Background = new SolidColorBrush(Color.FromArgb(179, 255, 255, 255));
            combo.ChangeTheme(ElementTheme.Light); Assert.Equal((byte)179, Fill(combo).A);
            var oldFrame = (Border)combo.Parts["PopupBorder"];
            var oldBackdrop = Backdrop(combo);
            var second = new Border { Child = new Panel() };
            combo.Parts["Popup"] = new Popup(); combo.Parts["PopupBorder"] = second;
            combo.SetValue(Control.TemplateProperty, new object());
            Assert.Null(oldBackdrop.SystemBackdrop); Assert.True(Backdrop(combo).SystemBackdrop is MicaBackdrop);
            Assert.True(oldFrame.Child is Panel and not Grid);
            var current = Backdrop(combo);
            combo.Unload(); Assert.Null(current.SystemBackdrop);
        });
    }

    private static (ComboBox Combo, Popup Popup, Panel Root) Create()
    {
        var root = new Panel(); root.Resources[SettingsCardPopupMaterial.WindowMicaKey] = MicaKind.Base;
        var card = new Border { Name = "SettingsSectionCard", Parent = root, Background = new SolidColorBrush(Color.FromArgb(13, 255, 255, 255)) };
        var combo = new ComboBox { Parent = card };
        var popup = new Popup(); combo.Parts["Popup"] = popup;
        combo.Parts["PopupBorder"] = new Border { Child = new Panel() };
        return (combo, popup, root);
    }

    private static Grid Surface(ComboBox combo) => (Grid)((Border)combo.Parts["PopupBorder"]).Child!;
    private static SystemBackdropElement Backdrop(ComboBox combo) => (SystemBackdropElement)Surface(combo).Children[0];
    private static Color Fill(ComboBox combo) => ((SolidColorBrush)((Border)Surface(combo).Children[1]).Background!).Color;
}
