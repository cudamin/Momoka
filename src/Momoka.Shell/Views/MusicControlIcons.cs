using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace Momoka.Shell.Views;

/// <summary>音乐控制键的 20 DIP 矢量图。每个视图独占一套几何，切换状态时复用。</summary>
public sealed class MusicControlIcons
{
    private readonly Dictionary<string, Geometry> _paths = [];

    private Geometry Draw(string path)
    {
        if (!_paths.TryGetValue(path, out var geometry))
            _paths[path] = geometry = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), path);
        return geometry;
    }

    public Geometry Previous => Draw("M3 3Q2 3 2 4V16Q2 17 3 17H4Q5 17 5 16V4Q5 3 4 3Z " +
        "M15.4 3.3Q17 2.3 17 4.3V15.7Q17 17.7 15.4 16.7L6.4 11Q5 10 6.4 9Z");
    public Geometry Next => Draw("M17 3Q18 3 18 4V16Q18 17 17 17H16Q15 17 15 16V4Q15 3 16 3Z " +
        "M4.6 3.3Q3 2.3 3 4.3V15.7Q3 17.7 4.6 16.7L13.6 11Q15 10 13.6 9Z");
    public Geometry Play(bool paused) => Draw(paused
        ? "M6.5 2.5Q4 1.1 4 4V16Q4 18.9 6.5 17.5L17 11.5Q19.5 10 17 8.5Z"
        : "M5 2H7Q8.5 2 8.5 3.5V16.5Q8.5 18 7 18H5Q3.5 18 3.5 16.5V3.5Q3.5 2 5 2Z " +
          "M13 2H15Q16.5 2 16.5 3.5V16.5Q16.5 18 15 18H13Q11.5 18 11.5 16.5V3.5Q11.5 2 13 2Z");
    public Geometry PauseSymbol => Play(false);
    public Geometry PlaySymbol => Play(true);
    public Geometry Stop => Draw("M6 3.5H14Q16.5 3.5 16.5 6V14Q16.5 16.5 14 16.5H6Q3.5 16.5 3.5 14V6Q3.5 3.5 6 3.5Z");
    public Geometry Queue => Draw("M2 3H18V5H2Z M2 9H12V11H2Z M2 15H10V17H2Z M14 10.2Q14 9.4 14.8 9.9L19 13Q19.6 13.5 19 14L14.8 17.1Q14 17.6 14 16.8Z");
    public Geometry Shuffle => Draw("M1 4H4C6.8 4 8.1 5.9 9.2 7.7L8 9.3C6.7 7.1 5.7 5.8 4 5.8H1Z " +
        "M1 14.2H4C8.4 14.2 9.2 4 14.8 4H16L14.3 2.4L15.6 1.2L19.3 4.9L15.6 8.6L14.3 7.3L16 5.8H14.8C10.5 5.8 9.6 16 4 16H1Z " +
        "M10.1 12L11.2 10.3C12.6 12.6 13.6 14.2 14.9 14.2H16L14.3 12.7L15.6 11.4L19.3 15.1L15.6 18.8L14.3 17.6L16 16H14.9C12.7 16 11.3 14.1 10.1 12Z");

    private const string Loop = "M1 10V9Q1 4 6 4H14L12.3 2.3L13.6 1L17.5 4.9L13.6 8.8L12.3 7.5L14 5.8H6Q2.8 5.8 2.8 9V10Z " +
        "M19 10V11Q19 16 14 16H6L7.7 17.7L6.4 19L2.5 15.1L6.4 11.2L7.7 12.5L6 14.2H14Q17.2 14.2 17.2 11V10Z";
    public Geometry Repeat(string mode) => Draw(mode switch
    {
        "单曲循环" => Loop + " M8 8.4L10 7.2H11V13H9.5V9.2L8.6 9.7Z",
        "列表循环" => Loop,
        _ => "M1 4H19V5.8H1Z M1 9H19V10.8H1Z M1 14H15L13.2 12.2L14.5 11L18.5 14.9L14.5 18.8L13.2 17.5L15 15.8H1Z"
    });

    private const string Heart = "M10 18L2.6 10.6C-2 5.8 4.3 -1.4 10 3.9C15.7 -1.4 22 5.8 17.4 10.6Z";
    public Geometry Favorite(bool selected) => Draw(selected ? Heart : "F0 " + Heart +
        " M10 15.6L3.8 9.4C0.8 6.2 5 1 8.8 5.1L10 6.4L11.2 5.1C15 1 19.2 6.2 16.2 9.4Z");

    private const string Speaker = "M1 8Q1 7 2 7H5L9.1 3.3Q10.5 2.2 10.5 4V16Q10.5 17.8 9.1 16.7L5 13H2Q1 13 1 12Z";
    private const string NearWave = " M12.2 7.6L13.4 6.4Q16.6 10 13.4 13.6L12.2 12.4Q14.4 10 12.2 7.6Z";
    private const string SilentPath = Speaker + " M12.5 7.8L13.7 6.6L16 8.9L18.3 6.6L19.5 7.8L17.2 10L19.5 12.2L18.3 13.4L16 11.1L13.7 13.4L12.5 12.2L14.8 10Z";

    public Geometry Silent => Draw(SilentPath);

    public Geometry Audible(double level) => Draw(level switch
    {
        <= 0 => Speaker + " M13 9.2H18V10.8H13Z",
        < 50 => Speaker + NearWave,
        _ => Speaker + NearWave + " M15 4.8L16.2 3.6Q22 10 16.2 16.4L15 15.2Q19.8 10 15 4.8Z"
    });

    public Geometry Volume(bool muted, double level) => muted ? Silent : Audible(level);

    public Geometry More => Draw("M4.5 10A1.5 1.5 0 1 1 1.5 10A1.5 1.5 0 1 1 4.5 10Z " +
        "M11.5 10A1.5 1.5 0 1 1 8.5 10A1.5 1.5 0 1 1 11.5 10Z M18.5 10A1.5 1.5 0 1 1 15.5 10A1.5 1.5 0 1 1 18.5 10Z");
    public Geometry Collapse => Draw("M1.5 7.5L3 6L10 12.4L17 6L18.5 7.5L10 15.2Z");
    public Geometry Fullscreen(bool exit) => Draw(exit
        ? "M1 6H6V1H8V8H1Z M12 1H14V6H19V8H12Z M1 12H8V19H6V14H1Z M12 12H19V14H14V19H12Z"
        : "M2 2H8V4H4V8H2Z M12 2H18V8H16V4H12Z M2 12H4V16H8V18H2Z M16 12H18V18H12V16H16Z");
}
