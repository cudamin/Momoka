using Momoka.Music;
using Momoka.Shell.ViewModels;

namespace Momoka.MusicViewModelTests;

internal static class MusicShuffleTests
{
    internal static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("随机命令：开启时退出单曲循环并更新标签", EnableFromRepeatOneAsync);
        yield return ("随机命令：开启与关闭均保留原有列表循环", PreserveRepeatAllAsync);
        yield return ("随机命令：关闭时保留用户当前循环模式", DisablePreservesRepeatAsync);
        yield return ("随机命令：重复启用仍解除后来选择的单曲循环", RepeatedEnableAsync);
        yield return ("随机记忆：重新打开从末曲随机续播，关闭后恢复顺序播放", RestoreShuffleAsync);
        yield return ("随机通知：观察者当场读到一致的队列切歌能力", NotificationOrderAsync);
        yield return ("随机流程：单曲循环切随机后自然结束播放另一曲", NaturalContinuationAsync);
    }

    private static async Task EnableFromRepeatOneAsync()
    {
        await using var fixture = new Fixture();
        fixture.Music.SetRepeat(MusicRepeat.One);
        fixture.Music.ToggleShuffle();
        Require(fixture.Music.Shuffle && fixture.Music.Repeat == MusicRepeat.None
            && fixture.Music.RepeatLabel == "顺序播放", "开启随机后仍保留单曲循环或标签未更新");
    }

    private static async Task PreserveRepeatAllAsync()
    {
        await using var fixture = new Fixture();
        fixture.Music.SetRepeat(MusicRepeat.All);
        fixture.Music.SetShuffle(true);
        Require(fixture.Music.Shuffle && fixture.Music.Repeat == MusicRepeat.All
            && fixture.Music.RepeatLabel == "列表循环", "开启随机清除了原有列表循环");
        fixture.Music.ToggleShuffle();
        Require(!fixture.Music.Shuffle && fixture.Music.Repeat == MusicRepeat.All
            && fixture.Music.RepeatLabel == "列表循环", "关闭随机清除了原有列表循环");
    }

    private static async Task DisablePreservesRepeatAsync()
    {
        await using var fixture = new Fixture();
        foreach (var repeat in new[] { MusicRepeat.None, MusicRepeat.All, MusicRepeat.One })
        {
            fixture.Music.SetShuffle(true);
            fixture.Music.SetRepeat(repeat);
            fixture.Music.SetShuffle(false);
            Require(!fixture.Music.Shuffle && fixture.Music.Repeat == repeat,
                $"关闭随机擅自改变了用户当前的 {repeat} 循环模式");
        }
    }

    private static async Task RepeatedEnableAsync()
    {
        await using var fixture = new Fixture();
        fixture.Music.SetShuffle(true);
        fixture.Music.SetRepeat(MusicRepeat.One);
        var repeatChanges = 0;
        fixture.Music.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(fixture.Music.RepeatLabel)) repeatChanges++;
        };
        fixture.Music.SetShuffle(true);
        fixture.Music.SetShuffle(true);
        Require(fixture.Music.Shuffle && fixture.Music.Repeat == MusicRepeat.None
            && fixture.Music.RepeatLabel == "顺序播放" && repeatChanges == 1,
            "重复启用随机未解除单曲循环，或重复发出循环模式通知");
    }

    private static async Task NotificationOrderAsync()
    {
        await using var fixture = new Fixture();
        var first = fixture.Track("a");
        var last = fixture.Track("b");
        var play = fixture.Music.PlayAsync(last, [first, last]);
        try
        {
            await UntilAsync(() => fixture.Backend.Handles.Length == 1);
            await fixture.Backend.Handles[0].Listening.Task;
            fixture.Ui.Drain();
            Require(!fixture.Music.CanSkipNext, "顺序播放末槽不应有下一曲");
            var observed = new List<(bool Shuffle, bool CanSkipNext, MusicRepeat Repeat)>();
            fixture.Music.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(fixture.Music.Shuffle))
                    observed.Add((fixture.Music.Shuffle, fixture.Music.CanSkipNext, fixture.Music.Repeat));
            };
            fixture.Music.ToggleShuffle();
            fixture.Music.ToggleShuffle();
            Require(observed.SequenceEqual(new[]
            {
                (true, true, MusicRepeat.None),
                (false, false, MusicRepeat.None)
            }), "随机属性通知先于队列更新，系统媒体观察者读到了旧切歌能力");
        }
        finally
        {
            await fixture.Music.StopAsync();
            await play;
        }
    }

    private static async Task RestoreShuffleAsync()
    {
        await using var fixture = new Fixture();
        MusicPlaybackViewModel Reopen() => new(fixture.Service, fixture.Session, fixture.Images, fixture.Ui, fixture.Settings);
        Require(!fixture.Music.Shuffle && fixture.Settings.Saves == 0, "初次打开应为顺序播放且不写设置");
        fixture.Music.ToggleShuffle();
        fixture.Music.SetShuffle(true);
        Require(fixture.Settings.Settings.Ui.MusicPlaybackShuffle && fixture.Settings.Saves == 1,
            "开启随机应保存一次，重复启用不应再次写入");

        using var reopened = Reopen();
        var first = fixture.Track("a");
        var last = fixture.Track("b");
        var play = reopened.PlayAsync(last, [first, last]);
        try
        {
            await UntilAsync(() => fixture.Backend.Handles.Length == 1);
            await fixture.Backend.Handles[0].Listening.Task;
            fixture.Ui.Drain();
            Require(reopened.Shuffle && reopened.CanSkipNext && reopened.QueueIndex == 1
                && reopened.Queue.SequenceEqual([first, last]), "未恢复随机播放能力，或修改了队列顺序");
            fixture.Backend.Handles[0].End();
            await UntilAsync(() => fixture.Backend.Handles.Length == 2);
            await fixture.Backend.Handles[1].Listening.Task;
            fixture.Ui.Drain();
            Require(reopened.QueueIndex == 0 && fixture.Backend.Starts.Last().ItemId == first.Id,
                "恢复随机后在末曲结束时未继续播放尚未播放的曲目");
        }
        finally
        {
            await reopened.StopAsync();
            await play;
        }

        Require(reopened.Shuffle && fixture.Settings.Saves == 1, "恢复、切歌或停止不应改写随机播放状态");
        reopened.ToggleShuffle();
        using var sequential = Reopen();
        Require(!sequential.Shuffle && !fixture.Settings.Settings.Ui.MusicPlaybackShuffle && fixture.Settings.Saves == 2,
            "关闭随机后重新打开未恢复顺序播放");
    }

    private static async Task NaturalContinuationAsync()
    {
        await using var fixture = new Fixture();
        var first = fixture.Track("a");
        var second = fixture.Track("b");
        var play = fixture.Music.PlayAsync(first, [first, second]);
        try
        {
            await UntilAsync(() => fixture.Backend.Handles.Length == 1);
            await fixture.Backend.Handles[0].Listening.Task;
            fixture.Ui.Drain();
            fixture.Music.SetRepeat(MusicRepeat.One);
            fixture.Music.ToggleShuffle();
            Require(fixture.Music.CurrentKey == first.IdentityKey && fixture.Backend.Starts.Count == 1,
                "开启随机不应中断当前歌曲");
            fixture.Backend.Handles[0].End();
            await UntilAsync(() => fixture.Backend.Handles.Length == 2);
            await fixture.Backend.Handles[1].Listening.Task;
            fixture.Ui.Drain();
            Require(fixture.Music.CurrentKey == second.IdentityKey && fixture.Music.QueueIndex == 1
                && fixture.Backend.Starts.Last().ItemId == second.Id,
                "自然结束仍重复原曲，未沿正式播放链启动另一曲");
            fixture.Backend.Handles[1].End();
            await play.WaitAsync(TimeSpan.FromSeconds(5));
            Require(fixture.Backend.Starts.Count == 2 && !fixture.Music.Visible && !fixture.Music.HasIntent,
                "顺序模式随机遍历完队列后仍重复或没有结束");
            Require(fixture.Notices.IsEmpty && fixture.Transport.Requests.All(request => request.Method == HttpMethod.Get),
                "匿名随机流程出现错误通知或服务端写入");
        }
        finally
        {
            await fixture.Music.StopAsync();
            await play;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (condition()) return;
            await Task.Delay(5);
        }
        throw new TimeoutException("未收到随机播放流程的预期后端事件");
    }
}
