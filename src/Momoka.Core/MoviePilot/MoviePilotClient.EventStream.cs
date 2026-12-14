namespace Momoka.MoviePilot;

public sealed partial class MoviePilotClient
{
    private sealed class EventStreamParser(int limit, string overflowMessage, Action<string> onData,
        bool includeDataInLineLimit = false)
    {
        private readonly StringBuilder _line = new();
        private readonly StringBuilder _data = new();

        public void Append(ReadOnlySpan<char> block)
        {
            foreach (var character in block)
            {
                if (character != '\n')
                {
                    _line.Append(character);
                    if (_line.Length + (includeDataInLineLimit ? _data.Length : 0) > limit)
                        throw new MoviePilotException(overflowMessage);
                    continue;
                }

                var value = _line.ToString().TrimEnd('\r');
                _line.Clear();
                if (value.Length == 0 && _data.Length > 0)
                {
                    onData(_data.ToString());
                    _data.Clear();
                }
                else if (value.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (_data.Length > 0) _data.Append('\n');
                    _data.Append(value.AsSpan(value.Length > 5 && value[5] == ' ' ? 6 : 5));
                    if (_data.Length > limit) throw new MoviePilotException(overflowMessage);
                }
            }
        }

        // Only live logs accept EOF as the end of the pending line and its event.
        public void Flush() => Append("\n\n");
    }
}
