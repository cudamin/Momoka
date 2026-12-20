namespace Momoka.Media;

/// <summary>
/// 飞牛媒体库筛选面板的一次选择。键就是官方前端 <c>item/list</c> 的 <c>tags</c> 里的那几个名字，
/// 值保持服务器的原始形状（题材用 id、分辨率用服务器返回的短名），显示时的中文另由
/// <c>FnNasFilterLabels</c> 与标签映射给出，不把显示文字写回查询。
/// </summary>
public sealed class FnNasFilterSelection
{
    public string Type { get; set; } = "";
    public List<string> Genres { get; } = [];
    public List<string> Resolutions { get; } = [];
    public List<string> ColorRanges { get; } = [];
    public List<string> AudioTypes { get; } = [];
    public List<string> Locations { get; } = [];
    public List<string> Decades { get; } = [];
    public List<string> RecognitionStatuses { get; } = [];
    public string Watched { get; set; } = "";

    public bool IsBlank => Type.Length == 0 && Watched.Length == 0 && Count == 0;

    /// <summary>有几项筛选正在生效，不含「全部」。</summary>
    public int Count
    {
        get
        {
            var count = 0;
            if (Type.Length > 0) count++;
            if (Watched.Length > 0) count++;
            foreach (var values in AllLists) if (values.Count > 0) count++;
            return count;
        }
    }

    private IEnumerable<List<string>> AllLists =>
        [Genres, Resolutions, ColorRanges, AudioTypes, Locations, Decades, RecognitionStatuses];

    public void Clear()
    {
        Type = "";
        Watched = "";
        foreach (var values in AllLists) values.Clear();
    }

    public FnNasFilterSelection Clone()
    {
        var clone = new FnNasFilterSelection { Type = Type, Watched = Watched };
        clone.Genres.AddRange(Genres);
        clone.Resolutions.AddRange(Resolutions);
        clone.ColorRanges.AddRange(ColorRanges);
        clone.AudioTypes.AddRange(AudioTypes);
        clone.Locations.AddRange(Locations);
        clone.Decades.AddRange(Decades);
        clone.RecognitionStatuses.AddRange(RecognitionStatuses);
        return clone;
    }
}
