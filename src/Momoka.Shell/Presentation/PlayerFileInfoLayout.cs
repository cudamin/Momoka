using Momoka.Emby;

namespace Momoka.Shell.Presentation;

/// <summary>电影组名与片名共用一行；宽度来自实际文字测量。</summary>
internal readonly record struct PlayerFileInfoLayout(double TitleWidth, double FileLeft, double FileWidth)
{
    internal static bool HasInlineGroup(EmbyItem? item) => item?.Type == EmbyItemType.Movie;

    internal static PlayerFileInfoLayout Fit(double available, double title, double file, double scale)
    {
        available = Math.Max(0, available);
        var gap = Math.Min(available, 4 * scale);
        var titleRoom = Math.Max(Math.Min(available, 120 * scale),
            Math.Max(available * 0.45, available - file - gap));
        var titleWidth = Math.Min(title, titleRoom);
        var fileLeft = Math.Min(available, titleWidth + gap);
        return new(titleWidth, fileLeft, Math.Min(file, available - fileLeft));
    }
}
