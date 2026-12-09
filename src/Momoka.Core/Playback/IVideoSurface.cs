namespace Momoka.Playback;

/// <summary>
/// The UI-free surface contract for 集成模式: mpv's <c>d3d11-output-mode=composition</c>
/// swapchain becomes an <c>ICompositionSurface</c> drawn by the shell's <c>SpriteVisual</c>.
/// 独立播放 never uses this interface: mpv creates and manages its own top-level window.
/// </summary>
public interface IVideoSurface
{
    /// <summary>
    /// The current rendering size in physical pixels, not DIPs. The shell converts its layout
    /// size with the current <c>RasterizationScale</c> (see <see cref="VideoSurfaceSize.FromDips"/>);
    /// the visual's layout size remains in DIPs. A zero dimension means layout is not ready.
    /// The backend supplies a provisional 1x1 size at initialization so mpv can create its vo.
    /// Safe to read from any thread: return a cached UI measurement, not live XAML properties.
    /// </summary>
    (int Width, int Height) Size { get; }

    /// <summary>
    /// The hosting display's measured refresh rate in Hz, or 0 when unavailable. The windowless
    /// D3D11 composition output cannot detect this itself. Safe to read from a backend thread;
    /// implementations must use cached state or native window queries rather than live XAML.
    /// Read once at playback startup, independently of rendering size and video frame rate.
    /// </summary>
    double DisplayRefreshHz => 0;

    /// <summary>
    /// The requested rendering size or rasterization scale changed. Raised on the UI thread.
    /// Interactive resizing may keep this size stable while the compositor scales live frames;
    /// the final rendering size is published when the drag ends.
    /// The backend writes <see cref="Size"/> to <c>d3d11-composition-size</c>
    /// and refreshes the current swapchain.
    /// </summary>
    event Action? GeometryChanged;

    /// <summary>后端提供线程安全的独立帧副本。参数控制是否包含字幕及 OSD，播放结束后旧委托可安全返回空。</summary>
    void SetFrameCapture(Func<bool, Task<VideoFrame?>>? capture) { }

    /// <summary>
    /// Attaches mpv's <c>display-swapchain</c> to the composition surface;
    /// <see cref="IntPtr.Zero"/> detaches the current picture.
    /// The nonzero COM pointer is borrowed and valid only for the duration of this call.
    /// An implementation retaining it or dispatching work to another thread must synchronously
    /// <c>AddRef</c> before returning and balance that reference with <c>Release</c>, including
    /// dispatcher failure and discarded/stale callbacks. Never release the caller's borrowed reference.
    /// <para>
    /// May be called from any thread. The implementation owns UI dispatch, must not synchronously
    /// wait for the UI thread, and must preserve the latest call's result: a queued old attachment
    /// must never overwrite a later detach or a newer playback's attachment.
    /// </para>
    /// </summary>
    void AttachSwapChain(IntPtr swapChain);
}
