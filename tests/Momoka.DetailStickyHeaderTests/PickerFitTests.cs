using Microsoft.UI.Xaml;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class PickerFitTests
{
    internal static void Register()
    {
        Test("文件选项自检：商店宽版单音轨文字占左列，右侧字幕不误报整排偏移", () =>
        {
            var page = new DetailPage();
            page.SetUpPickerGeometry();
            var reading = page.PickerFit();
            Assert.True(reading.Ok, reading.Detail);
            Assert.Contains("整排贴着左边", reading.Detail);
        });
        Test("文件选项自检：隐藏或未布局的单音轨文字不能掩盖真实偏移", () =>
        {
            foreach (var missing in new[] { "row-hidden", "text-hidden", "row-width", "row-height", "text-width", "text-height" })
            {
                var page = new DetailPage();
                page.SetUpPickerGeometry();
                switch (missing)
                {
                    case "row-hidden": page.AudioPickerRow.Visibility = Visibility.Collapsed; break;
                    case "text-hidden": page.ColumnAudioText.Visibility = Visibility.Collapsed; break;
                    case "row-width": page.AudioPickerRow.ActualWidth = 0; break;
                    case "row-height": page.AudioPickerRow.ActualHeight = 0; break;
                    case "text-width": page.ColumnAudioText.ActualWidth = 0; break;
                    case "text-height": page.ColumnAudioText.ActualHeight = 0; break;
                }
                Assert.False(page.PickerFit().Ok, missing);
            }
        });
        Test("文件选项自检：商店宽版文字与字幕整体右移时报左沿偏移", () =>
        {
            var page = new DetailPage();
            page.SetUpPickerGeometry();
            page.AudioPickerRow.LayoutX = 40;
            page.SubtitlePickerRow.LayoutX += 40;
            var reading = page.PickerFit();
            Assert.False(reading.Ok, reading.Detail);
            Assert.Contains("偏离左沿", reading.Detail);
        });
        Test("文件选项自检：只有商店宽版允许字幕超出面板，超出窗口一律报错", () =>
        {
            foreach (var store in new[] { false, true })
                foreach (var compact in new[] { false, true })
                {
                    var page = new DetailPage();
                    page.SetUpPickerGeometry(store, compact);
                    var normal = page.PickerFit();
                    Assert.True(normal.Ok, normal.Detail);

                    // 拉宽后，四种布局里的选择框都越过面板，但仍在 1280 DIP 的窗口内。
                    var subtitle = compact ? page.SubtitlePicker : page.ColumnSubtitlePicker;
                    subtitle.ActualWidth = 800;
                    var beyondPanel = page.PickerFit();
                    Assert.Equal(store && !compact, beyondPanel.Ok, $"商店={store}，紧凑={compact}，{beyondPanel.Detail}");

                    page.XamlRoot!.Size = new(850, 800);
                    var beyondWindow = page.PickerFit();
                    Assert.False(beyondWindow.Ok, beyondWindow.Detail);
                    Assert.Contains("出界", beyondWindow.Detail);
                }
        });
        Test("文件选项自检：双份显隐与缺少播放落点仍拒绝", () =>
        {
            var page = new DetailPage();
            page.SetUpPickerGeometry();
            page.PickerPanel.Visibility = Visibility.Visible;
            Assert.False(page.PickerFit().Ok);
            page.PickerPanel.Visibility = Visibility.Collapsed;
            page.ViewModel.PlayTarget = null;
            Assert.False(page.PickerFit().Ok);
        });
    }
}
