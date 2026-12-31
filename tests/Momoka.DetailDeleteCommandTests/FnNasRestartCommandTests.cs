using System.Net;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class FnNasRestartCommandTests
{
    internal static void Register()
    {
        Test("飞牛重新播放：续播记录先归零，收到成功后沿原条目从头起播", () =>
        {
            using var f = Ready();
            f.Transport.HoldRestart = true;
            var item = f.Card.Item;
            var operation = f.Command("FnNasRestartAsync", null, null);
            f.Context.Await(f.Transport.RestartEntered.Task);
            Assert.Equal(1, f.Transport.RestartWrites);
            Assert.Equal(0, f.Actions.RestartPlays.Count);
            f.Transport.ReleaseRestart();
            f.Await(operation);
            var play = f.Actions.RestartPlays.Single();
            Assert.True(ReferenceEquals(item, play.Item));
            Assert.True(ReferenceEquals(f.Scope, play.Item.Source));
            Assert.True(play.Choice.ExactStart);
            Assert.Equal(0L, play.Choice.StartTicks);
            Assert.Equal(0, f.Transport.ContinueDeletes);
            Assert.Equal(0, f.Transport.MediaDeletes);
            Assert.Equal(0, f.Dialogs.Confirmations.Count);
        });
        foreach (var boundary in new[] { "ordinary", "detail", "missing-record", "revoked", "foreign-item" })
            Test("飞牛重新播放：" + boundary + "不能归零或起播", () =>
            {
                using var f = Ready(sourceCount: 2);
                if (boundary is "ordinary" or "detail")
                    typeof(Momoka.Shell.Presentation.CardItem).GetProperty("AllowResumeRemoval")!.SetValue(f.Card, false);
                if (boundary == "missing-record") f.Card.Item.IsFnNasResumeRecord = false;
                if (boundary == "revoked") f.Revoke();
                if (boundary == "foreign-item") f.Card.Item.Source = f.SwitchDefaultSource();
                f.Await(f.Command("FnNasRestartAsync", null, null));
                Assert.Equal(0, f.Transport.RestartWrites);
                Assert.Equal(0, f.Actions.RestartPlays.Count);
            });
        foreach (var boundary in new[] { "revoked", "changed-id", "changed-source", "record-withdrawn", "eligibility-withdrawn" })
            Test("飞牛重新播放：归零回执迟到时" + boundary + "不得起播", () =>
            {
                using var f = Ready(sourceCount: 2);
                f.Transport.HoldRestart = true;
                var operation = f.Command("FnNasRestartAsync", null, null);
                f.Context.Await(f.Transport.RestartEntered.Task);
                if (boundary == "revoked") f.Revoke();
                if (boundary == "changed-id") f.Card.Item.Id = "replacement";
                if (boundary == "changed-source") f.Card.Item.Source = f.SwitchDefaultSource();
                if (boundary == "record-withdrawn") f.Card.Item.IsFnNasResumeRecord = false;
                if (boundary == "eligibility-withdrawn")
                    typeof(Momoka.Shell.Presentation.CardItem).GetProperty("AllowResumeRemoval")!.SetValue(f.Card, false);
                f.Transport.ReleaseRestart();
                f.Await(operation);
                Assert.Equal(1, f.Transport.RestartWrites);
                Assert.Equal(0, f.Actions.RestartPlays.Count);
            });
        Test("飞牛重新播放：默认来源切换仍沿在线原来源起播", () =>
        {
            using var f = Ready(sourceCount: 2);
            f.Transport.HoldRestart = true;
            var operation = f.Command("FnNasRestartAsync", null, null);
            f.Context.Await(f.Transport.RestartEntered.Task);
            f.SwitchDefaultSource();
            Assert.False(f.Scope.IsCurrent);
            Assert.True(f.Scope.IsAvailable);
            f.Transport.ReleaseRestart();
            f.Await(operation);
            Assert.Equal(1, f.Transport.RestartWrites);
            Assert.True(ReferenceEquals(f.Scope, f.Actions.RestartPlays.Single().Item.Source));
        });
        Test("飞牛重新播放：归零被拒绝时不播放，恢复后重新请求才可播放", () =>
        {
            using var f = Ready();
            f.Transport.RestartStatus = HttpStatusCode.Forbidden;
            f.Await(f.Command("FnNasRestartAsync", null, null));
            Assert.Equal(1, f.Transport.RestartWrites);
            Assert.Equal(0, f.Actions.RestartPlays.Count);
            Assert.Equal(1, f.Actions.Notices.Count(notice => notice.Severity == "Error"));
            f.Transport.RestartStatus = HttpStatusCode.OK;
            f.Await(f.Command("FnNasRestartAsync", null, null));
            Assert.Equal(2, f.Transport.RestartWrites);
            Assert.Equal(1, f.Actions.RestartPlays.Count);
        });
    }

    private static DeleteFixture Ready(int sourceCount = 1)
    {
        var fixture = new DeleteFixture(sourceCount: sourceCount, resume: true);
        fixture.Card.Item.IsFnNasResumeRecord = true;
        fixture.Actions.AllowRestartPlayback = true;
        return fixture;
    }
}
