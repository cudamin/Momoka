using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Infrastructure;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// How a view model asks the user to confirm something it cannot undo. False when the answer is no, and
/// false as well when there is nobody to ask — see <see cref="PageViewModel.ConfirmAsync"/> — so a missing
/// dialog cannot delete a server.
/// <para>
/// A delegate rather than a service registered in the container. The dialog needs the page's
/// <c>XamlRoot</c>, so the page is the only thing that can raise it; what the view model needs is a
/// question and an answer, and that is one signature. An interface here would have exactly one
/// implementation, and it would be the page.
/// </para>
/// </summary>
internal delegate Task<bool> ConfirmRequest(string title, string message, string primary);

/// <summary>
/// What every page's view model has: a progress bar, one notice bar, and a load that is cancelled the
/// moment a newer one starts or the user navigates away.
/// <para>
/// The point of the class is that a page's XAML stops naming its own elements. Before this the pages
/// read <c>Busy.Visibility = Visibility.Visible</c> and <c>Subheading.Text = "正在读取…"</c>, which
/// compiles whatever order it is written in and silently does nothing if a later edit renames the
/// element — and there is no way to look at the page's state without a window on screen. Bound state
/// cannot drift from its element, and it can be read in a test.
/// </para>
/// <para>
/// Public, like <see cref="Presentation.CardItem"/>, because <c>x:Bind</c> compiles against the type by name.
/// Nothing about the shell's own plumbing appears on this surface — a derived view model keeps the
/// services it needs in private fields and takes them through an <c>internal</c> method — so making the
/// type visible to XAML does not make the container visible to anything else.
/// </para>
/// </summary>
public abstract partial class PageViewModel : ObservableObject, IDisposable
{
    /// <summary>
    /// The newest load. Cancelled by the next one, and by navigating away.
    /// <para>
    /// 「哪一趟是最新的」那一段在 Core（<see cref="LoadGeneration"/>），因为它能在那儿被钉住：判错了的页面屏上看着
    /// 完全正常，只是内容属于另一个条目 —— 连着点两个媒体库就会撞上。这里剩下的是「一趟开始和结束时屏上该是什么
    /// 样」，那才是这一层的事。
    /// </para>
    /// </summary>
    private readonly LoadGeneration _loads = new();

    /// <summary>Set by the page that owns this view model; see <see cref="ConfirmRequest"/>.</summary>
    private ConfirmRequest? _confirm;

    /// <summary>True while a load is in flight; drives the indeterminate bar at the top of a page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyVisibility))]
    public partial bool Busy { get; set; }

    /// <summary>
    /// False until the first load has finished, whether it found anything or not. This is what the
    /// startup self-check waits on before it reads a page: a page mid-request has nothing to say yet,
    /// and a screenshot of one is a screenshot of a progress bar.
    /// </summary>
    [ObservableProperty]
    public partial bool IsReady { get; set; }

    /// <summary>
    /// The notice bar's four properties. One bar per page, deliberately: three stacked messages all
    /// saying the server is unreachable is two more than anyone needs, so the first failure wins it
    /// and the rest go to the log.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoticeVisibility))]
    public partial bool NoticeOpen { get; set; }

    [ObservableProperty]
    public partial string? NoticeTitle { get; set; }

    [ObservableProperty]
    public partial string? NoticeMessage { get; set; }

    [ObservableProperty]
    public partial InfoBarSeverity NoticeSeverity { get; set; }

    /// <summary>
    /// 提示条上那颗可选的动作键（目前只有「YouTube 预告需要登录」用）。为 null 时整颗收起；
    /// 文案与动作分开存放，InfoBar 的 XAML 只绑文案和可见性。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoticeActionVisibility))]
    public partial string? NoticeActionLabel { get; set; }

    /// <summary>动作本体不进绑定，避免把委托放进可视树；由页面的点击处理转进来。</summary>
    private Action? _noticeAction;

    public Visibility NoticeActionVisibility => Show(!string.IsNullOrEmpty(NoticeActionLabel));

    internal void InvokeNoticeAction() => _noticeAction?.Invoke();

    /// <summary>
    /// Visibility rather than a bool plus a converter, which is the choice
    /// <see cref="Presentation.CardItem"/> already made and for the same reason: a converter per flag is a
    /// file per flag, and <c>[NotifyPropertyChangedFor]</c> is what makes the derived form safe —
    /// the generator raises this property's change notification from <see cref="Busy"/>'s setter, so
    /// the pair cannot come apart the way a hand-written <c>Raise()</c> list can.
    /// </summary>
    public Visibility BusyVisibility => Show(Busy);

    /// <summary>
    /// 提示条那一条自己的可见性。<c>InfoBar</c> 关着的时候只是把里面的东西收起来，控件本身还在树上、还是
    /// <c>Visible</c>，于是它那 12 的下边距照旧占着一行 —— 一条谁也看不见的提示，在页面顶上留 12 像素的空。
    /// 关着就整个收起来，那 12 才真的不占地方。
    /// </summary>
    public Visibility NoticeVisibility => Show(NoticeOpen);

    /// <summary>
    /// The generator calls this from <see cref="Busy"/>'s setter. It has to live in this class — the
    /// toolkit's <c>On…Changed</c> hooks are partial methods on the class that declares the property —
    /// so it forwards to something a derived class can override.
    /// </summary>
    partial void OnBusyChanged(bool value) => BusyChanged();

    // EndLoad 先结束忙碌，再发布就绪。依赖 IsReady 的绑定要等它真正变化时再读。
    partial void OnIsReadyChanged(bool value) => ReadyChanged();
    protected virtual void ReadyChanged() { }

    /// <summary>
    /// A chance to re-ask every command whether it can run. Override it to call
    /// <c>SomeCommand.NotifyCanExecuteChanged()</c> for the commands gated on <see cref="Busy"/>.
    /// <para>
    /// This is what a command's <c>CanExecute</c> is for and what the pages were doing by hand before:
    /// <c>if (_busy) return;</c> at the top of a click handler leaves the button looking pressable, so
    /// the user's answer to nothing happening is to press it again. Gating it greys it out instead, and
    /// the button and the guard cannot disagree because there is only one of them now.
    /// </para>
    /// </summary>
    protected virtual void BusyChanged()
    {
    }

    /// <summary>Rebuilds the page from the server. Every page has one; the shell's refresh calls it.</summary>
    public abstract Task ReloadAsync();

    /// <summary>Called by the page that hosts this view model, once, when it is constructed.</summary>
    internal void UseConfirm(ConfirmRequest confirm) => _confirm = confirm;

    /// <summary>
    /// 自检用：这一页问得出问题没有。
    /// <para>
    /// 一根看不见的绳子：页面忘了调 <see cref="UseConfirm"/>，<see cref="ConfirmAsync"/> 就一律答「否」——
    /// 于是那颗按钮按下去什么都不发生，屏上一个字都不说。设置页的「恢复默认设置」和服务器页那三处删除全靠它，
    /// 而单测进不到外壳这个程序集。
    /// </para>
    /// </summary>
    internal bool CanConfirm => _confirm is not null;

    /// <summary>Asks the hosting page to put the question to the user. False if there is no page to ask.</summary>
    protected Task<bool> ConfirmAsync(string title, string message, string primary) =>
        _confirm?.Invoke(title, message, primary) ?? Task.FromResult(false);

    protected static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    // 绑定和命令监听器可能同步重算页面状态。按调用方的次序逐项通知，不合并重复项。
    protected void AnnounceLayout(params ReadOnlySpan<string> properties)
    {
        foreach (var property in properties) OnPropertyChanged(property);
    }

    /// <summary>
    /// Starts a load and hands back its token, cancelling whatever was already in flight.
    /// <para>
    /// Paired with <see cref="IsCurrent"/>. Together they replace the
    /// 「keep the source in a field and <c>ReferenceEquals</c> it afterwards」 dance each page used to
    /// write out by hand: an <c>await</c> can only come back after a second load has started, and a
    /// stale continuation that goes on to assign to the page is how a fast click on two libraries ends
    /// up showing the first one's contents under the second one's heading.
    /// </para>
    /// </summary>
    protected CancellationToken BeginLoad()
    {
        return BeginLoad(null);
    }

    /// <summary>先发布请求归属，再通知绑定；同步通知取消或开启新请求后，旧入口不再写状态。</summary>
    protected CancellationToken BeginLoad(Action<CancellationToken>? beforeNotifications, bool preserveNotice = false)
    {
        var token = _loads.Begin();
        if (token.IsCancellationRequested) return token;
        beforeNotifications?.Invoke(token);
        if (!IsCurrent(token)) return token;

        Busy = true;
        if (!IsCurrent(token)) return token;
        IsReady = false;
        if (!preserveNotice && IsCurrent(token)) ClearNotice(token);
        return token;
    }

    protected void ClearNotice(CancellationToken token = default)
    {
        _noticeAction = null;
        NoticeActionLabel = null;
        if (!token.IsCancellationRequested) NoticeOpen = false;
    }

    /// <summary>
    /// 暖缓存已上屏后的后台核对：同样取消上一趟，但不把页面打回加载状态。失败的提示由调用方决定 ——
    /// 「刷新失败、仍显示上次内容」和首次读取失败不是同一句话。
    /// </summary>
    protected CancellationToken BeginBackgroundLoad() => _loads.Begin();

    /// <summary>
    /// Whether the load this token came from is still the newest one. False means a later load has
    /// started, and the caller must return without touching any bound state.
    /// </summary>
    protected bool IsCurrent(CancellationToken token) => _loads.IsCurrent(token);

    /// <summary>Marks a load finished, if it is still the one that matters.</summary>
    protected void EndLoad(CancellationToken token)
    {
        if (!IsCurrent(token)) return;

        Busy = false;
        if (!IsCurrent(token)) return;
        IsReady = true;
    }

    /// <summary>Abandons the load in flight. Called when the page is navigated away from.</summary>
    public virtual void Cancel()
    {
        _loads.Cancel();
        if (!_loads.HasCurrent) Busy = false;
    }

    /// <summary>Puts one failure in front of the user, worded for a person rather than a log.</summary>
    protected void Report(string what, Exception error) =>
        Notify(what, Failure.Describe(error), InfoBarSeverity.Error);

    /// <param name="title">
    /// Null where the message is already a whole sentence addressed to the user, which is how an
    /// <c>InfoBar</c> with no <c>Title</c> has always read.
    /// </param>
    protected void Notify(string? title, string? message, InfoBarSeverity severity,
        string? actionLabel = null, Action? action = null)
    {
        NoticeSeverity = severity;
        NoticeTitle = title;
        NoticeMessage = message;
        NoticeActionLabel = actionLabel;
        _noticeAction = action;
        NoticeOpen = true;
    }

    /// <summary>需要登录才能播的 YouTube 预告：提示条上的动作直接打开登录窗，登录成功后页面原地重试。</summary>
    internal void NotifyTrailerSignInRequired(Action? login) =>
        Notify(UiText.Translate("YouTube 预告需要登录"),
            UiText.Translate("YouTube 要求先登录才能播放这支预告。登录一次，之后的预告会直接在 Momoka 里播放。"),
            InfoBarSeverity.Warning, UiText.Translate("登录 YouTube"), login);

    /// <summary>预告没能加载/起播时的通用提示；关闭由页面收起预览并清掉这条提示。</summary>
    internal void NotifyTrailerLoadFailed(Action? close) =>
        Notify(UiText.Translate("预告加载失败"),
            UiText.Translate("这支预告暂时没有加载出来，可以先关掉它，稍后再进详情页试。"),
            InfoBarSeverity.Warning, UiText.Translate("关闭预告"), close);

    /// <summary>页面自己收起提示条（关闭预告时一起收）。</summary>
    internal void DismissNotice() => ClearNotice();

    public virtual void Dispose()
    {
        _loads.Dispose();
    }
}
