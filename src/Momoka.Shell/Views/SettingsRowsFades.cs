using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;

namespace Momoka.Shell.Views;

/// <summary>透明度与位移、裁切共用一块 Storyboard。反向时按同一时钟读取各行尚未同步到 UI 的透明度。</summary>
internal sealed class SettingsRowsFades
{
    private readonly List<(FrameworkElement Target, double From, double To)> _tracks = [];

    internal int Count => _tracks.Count;
    internal void Add(FrameworkElement target, double from, double to) => _tracks.Add((target, from, to));

    internal double ReadOpacity(FrameworkElement target, double remaining)
    {
        foreach (var track in _tracks)
            if (ReferenceEquals(target, track.Target)) return track.To + (track.From - track.To) * remaining;
        return target.Opacity;
    }

    internal void Attach(Storyboard board, int duration)
    {
        foreach (var (target, from, to) in _tracks) board.AddDouble(target, "Opacity", from, to, duration);
    }

    internal void Clear() => _tracks.Clear();
}
