using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Momoka.Diagnostics;
using Momoka.Shell.Media;
using Windows.Storage.Streams;

namespace Momoka.Shell.Views;

/// <summary>把一轮不透明的原生像素排成一张纵向位图。整幅移到裁切框内，离散换帧，不做插值。</summary>
internal sealed class PosterComposition : IDisposable
{
    private readonly Image _image;
    private readonly int _width;
    private readonly int _height;
    private readonly int _pitch;
    private readonly int _count;
    private readonly InMemoryRandomAccessStream _stream = new();
    private readonly LoadedImageSurface _surface;
    private ContainerVisual? _host;
    private SpriteVisual? _strip;
    private CompositionSurfaceBrush? _brush;
    private LoadedImageSourceLoadStatus? _status;
    private bool _disposed;
    private int _index;
    private long _due;
    private CompositionClip? _clip;

    internal PosterComposition(Image image, int width, int height, AnimatedPngFrame[] cycle)
    {
        _image = image;
        _width = width;
        _height = height;
        _pitch = height + 2;
        _count = cycle.Length;
        try
        {
            // 顶向下的 32 位 BMP 不再压缩。每帧上下各复制一行边缘像素，避免缩放时采到相邻帧。
            using var writer = new DataWriter();
            var header = new byte[54];
            header[0] = (byte)'B';
            header[1] = (byte)'M';
            Set(2, checked(header.Length + width * 4 * _pitch * _count));
            Set(10, header.Length);
            Set(14, 40);
            Set(18, width);
            Set(22, -_pitch * _count);
            Set(26, 1 | 32 << 16);
            writer.WriteBytes(header);
            var edge = new byte[width * 4];
            foreach (var frame in cycle)
            {
                frame.Pixels.AsSpan(0, edge.Length).CopyTo(edge);
                writer.WriteBytes(edge);
                writer.WriteBytes(frame.Pixels);
                frame.Pixels.AsSpan(frame.Pixels.Length - edge.Length).CopyTo(edge);
                writer.WriteBytes(edge);
            }
            using var buffer = writer.DetachBuffer().AsStream();
            using var target = _stream.GetOutputStreamAt(0).AsStreamForWrite();
            buffer.CopyTo(target);
            target.Flush();
            _stream.Seek(0);
            _surface = LoadedImageSurface.StartLoadFromStream(_stream);
            _surface.LoadCompleted += Loaded;
            void Set(int at, int number) => BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(at), number);
        }
        catch
        {
            if (_surface is not null)
            {
                Clean(() => _surface.LoadCompleted -= Loaded);
                Clean(_surface.Dispose);
            }
            Clean(_stream.Dispose);
            throw;
        }
    }

    private void Loaded(LoadedImageSurface sender, LoadedImageSourceLoadCompletedEventArgs args) => _status = args.Status;

    internal bool Ready => _status.HasValue;
    internal bool Running { get; private set; }
    // 帧索引和截止时间由同一条 UI 帧时钟提交，交接不读取没有运行值回传的动画属性。
    internal (int Index, TimeSpan Remaining) Position() => (_index,
        TimeSpan.FromSeconds(Math.Max(0, _due - Stopwatch.GetTimestamp()) / (double)Stopwatch.Frequency));

    internal void Start(int first, long due)
    {
        if (_status != LoadedImageSourceLoadStatus.Success || _surface.DecodedPhysicalSize.Width != _width
            || _surface.DecodedPhysicalSize.Height != _pitch * _count) throw new InvalidOperationException("PosterSurface");
        if (ElementCompositionPreview.GetElementChildVisual(_image) is not null) throw new InvalidOperationException("PosterLayer");
        var compositor = ElementCompositionPreview.GetElementVisual(_image).Compositor;
        _brush = compositor.CreateSurfaceBrush(_surface);
        _brush.Stretch = CompositionStretch.Fill;
        _strip = compositor.CreateSpriteVisual();
        _strip.Brush = _brush;
        _strip.Size = new Vector2(_width, _pitch * _count);
        _host = compositor.CreateContainerVisual();
        _host.Size = new Vector2(_width, _height);
        _host.Clip = _clip = compositor.CreateInsetClip();
        _host.Children.InsertAtTop(_strip);
        Resize();
        Show(first, due);
        ElementCompositionPreview.SetElementChildVisual(_image, _host);
        Running = true;
    }

    internal void Show(int index, long due)
    {
        if (_disposed || _strip is null || (uint)index >= _count) throw new InvalidOperationException("PosterFrame");
        // 与常规位图路径共用预约和截止时间。逐帧只提交合成位移，像素不再复制或使位图失效。
        _strip.Offset = new Vector3(0, -1 - index * _pitch, 0);
        _index = index;
        _due = due;
    }

    internal void Resize()
    {
        if (_host is null) return;
        if (_image.Stretch != Stretch.UniformToFill) throw new InvalidOperationException("PosterStretch");
        var scale = (float)Math.Max(_image.ActualWidth / _width, _image.ActualHeight / _height);
        if (!float.IsFinite(scale) || scale <= 0) throw new InvalidOperationException("PosterSize");
        var x = (float)(_image.ActualWidth - _width * scale) / 2;
        var y = (float)(_image.ActualHeight - _height * scale) / 2;
        _host.Scale = new Vector3(scale, scale, 1);
        _host.Offset = new Vector3(x, y, 0);
        if (_clip is InsetClip clip)
        {
            clip.LeftInset = clip.RightInset = Math.Max(0, -x / scale);
            clip.TopInset = clip.BottomInset = Math.Max(0, -y / scale);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Running = false;
        Clean(() =>
        {
            if (_host is not null && ReferenceEquals(_host, ElementCompositionPreview.GetElementChildVisual(_image)))
                ElementCompositionPreview.SetElementChildVisual(_image, null);
        });
        // 系统拒绝某一个释放操作时仍归还其余资源。旧层不能持有下一张图的观察者。
        Clean(() => _surface.LoadCompleted -= Loaded);
        Clean(() => _host?.Dispose());
        Clean(() => _clip?.Dispose());
        Clean(() => _strip?.Dispose());
        Clean(() => _brush?.Dispose());
        Clean(_surface.Dispose);
        Clean(_stream.Dispose);
        _host = null;
        _clip = null;
        _strip = null;
        _brush = null;
    }

    private static void Clean(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Warn("海报", $"合成资源关闭时不可用（0x{error.HResult:X8}）");
        }
    }
}
