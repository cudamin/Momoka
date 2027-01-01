using System.Buffers.Binary;
using System.Numerics;

// 原生存储、图像加载与合成提交边界。生产条带构造、裁切和动画生命周期均编译链接。
namespace Windows.Storage.Streams
{
    public sealed class InMemoryRandomAccessStream : IDisposable
    {
        internal MemoryStream Storage { get; } = new();
        public static List<InMemoryRandomAccessStream> Created { get; } = [];
        public bool Disposed { get; private set; }
        public InMemoryRandomAccessStream() => Created.Add(this);
        public FixtureOutputStream GetOutputStreamAt(ulong offset) => new(Storage);
        public void Seek(ulong offset) => Storage.Position = (long)offset;
        public void Dispose() { Disposed = true; Storage.Dispose(); }
    }
    public sealed record FixtureOutputStream(MemoryStream Storage);
    public sealed record FixtureDataBuffer(byte[] Bytes);
    public sealed class DataWriter : IDisposable
    {
        private readonly MemoryStream _storage = new();
        public void WriteBytes(byte[] bytes) => _storage.Write(bytes);
        public FixtureDataBuffer DetachBuffer() => new(_storage.ToArray());
        public void Dispose() => _storage.Dispose();
    }
}

namespace System.Runtime.InteropServices.WindowsRuntime
{
    public static class CompositionStreamExtensions
    {
        public static Stream AsStream(this global::Windows.Storage.Streams.FixtureDataBuffer buffer) => new MemoryStream(buffer.Bytes);
        public static Stream AsStreamForWrite(this global::Windows.Storage.Streams.FixtureOutputStream output) => new NonClosingStream(output.Storage);
        private sealed class NonClosingStream(Stream inner) : Stream
        {
            public override bool CanRead => inner.CanRead;
            public override bool CanSeek => inner.CanSeek;
            public override bool CanWrite => inner.CanWrite;
            public override long Length => inner.Length;
            public override long Position { get => inner.Position; set => inner.Position = value; }
            public override void Flush() => inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
            public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
            public override void SetLength(long value) => inner.SetLength(value);
            public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        }
    }
}

namespace Microsoft.UI.Xaml.Media
{
    public enum LoadedImageSourceLoadStatus { Success, NetworkError }
    public sealed record LoadedImageSourceLoadCompletedEventArgs(LoadedImageSourceLoadStatus Status);
    public sealed class LoadedImageSurface : IDisposable
    {
        public static List<LoadedImageSurface> Created { get; } = [];
        public static bool RejectCreate { get; set; }
        public static bool HoldLoading { get; set; }
        public static bool FailLoading { get; set; }
        public static bool RejectSubscription { get; set; }
        public static bool RejectUnsubscription { get; set; }
        public bool Disposed { get; private set; }
        public (double Width, double Height) DecodedPhysicalSize { get; private set; }
        public byte[] Bytes { get; private set; } = [];
        private event Action<LoadedImageSurface, LoadedImageSourceLoadCompletedEventArgs>? Completed;
        public int Subscriptions => Completed?.GetInvocationList().Length ?? 0;
        public event Action<LoadedImageSurface, LoadedImageSourceLoadCompletedEventArgs>? LoadCompleted
        {
            add
            {
                Completed += value;
                if (RejectSubscription) throw new InvalidOperationException("surface subscription rejected");
                if (!HoldLoading) Complete();
            }
            remove
            {
                Completed -= value;
                if (RejectUnsubscription) throw new InvalidOperationException("surface unsubscription rejected");
            }
        }
        public void Complete() => Completed?.Invoke(this, new(FailLoading ? LoadedImageSourceLoadStatus.NetworkError : LoadedImageSourceLoadStatus.Success));
        public static LoadedImageSurface StartLoadFromStream(Windows.Storage.Streams.InMemoryRandomAccessStream stream)
        {
            if (RejectCreate) throw new InvalidOperationException("surface rejected");
            var bytes = stream.Storage.ToArray();
            var surface = new LoadedImageSurface
            {
                Bytes = bytes,
                DecodedPhysicalSize = (BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(18)), -BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(22)))
            };
            Created.Add(surface);
            return surface;
        }
        public void Dispose() => Disposed = true;
    }
}

namespace Microsoft.UI.Composition
{
    public enum CompositionStretch { Fill }
    public class CompositionObject : IDisposable
    {
        public static List<CompositionObject> Created { get; } = [];
        public bool Disposed { get; private set; }
        public static Func<CompositionObject, bool>? RejectDispose { get; set; }
        public CompositionObject() => Created.Add(this);
        public void Dispose()
        {
            Disposed = true;
            if (RejectDispose?.Invoke(this) == true) throw new InvalidOperationException("dispose rejected");
        }
    }
    public sealed class Compositor
    {
        public CompositionSurfaceBrush CreateSurfaceBrush(Microsoft.UI.Xaml.Media.LoadedImageSurface surface) => new();
        public SpriteVisual CreateSpriteVisual() => new();
        public ContainerVisual CreateContainerVisual() => new();
        public InsetClip CreateInsetClip() => new();
    }
    public class Visual : CompositionObject
    {
        public Compositor Compositor { get; } = new();
        public Vector2 Size { get; set; }
        public Vector3 Scale { get; set; }
        public CompositionClip? Clip { get; set; }
        private Vector3 _offset;
        public static bool RejectOffset { get; set; }
        public Vector3 Offset
        {
            get => _offset;
            set { if (RejectOffset) throw new InvalidOperationException("offset rejected"); _offset = value; }
        }
    }
    public sealed class ContainerVisual : Visual { public VisualCollection Children { get; } = new(); }
    public sealed class SpriteVisual : Visual { public CompositionSurfaceBrush? Brush { get; set; } }
    public sealed class VisualCollection { public List<Visual> Values { get; } = []; public void InsertAtTop(Visual visual) => Values.Insert(0, visual); }
    public class CompositionClip : CompositionObject;
    public sealed class InsetClip : CompositionClip
    {
        public float LeftInset { get; set; }
        public float RightInset { get; set; }
        public float TopInset { get; set; }
        public float BottomInset { get; set; }
    }
    public sealed class CompositionSurfaceBrush : CompositionObject { public CompositionStretch Stretch { get; set; } }
}

namespace Microsoft.UI.Xaml.Hosting
{
    public static class ElementCompositionPreview
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Controls.Image, Microsoft.UI.Composition.Visual> Elements = new();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Controls.Image, Microsoft.UI.Composition.Visual> Children = new();
        public static bool RejectChild { get; set; }
        public static Microsoft.UI.Composition.Visual GetElementVisual(Controls.Image image) => Elements.GetValue(image, _ => new());
        public static Microsoft.UI.Composition.Visual? GetElementChildVisual(Controls.Image image) => Children.TryGetValue(image, out var child) ? child : null;
        public static void SetElementChildVisual(Controls.Image image, Microsoft.UI.Composition.Visual? visual)
        {
            if (visual is not null && RejectChild) throw new InvalidOperationException("child rejected");
            Children.Remove(image);
            if (visual is not null) Children.Add(image, visual);
        }
    }
}
