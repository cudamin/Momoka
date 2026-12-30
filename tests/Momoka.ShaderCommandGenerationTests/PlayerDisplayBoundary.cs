namespace Momoka.Tests;

// Only the VM's settings and playback endpoint are synthetic. Queue and push methods are verbatim.
internal sealed partial class PlayerDisplayBoundary
{
    private const string Category = "播放显示同步夹具";
    private readonly PlayerDisplayEndpoint _playback = new();
    private Task _pictureCommandTask = Task.CompletedTask;
    internal bool HeadlessPlayback { get; set; } = true;
    internal bool ShowFileInfo { get; set; } = true;
    internal bool ShowNetworkSpeed { get; set; } = true;
    internal bool IsMovieFileInfo { get; set; } = true;
    internal PlayerDisplayEndpoint Playback => _playback;
    internal Task PushAsync() => PushPlayerDisplayAsync();
    internal Task HoldAsync(Task release) => QueuePictureCommand(() => release);
}

internal sealed class PlayerDisplayEndpoint
{
    internal long Generation { get; set; } = 1;
    internal long? ActiveFileGeneration { get; set; } = 10;
    internal Func<string[], Task<bool>> Send { get; set; } = _ => Task.FromResult(true);
    internal List<(long Generation, long? File, string[] Arguments)> Calls { get; } = [];

    internal Task<bool> CommandForActiveFileAsync(long generation, long? file, params string[] arguments)
    {
        Calls.Add((generation, file, arguments));
        return Send(arguments);
    }
}
