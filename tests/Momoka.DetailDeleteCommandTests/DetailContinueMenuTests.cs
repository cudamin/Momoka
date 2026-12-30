using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.Shell.Localization;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class DetailContinueMenuTests
{
    internal static void Register()
    {
        Test("详情连播菜单：电影不显示，单集打开读取真实偏好并同步保存两档", () =>
        {
            using var fixture = new DeleteFixture();
            fixture.AllowSettingsSave = true;
            WithMenu(fixture, page =>
            {
                page.OpenMore(fixture.Owner);
                Assert.Equal(0, page.MoreMenuForFixture!.Items.Count);
                Assert.True(ItemCommands.LastSelfForFixture);
                fixture.Card.Item.Type = EmbyItemType.Episode;
                var before = fixture.Bridge.ContinuePlay;
                page.OpenMore(fixture.Owner);
                Assert.True(ItemCommands.LastSelfForFixture);
                var entry = Entry(page);
                Assert.Equal(UiText.Translate("连播"), entry.Text);
                Assert.Equal("DetailContinueMenuItem", entry.AutomationId);
                CheckState(entry, before);
                entry.ClickForFixture();
                Assert.Equal(!before, fixture.Bridge.ContinuePlay);
                Assert.Equal(!before, fixture.SavedContinuePlay!.Value);
                Assert.Equal(1, fixture.SettingsSaves);
                page.OpenMore(fixture.Owner);
                var reopened = Entry(page);
                CheckState(reopened, !before);
                reopened.ClickForFixture();
                Assert.Equal(before, fixture.Bridge.ContinuePlay);
                Assert.Equal(before, fixture.SavedContinuePlay!.Value);
                Assert.Equal(2, fixture.SettingsSaves);
                Assert.Equal(0, fixture.Transport.Requests.Count);
            });
        });

        Test("详情连播菜单：重开后旧行、关闭后迟到点击都不改设置", () =>
        {
            using var fixture = new DeleteFixture();
            fixture.Card.Item.Type = EmbyItemType.Episode;
            WithMenu(fixture, page =>
            {
                page.OpenMore(fixture.Owner);
                var original = Entry(page);
                var before = fixture.Bridge.ContinuePlay;
                page.OpenMore(fixture.Owner);
                var current = Entry(page);
                Assert.False(ReferenceEquals(original, current));
                original.ClickForFixture();
                Assert.Equal(before, fixture.Bridge.ContinuePlay);
                page.MoreMenuForFixture!.Hide();
                Assert.Null(page.MoreMenuForFixture);
                current.ClickForFixture();
                Assert.Equal(before, fixture.Bridge.ContinuePlay);
                Assert.Equal(0, fixture.SettingsSaves);
            });
        });

        Test("详情连播菜单：类型更正为电影后旧行不可写，重开收起入口", () =>
        {
            using var fixture = new DeleteFixture();
            fixture.Card.Item.Type = EmbyItemType.Episode;
            WithMenu(fixture, page =>
            {
                page.OpenMore(fixture.Owner);
                var entry = Entry(page);
                var before = fixture.Bridge.ContinuePlay;
                fixture.Card.Item.Type = EmbyItemType.Movie;
                entry.ClickForFixture();
                Assert.Equal(before, fixture.Bridge.ContinuePlay);
                Assert.Equal(0, fixture.SettingsSaves);
                page.OpenMore(fixture.Owner);
                Assert.Equal(0, page.MoreMenuForFixture!.Items.Count);
            });
        });
    }

    private static MenuFlyoutItem Entry(DetailPage page) =>
        page.MoreMenuForFixture!.Items.OfType<MenuFlyoutItem>().Single();

    private static void CheckState(MenuFlyoutItem entry, bool enabled)
    {
        Assert.True(ReferenceEquals(Microsoft.UI.Xaml.Application.Current.Resources["EgContinueMenuItemStyle"], entry.Style));
        Assert.True(entry.Icon is { Glyph: "\uE73E" });
        Assert.Equal(enabled ? 1d : 0d, entry.Icon!.Opacity);
        Assert.Equal(UiText.Translate(enabled ? "已开启" : "已关闭"), entry.ItemStatus);
    }

    private static void WithMenu(DeleteFixture fixture, Action<DetailPage> check)
    {
        var previous = ItemCommands.MenuOnlyForFixture;
        ItemCommands.MenuOnlyForFixture = true;
        var page = new DetailPage(fixture.Session, new CommandActions(fixture.Actions), fixture.Images, fixture.Bridge);
        try { check(page); }
        finally
        {
            page.MoreMenuForFixture?.Hide();
            ItemCommands.MenuOnlyForFixture = previous;
        }
    }
}
