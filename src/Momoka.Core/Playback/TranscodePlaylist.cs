using Momoka.Media;

namespace Momoka.Playback;

/// <summary>
/// 服务端转码专用的 HLS 子集。只重建 VOD 播放所需的标记，播放器只见本机地址。
/// 不把原始清单、未知属性、标题、注释或子资源查询串复制给原生播放器。
/// </summary>
internal sealed class TranscodePlaylist
{
    private readonly List<(string Text, Uri? Target, bool Manifest)> _lines = [];
    internal Uri? FirstVariant { get; private set; }

    internal static TranscodePlaylist Parse(TranscodeStream stream, Uri parent, ReadOnlySpan<byte> bytes,
        string token, int depth)
    {
        if (bytes.Length > TranscodeStream.ManifestLimit || depth > 2) throw Invalid();
        var result = new TranscodePlaylist();
        var groups = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = new StringReader(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
        if (reader.ReadLine()?.Trim() != "#EXTM3U") throw Invalid();
        var waiting = false;
        var variant = false;
        var entries = 0;
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.Length > 16384 || line.Any(char.IsControl) || result._lines.Count >= 100_000) throw Invalid();
            if (line[0] != '#')
            {
                if (!waiting || ++entries > 32_768) throw Invalid();
                AddTarget("", line, variant);
                waiting = false;
                continue;
            }
            var colon = line.IndexOf(':');
            var name = colon < 0 ? line : line[..colon];
            var value = line[(colon + 1)..];
            switch (name)
            {
                case "#EXT-X-STREAM-INF":
                case "#EXTINF":
                    if (waiting || entries > 0 && variant != (name == "#EXT-X-STREAM-INF")) throw Invalid();
                    waiting = true;
                    variant = name == "#EXT-X-STREAM-INF";
                    if (variant)
                    {
                        var bandwidth = Attribute(value, "BANDWIDTH");
                        var audio = Group(value, "AUDIO");
                        var subtitles = Group(value, "SUBTITLES");
                        Add(name + ":BANDWIDTH=" + Numeric(bandwidth ?? "1") + audio + subtitles);
                    }
                    else Add(name + ":" + Numeric(value.Split(',', 2)[0], fraction: true) + ",");
                    break;
                case "#EXT-X-MEDIA":
                    var type = Attribute(value, "TYPE");
                    if (type is not ("AUDIO" or "SUBTITLES") || Attribute(value, "URI") is not { } target) break;
                    var group = Group(value, "GROUP-ID");
                    if (group.Length == 0) throw Invalid();
                    var selected = Attribute(value, "DEFAULT") == "YES" ? "YES" : "NO";
                    AddTarget($"{name}:TYPE={type}{group},NAME=\"{type}-{result._lines.Count}\",DEFAULT={selected},AUTOSELECT=YES,URI=", target, true);
                    break;
                case "#EXT-X-MAP":
                    var range = Attribute(value, "BYTERANGE");
                    var length = range is null ? "" : "BYTERANGE=\"" + ByteRange(range) + "\",";
                    AddTarget(name + ":" + length + "URI=", Attribute(value, "URI") ?? throw Invalid(), false);
                    break;
                case "#EXT-X-KEY" when value == "METHOD=NONE": break;
                case "#EXT-X-KEY" or "#EXT-X-SESSION-KEY": throw Invalid();
                case "#EXT-X-VERSION" or "#EXT-X-MEDIA-SEQUENCE" or "#EXT-X-DISCONTINUITY-SEQUENCE" or "#EXT-X-TARGETDURATION":
                    Add(name + ":" + Numeric(value));
                    break;
                case "#EXT-X-BYTERANGE": Add(name + ":" + ByteRange(value)); break;
                case "#EXT-X-PLAYLIST-TYPE" when value is "VOD" or "EVENT": Add(name + ":" + value); break;
                case "#EXT-X-ENDLIST" or "#EXT-X-DISCONTINUITY" or "#EXT-X-INDEPENDENT-SEGMENTS" or "#EXT-X-GAP":
                    Add(name);
                    break;
            }
        }
        if (waiting || entries == 0) throw Invalid();
        return result;

        string Group(string attributes, string name)
        {
            if (Attribute(attributes, name) is not { } id) return "";
            if (id.Length is 0 or > 96) throw Invalid();
            if (!groups.TryGetValue(id, out var group)) groups[id] = group = "g" + groups.Count.ToString(CultureInfo.InvariantCulture);
            return $",{name}=\"{group}\"";
        }

        void Add(string text) => result._lines.Add((text, null, false));
        void AddTarget(string text, string reference, bool manifest)
        {
            var url = TranscodeAddress.Resolve(stream.ApiBase, stream.ResourcePath, parent, reference, token);
            var extension = Path.GetExtension(url.AbsolutePath).ToLowerInvariant();
            if (manifest ? url == parent || depth >= 2 || extension != ".m3u8"
                : extension is not (".ts" or ".mp4" or ".m4s" or ".aac" or ".m4a" or ".vtt"))
                throw Invalid();
            if (manifest && text.Length == 0) result.FirstVariant ??= url;
            result._lines.Add((text, url, manifest));
        }
    }

    internal byte[] Render(Func<Uri, bool, string> map)
    {
        var output = new StringBuilder("#EXTM3U\n");
        foreach (var (text, target, manifest) in _lines)
        {
            output.Append(text);
            if (target is not null)
            {
                if (text.Length > 0) output.Append('"');
                output.Append(map(target, manifest));
                if (text.Length > 0) output.Append('"');
            }
            output.Append('\n');
        }
        return Encoding.UTF8.GetBytes(output.ToString());
    }

    private static string Numeric(string value, bool fraction = false)
    {
        if (value.Length is 0 or > 24 || !decimal.TryParse(value, fraction ? NumberStyles.AllowDecimalPoint : NumberStyles.None,
                CultureInfo.InvariantCulture, out var number) || number < 0) throw Invalid();
        return number.ToString(CultureInfo.InvariantCulture);
    }

    private static string ByteRange(string value) => string.Join('@', value.Split('@', 2).Select(part => Numeric(part)));

    private static string? Attribute(string text, string name)
    {
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            var equals = remaining.IndexOf('=');
            if (equals <= 0) throw Invalid();
            var key = remaining[..equals].Trim();
            remaining = remaining[(equals + 1)..];
            var quoted = remaining.StartsWith("\"");
            if (quoted) remaining = remaining[1..];
            var end = remaining.IndexOf(quoted ? '"' : ',');
            if (end == -1 && quoted) throw Invalid();
            if (end == -1) end = remaining.Length;
            if (key.SequenceEqual(name)) return remaining[..end].ToString();
            remaining = remaining[(quoted ? end + 1 : end)..].TrimStart(',');
        }
        return null;
    }

    private static InvalidDataException Invalid() => new("服务器返回的转码播放列表无效或不受支持");
}
