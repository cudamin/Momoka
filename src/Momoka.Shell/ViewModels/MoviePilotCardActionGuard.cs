namespace Momoka.Shell.ViewModels;

/// <summary>一次按钮输入只拦截紧随其后的同一行调用，不依赖外部浏览器启动耗时。</summary>
internal sealed class MoviePilotCardActionGuard
{
    private MoviePilotResourceRow? _pressedRow;

    internal void Press(MoviePilotResourceRow? row) => _pressedRow = row;

    internal bool Consume(MoviePilotResourceRow row)
    {
        var sameRow = ReferenceEquals(row, _pressedRow);
        _pressedRow = null;
        return sameRow;
    }
}
