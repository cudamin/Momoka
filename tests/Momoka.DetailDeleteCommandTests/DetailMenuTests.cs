using Momoka.Emby;
using Momoka.Shell.Views;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class DetailMenuTests
{
    internal static void Register()
    {
        Test("详情更多：电影与单集重开保留从头开始，不保存设置或发起播放", () =>
        {
            using var fixture = new DeleteFixture();
            var page = new DetailPage(fixture.Session, new CommandActions(fixture.Actions), fixture.Images, fixture.Bridge);
            var previous = ItemCommands.MenuOnlyForFixture;
            ItemCommands.MenuOnlyForFixture = true;
            try
            {
                foreach (var type in new[] { EmbyItemType.Movie, EmbyItemType.Episode, EmbyItemType.Movie })
                {
                    fixture.Card.Item.Type = type;
                    var old = page.MoreMenuForFixture;
                    page.OpenMore(fixture.Owner);
                    var menu = page.MoreMenuForFixture!;
                    Assert.NotNull(menu);
                    Assert.False(ReferenceEquals(menu, old));
                    Assert.True(ItemCommands.LastSelfForFixture);
                    Assert.NotNull(menu.Restart);
                    Assert.Null(menu.Trailer);
                    old?.Hide();
                    Assert.True(ReferenceEquals(menu, page.MoreMenuForFixture));
                }
                page.MoreMenuForFixture!.Hide();
                Assert.Null(page.MoreMenuForFixture);
                Assert.Equal(0, fixture.Actions.Plays);
                Assert.Equal(0, fixture.Transport.Requests.Count);
            }
            finally
            {
                page.MoreMenuForFixture?.Hide();
                ItemCommands.MenuOnlyForFixture = previous;
            }
        });
    }
}
