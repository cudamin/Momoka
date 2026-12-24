using System.Globalization;
using System.Text;

namespace Momoka.Emby;

/// <summary>媒体信息弹窗里一格「名称：值」。</summary>
public sealed record JellyfinMediaInfoRow(string Label, string Value);

/// <summary>一条媒体流（视频／音频／字幕…）在弹窗里的分块。</summary>
public sealed record JellyfinMediaInfoStream(string Type, string TypeLabel, IReadOnlyList<JellyfinMediaInfoRow> Rows)
{
    /// <summary>复制这一块时写入剪贴板的纯文本；逐行「标签: 值」，不含任何 URL、路径凭据或令牌。</summary>
    public string CopyText { get; } = FormatRows(Rows);

    internal static string FormatRows(IReadOnlyList<JellyfinMediaInfoRow> rows) =>
        string.Join("\n", rows.Select(row => $"{row.Label}: {row.Value}"));
}

/// <summary>一个媒体版本（<see cref="MediaSource"/>）在弹窗里的分块。</summary>
public sealed record JellyfinMediaInfoSource(
    string? Name,
    IReadOnlyList<JellyfinMediaInfoRow> Rows,
    IReadOnlyList<JellyfinMediaInfoStream> Streams)
{
    /// <summary>复制整个版本分区时的纯文本：版本名、版本属性与每条流各成一段，不含 URL 或令牌。</summary>
    public string CopyText { get; } = BuildCopyText(Name, Rows, Streams);

    private static string BuildCopyText(string? name, IReadOnlyList<JellyfinMediaInfoRow> rows,
        IReadOnlyList<JellyfinMediaInfoStream> streams)
    {
        var blocks = new List<string>(streams.Count + 1);
        var head = new StringBuilder();
        if (!string.IsNullOrEmpty(name)) head.Append(name);
        if (rows.Count > 0)
        {
            if (head.Length > 0) head.Append('\n');
            head.Append(JellyfinMediaInfoStream.FormatRows(rows));
        }
        if (head.Length > 0) blocks.Add(head.ToString());
        foreach (var stream in streams)
        {
            var block = stream.CopyText.Length == 0 ? stream.TypeLabel : stream.TypeLabel + "\n" + stream.CopyText;
            blocks.Add(block);
        }
        return string.Join("\n\n", blocks);
    }
}

/// <summary>整张媒体信息弹窗的内容模型：条目名 + 各版本分区（顺序沿用服务器返回的 <see cref="EmbyItem.MediaSources"/>）。</summary>
public sealed record JellyfinMediaInfoReport(string ItemName, IReadOnlyList<JellyfinMediaInfoSource> Sources);

/// <summary>
/// Jellyfin 网页端 <c>components/itemMediaInfo/itemMediaInfo.js</c>（10.10.7 / 12.4）的渲染模型。
/// <para>
/// 弹窗内容全部在这里算好（属性顺序、流排序、版本差异），外壳只负责把它摆成控件并把每块的
/// <see cref="JellyfinMediaInfoSource.CopyText"/> 放进剪贴板 —— 这样属性顺序与「哪些行只在某个版本出现」
/// 能被单元测试钉住，不必靠屏幕截图逐格对照。模型里没有任何流地址字段：复制出的文本永远不带 URL 或令牌。
/// </para>
/// </summary>
public static class JellyfinMediaInfo
{
    private static readonly string[] SizeUnits = ["B", "KB", "MB", "GB", "TB", "PB"];

    /// <summary>
    /// 按网页端规则算出弹窗内容。<paramref name="isAdministrator"/> 只控制媒体源路径那一行是否出现
    /// （网页端 <c>version.Path &amp;&amp; user?.Policy.IsAdministrator</c>）；<paramref name="usesJellyfin12Routes"/>
    /// 控制文件大小文案与帧率取哪一位（10.10.7 用 <c>AverageFrameRate || RealFrameRate</c> 与整数 MB，
    /// 12.x 用 <c>ReferenceFrameRate</c> 与可读大小）。
    /// </summary>
    public static JellyfinMediaInfoReport Build(EmbyItem item, bool isAdministrator, bool usesJellyfin12Routes) =>
        new(item.Name, item.MediaSources.Select(source => BuildSource(source, isAdministrator, usesJellyfin12Routes, item))
            .ToArray());

    private static JellyfinMediaInfoSource BuildSource(MediaSource source, bool isAdministrator, bool uses12, EmbyItem item)
    {
        var rows = new List<JellyfinMediaInfoRow>(4);
        if (!string.IsNullOrEmpty(source.Container))
            rows.Add(new("容器", source.Container));
        if (source.Formats is { Count: > 0 })
            rows.Add(new("格式", string.Join(",", source.Formats)));
        if (isAdministrator && !string.IsNullOrEmpty(source.Path))
            rows.Add(new("路径", source.Path));
        if (source.Size is > 0 and var size)
            rows.Add(new("大小", ReadableSize(size, uses12)));

        var streams = SortedStreams(source.MediaStreams)
            .Where(stream => stream.Type != "Data")
            .Select(stream => BuildStream(stream, source, uses12))
            .ToArray();

        // item 参数保留给「按条目决定语言/文案」的将来扩展；当前网页端只读版本与流自身。
        _ = item;
        return new(source.Name, rows, streams);
    }

    /// <summary>
    /// 网页端 <c>itemHelper.sortTracks</c>：外挂最后（<c>IsExternal</c> 升序）、强制优先（<c>IsForced</c> 降序）、
    /// 默认优先（<c>IsDefault</c> 降序）、最后按 <c>Index</c> 升序。LINQ 的 OrderBy 是稳定排序。
    /// </summary>
    public static IReadOnlyList<MediaStream> SortedStreams(IEnumerable<MediaStream> streams) => streams
        .OrderBy(stream => stream.IsExternal)
        .ThenByDescending(stream => stream.IsForced)
        .ThenByDescending(stream => stream.IsDefault)
        .ThenBy(stream => stream.Index)
        .ToArray();

    /// <summary>网页端流类型翻译：Video／Audio／Subtitle／Lyric 原样译出，EmbeddedImage 显示成图片。</summary>
    public static string StreamTypeLabel(string type) => type switch
    {
        "Video" => "视频",
        "Audio" => "音频",
        "Subtitle" => "字幕",
        "Lyric" => "歌词",
        "EmbeddedImage" or "Image" => "图片",
        "Data" => "数据",
        _ => type
    };

    private static JellyfinMediaInfoStream BuildStream(MediaStream stream, MediaSource source, bool uses12)
    {
        var rows = new List<JellyfinMediaInfoRow>(16);
        var video = stream.Type == "Video";

        if (!string.IsNullOrEmpty(stream.DisplayTitle))
            rows.Add(new("标题", stream.DisplayTitle));
        if (!string.IsNullOrEmpty(stream.Language) && !video)
            rows.Add(new("语言", stream.Language));
        if (!string.IsNullOrEmpty(stream.Codec))
            rows.Add(new("编解码器", stream.Codec.ToUpperInvariant()));
        if (!string.IsNullOrEmpty(stream.CodecTag))
            rows.Add(new("编解码器标签", stream.CodecTag));
        if (stream.IsAVC is { } isAvc)
            rows.Add(new("AVC", isAvc ? "是" : "否"));
        if (!string.IsNullOrEmpty(stream.Profile))
            rows.Add(new("配置", stream.Profile));
        if (stream.Level is > 0 and var level)
            rows.Add(new("级别", level.ToString(CultureInfo.InvariantCulture)));
        if (stream.Width is not null || stream.Height is not null)
            rows.Add(new("分辨率", $"{FormatNumber(stream.Width)}x{FormatNumber(stream.Height)}"));
        if (!string.IsNullOrEmpty(stream.AspectRatio) && stream.Codec != "mjpeg")
            rows.Add(new("宽高比", stream.AspectRatio));
        if (video)
        {
            if (stream.IsAnamorphic is { } anamorphic)
                rows.Add(new("变形", anamorphic ? "是" : "否"));
            rows.Add(new("隔行扫描", stream.IsInterlaced == true ? "是" : "否"));
        }
        var frameRate = uses12 ? stream.ReferenceFrameRate : stream.AverageFrameRate ?? stream.RealFrameRate;
        if (video && frameRate is { } rate)
            rows.Add(new("帧率", FormatNumber(rate)));
        if (!string.IsNullOrEmpty(stream.ChannelLayout))
            rows.Add(new("声道布局", stream.ChannelLayout));
        if (stream.Channels is > 0 and var channels)
            rows.Add(new("声道", $"{channels} ch"));
        if (stream.BitRate is > 0 and var bitRate)
            rows.Add(new("码率", $"{bitRate / 1000} kbps"));
        if (stream.SampleRate is > 0 and var sampleRate)
            rows.Add(new("采样率", $"{sampleRate} Hz"));
        if (stream.BitDepth is > 0 and var bitDepth)
            rows.Add(new("位深", $"{bitDepth} bit"));
        if (video && !string.IsNullOrEmpty(stream.VideoRange))
            rows.Add(new("视频范围", stream.VideoRange));
        if (video && !string.IsNullOrEmpty(stream.VideoRangeType))
            rows.Add(new("视频范围类型", stream.VideoRangeType));
        if (!string.IsNullOrEmpty(stream.VideoDoViTitle))
        {
            rows.Add(new("杜比视界标题", stream.VideoDoViTitle));
            if (stream.DvVersionMajor is { } major) rows.Add(new("DoVi 主版本", major.ToString(CultureInfo.InvariantCulture)));
            if (stream.DvVersionMinor is { } minor) rows.Add(new("DoVi 次版本", minor.ToString(CultureInfo.InvariantCulture)));
            if (stream.DvProfile is { } profile) rows.Add(new("DoVi 配置", profile.ToString(CultureInfo.InvariantCulture)));
            if (stream.DvLevel is { } dvLevel) rows.Add(new("DoVi 级别", dvLevel.ToString(CultureInfo.InvariantCulture)));
            if (stream.RpuPresentFlag is { } rpu) rows.Add(new("RPU 标志", rpu.ToString(CultureInfo.InvariantCulture)));
            if (stream.ElPresentFlag is { } el) rows.Add(new("EL 标志", el.ToString(CultureInfo.InvariantCulture)));
            if (stream.BlPresentFlag is { } bl) rows.Add(new("BL 标志", bl.ToString(CultureInfo.InvariantCulture)));
            if (stream.DvBlSignalCompatibilityId is { } compatibility)
                rows.Add(new("BL 信号兼容 ID", compatibility.ToString(CultureInfo.InvariantCulture)));
        }
        if (!string.IsNullOrEmpty(stream.ColorSpace))
            rows.Add(new("色彩空间", stream.ColorSpace));
        if (!string.IsNullOrEmpty(stream.ColorTransfer))
            rows.Add(new("色彩传输", stream.ColorTransfer));
        if (!string.IsNullOrEmpty(stream.ColorPrimaries))
            rows.Add(new("色彩原色", stream.ColorPrimaries));
        if (!string.IsNullOrEmpty(stream.PixelFormat))
            rows.Add(new("像素格式", stream.PixelFormat));
        if (stream.RefFrames is > 0 and var refFrames)
            rows.Add(new("参考帧", refFrames.ToString(CultureInfo.InvariantCulture)));
        if (video && stream.Rotation is { } rotation and not 0)
            rows.Add(new("旋转", rotation.ToString(CultureInfo.InvariantCulture)));
        if (!string.IsNullOrEmpty(stream.NalLengthSize))
            rows.Add(new("NAL", stream.NalLengthSize));
        if (stream.Type is "Subtitle" or "Audio")
        {
            rows.Add(new("默认", stream.IsDefault ? "是" : "否"));
            rows.Add(new("强制", stream.IsForced ? "是" : "否"));
            rows.Add(new("外部", stream.IsExternal ? "是" : "否"));
        }
        if (video && !string.IsNullOrEmpty(source.Timestamp))
            rows.Add(new("时间戳", source.Timestamp));

        return new JellyfinMediaInfoStream(stream.Type, StreamTypeLabel(stream.Type), rows);
    }

    /// <summary>
    /// 文件大小。10.10.7 的弹窗写的是 <c>(Size / 1048576).toFixed(0) + " MB"</c>；12.4 换成
    /// <c>utils/file.getReadableSize</c>（按 1024 进位、一位小数）。两个版本各按自己那一份走。
    /// </summary>
    public static string ReadableSize(long bytes, bool usesJellyfin12Routes)
    {
        if (!usesJellyfin12Routes)
            return (bytes / 1048576d).ToString("0", CultureInfo.InvariantCulture) + " MB";
        if (bytes <= 0) return "0 B";
        var order = Math.Min((int)Math.Floor(Math.Log(bytes, 1024)), SizeUnits.Length - 1);
        var value = bytes / Math.Pow(1024, order);
        return value.ToString(order == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + SizeUnits[order];
    }

    private static string FormatNumber(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string FormatNumber(double value) => value.ToString(CultureInfo.InvariantCulture);
}
