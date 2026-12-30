using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Playback;
using Momoka.Shell.Localization;
using Momoka.Theming;
using Windows.UI.Text;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// One line on the settings page: a label, an optional explanation under it, and one control bound to one
/// setting.
/// <para>
/// The page has around sixty of these and they are all the same handful of shapes, so they are data rather
/// than markup: the view model builds a list of rows and the page renders each one with the template for
/// its shape. The alternative — sixty <c>[ObservableProperty]</c> pairs on one view model and sixty
/// hand-written rows in XAML — is the same page written three times over, and the three copies have to be
/// kept in step by hand.
/// </para>
/// <para>
/// Each row reaches its setting through a read/write pair handed to it at construction rather than holding
/// a settings object and a property name. That keeps the property access compiled and checked: a renamed
/// setting is a build error instead of a row that silently stops working.
/// </para>
/// </summary>
public abstract partial class SettingRow(string label, string? note) : ObservableObject
{
    // 初值装好才接保存回调。连续执行的保存和联动直接用多播委托，数字行要在两者之间读回，单独处理。
    // 重填时仍发属性通知，但不回写，也不影响其他行的编辑。
    private protected bool Updating { get; private set; }

    private protected UpdateScope BeginUpdate()
    {
        Updating = true;
        return new(this);
    }

    private protected readonly ref struct UpdateScope(SettingRow row)
    {
        public void Dispose() => row.Updating = false;
    }

    // 退出模板仍有双向绑定。仅重建普通行的展示值，拒绝编辑草稿、命令和其他复合内容。
    // 不能沿用原行、原选项或它们的写入和保存委托。反向由行类型和标签衔接。
    internal SettingRow? CreateExitSnapshot()
    {
        static bool InRange(double value, double min, double max) => double.IsFinite(value)
            && double.IsFinite(min) && double.IsFinite(max) && value >= min && value <= max;

        switch (this)
        {
            case SettingChoiceRow { Selected: { } selected } choice when choice.Choices.Contains(selected):
                var item = new SettingChoice(selected.Label, static () => { });
                return new SettingChoiceRow(Label, Note, new List<SettingChoice>(1) { item }, item, static () => { })
                {
                    CanWrite = static () => false,
                    IsSubordinate = this.IsSubordinate,
                    IsFirstRow = this.IsFirstRow
                };
            case SettingToggleRow toggle:
                return new SettingToggleRow(Label, Note, toggle.IsOn, static _ => { }, static () => { }, null, static () => false)
                { IsSubordinate = this.IsSubordinate, IsFirstRow = this.IsFirstRow };
            case SettingNumberRow { ResetSize: null } number when InRange(number.Value, number.Minimum, number.Maximum):
                var value = number.Value;
                return new SettingNumberRow(Label, Note, number.Minimum, number.Maximum, value,
                    static _ => { }, () => value, static () => { })
                { IsSubordinate = this.IsSubordinate, IsFirstRow = this.IsFirstRow };
            case SettingSliderRow slider when InRange(slider.Value, slider.Minimum, slider.Maximum)
                && double.IsFinite(slider.Step) && slider.Step > 0:
                return new SettingSliderRow(Label, Note, slider.Minimum, slider.Maximum, slider.Step, slider.Value,
                    static _ => { }, static () => { })
                { IsSubordinate = this.IsSubordinate, IsFirstRow = this.IsFirstRow };
            default:
                return null;
        }
    }

    /// <summary>The text in the left-hand column.</summary>
    public string Label { get; } = label;

    /// <summary>
    /// 这一行是不是上一行的从属项（快捷键页里四颗方向键的步长挂在各自的快捷键行下面，2026-11-24）。只影响缩进：
    /// 让读者一眼看出「这一行属于上面那一行」，而不是两张平级设置。
    /// </summary>
    public bool IsSubordinate { get; init; }

    /// <summary>从属行的左侧缩进；普通行没有外边距。</summary>
    public Thickness RowMargin => IsSubordinate ? new Thickness(20, 0, 0, 0) : new Thickness(0);

    /// <summary>Localized presentation; the original label remains the stable row identity.</summary>
    public string DisplayLabel => UiText.Translate(Label);

    public string DisplayNote => UiText.Translate(Note);

    /// <summary>
    /// The smaller line under the label, or empty when there is none.
    /// <para>
    /// Settable, and observable, for one row: 视频同步 states the value actually in force, and what is in force
    /// changes when 启用插值 is switched a few rows below it. Every other row's note is written once at
    /// construction and never touched — see <see cref="Restate"/> for why this is not a general refresh
    /// mechanism.
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoteVisibility), nameof(DisplayNote))]
    public partial string Note { get; private set; } = note ?? "";

    /// <summary>
    /// Replace the note. <b>Only for a row whose note states another row's consequence</b>, and only from the
    /// row that causes it — the page has no refresh pass and deliberately does not want one (see
    /// <see cref="SettingsViewModel"/>: no 「loading」 flag exists because rows read once and write from then
    /// on). A row that recomputed its own note on every edit would be that flag's problem back again.
    /// </summary>
    internal void Restate(string note) => Note = note ?? "";

    /// <summary>
    /// Collapses the note's <c>TextBlock</c> so an absent note takes no vertical space — and so 精简模式
    /// （设置 → 界面，2026-09-25）can take every note off the page at once.
    /// <para>
    /// The mode is page-wide state, not a per-row one, so it lives on the type instead of being threaded
    /// through sixty constructors: <see cref="SettingsViewModel"/> aligns it while building the page and again
    /// the moment the toggle flips, and every row reads it here. The templates bind this OneWay, and
    /// <see cref="RefreshNoteVisibility"/> is the message that tells them the mode moved — the same message
    /// the <see cref="Note"/> setter already sends for the one row that restates itself.
    /// </para>
    /// </summary>
    public Visibility NoteVisibility =>
        Note.Length == 0 ? Visibility.Collapsed : NotesVisibility;
    public Visibility SupportingNotesVisibility => NotesVisibility;

    /// <summary>精简模式开着：整页的说明都收起。谁设、何时设，见 <see cref="NoteVisibility"/>。</summary>
    internal static bool NotesHidden { get; set; }

    /// <summary>
    /// 「隐藏功能下方说明」开着时，这一行顶上那条细线；说明还在时不画 —— 说明本身就是分隔，多一条线只是噪音。
    /// <para>
    /// 说明一收，每行只剩标签和右边那颗控件，行与行挨在一起就看不出哪一行是一条设置（用户的话，2026-10-27：
    /// 「开启隐藏下方说明之后用线条分割每个功能」）。线画在行的上沿，铺满卡片内宽，和卡片曾经那条 QQ 式分隔线
    /// 同一个站法；每张卡的**第一行不画** —— 卡片自己的上沿就是分界，再画一条就成了贴着卡片边的双线。
    /// </para>
    /// <para>
    /// 第一行由 <see cref="SettingSection"/> 在行表变动时对齐（<see cref="IsFirstRow"/>）。绑定这条属性的是行
    /// 模板根上的 <c>BorderThickness</c>，所以它必须 OneWay：行会在原地增删，首行身份跟着换人。
    /// </para>
    /// </summary>
    public Thickness DividerThickness =>
        NotesHidden && !IsFirstRow ? new Thickness(0, 1, 0, 0) : new Thickness(0);

    private bool _isFirstRow;

    /// <summary>这一行是不是所在卡片的第一行。只由 <see cref="SettingSection"/> 维护，别处不要写。</summary>
    internal bool IsFirstRow
    {
        get => _isFirstRow;
        set
        {
            if (_isFirstRow == value) return;
            _isFirstRow = value;
            OnPropertyChanged(nameof(DividerThickness));
        }
    }

    /// <summary>
    /// 「隐藏功能下方说明」开着时说明收起，否则显示 —— 给设置行模板之外的**手写卡片**用（规则一条，消费方两个，
    /// 所以它在这儿，不抄进卡片的视图模型）。设置 → 通知里那张「通知接管」就是这样一个消费方：2026-09-30
    /// 用户报「我不是开启了 隐藏功能下方说明 为什么下面的说明不隐藏？」—— 手写卡片不经过行的模板，这条开关
    /// 得自己接一次，它当时没接。
    /// </summary>
    internal static Visibility NotesVisibility =>
        NotesHidden ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>
    /// 精简模式拨了一下：对每一行把可见性重算的消息喊一遍。The view model walks the sections and calls this
    /// on every row — a row knows nothing about the mode beyond reading it above. Not a refresh pass in the
    /// sense the page forbids: nothing is recomputed, this only repeats for every row what the Note setter
    /// already does for one.
    /// </summary>
    internal void RefreshNoteVisibility()
    {
        OnPropertyChanged(nameof(NoteVisibility));
        OnPropertyChanged(nameof(SupportingNotesVisibility));
        OnPropertyChanged(nameof(DividerThickness));
    }

    internal const double DefaultControlColumnWidth = 320;
    internal const double NarrowViewportThreshold = 580;
    internal const double NarrowControlColumnWidth = 180;
    private static double s_controlColumnWidth = DefaultControlColumnWidth;

    internal static double CurrentControlColumnWidth => s_controlColumnWidth;

    /// <summary>
    /// 控件那一列的宽度：宽窗固定 320 DIP（所有行控件落在同一条竖线上），
    /// 视口窄于 580 DIP 时缩到 180 DIP，免得左边标签列被挤成竖排。
    /// </summary>
    public GridLength ControlColumnWidth => new(s_controlColumnWidth);

    internal static double ComputeControlColumnWidth(double viewportWidth) =>
        viewportWidth > 0 && viewportWidth < NarrowViewportThreshold
            ? NarrowControlColumnWidth
            : DefaultControlColumnWidth;

    internal static bool SetControlColumnWidth(double width)
    {
        if (Math.Abs(s_controlColumnWidth - width) < 0.01) return false;
        s_controlColumnWidth = width;
        return true;
    }

    internal virtual void RefreshControlColumnWidth() => OnPropertyChanged(nameof(ControlColumnWidth));

    /// <summary>
    /// 自检：精简模式收得下、放得出。就地造一行假开关行拨一遍 —— 单元测试进不到外壳这个程序集，这一条非有
    /// 不可的理由同 <see cref="SettingChoiceRow.Probe"/>：收/放任何一档卡住，屏上的样子都是「拨了没反应」，
    /// 别的读数一个都不动。拨完把标记放回原样，别让自检跑过的那一页停在精简里。
    /// <para>
    /// 拨的是两处：行自己的 <see cref="NoteVisibility"/>（模板那条路），与手写卡片读的
    /// <see cref="NotesVisibility"/>（2026-09-30 补 —— 手写卡片漏接这条开关正是那一天用户报的 bug，
    /// 两条路一起量，将来谁再接一张卡片也不会只接一半）。
    /// </para>
    /// <para>
    /// 2026-10-27 起还量第三处：说明收起后每行顶上那条分隔线（<see cref="DividerThickness"/>）。第一行不画、
    /// 其余行画，说明放回来就撤掉 —— 三条读数一起量，因为「说明收了但线没出来」和「线出来了但第一行也画了」
    /// 都是屏上看得见、别处读数一个都不动的错。
    /// </para>
    /// <para>
    /// 叫 <c>ProbeCompactMode</c> 而不是 <c>Probe</c>：好几行类型各自有一个自己的静态 <c>Probe</c>，基类再挂
    /// 一个同名的就是把它们全部遮成 CS0108 警告（实测过一轮）。
    /// </para>
    /// </summary>
    internal static (bool Ok, string Detail) ProbeCompactMode()
    {
        var restore = NotesHidden;
        try
        {
            var row = new SettingToggleRow("探针", "一行说明", true, _ => { }, () => { });
            var second = new SettingToggleRow("探针二", "一行说明", true, _ => { }, () => { });
            row.IsFirstRow = true;
            second.IsFirstRow = false;

            NotesHidden = false;
            var shown = row.NoteVisibility == Visibility.Visible;
            var cardsShown = NotesVisibility == Visibility.Visible;
            var noLines = row.DividerThickness.Top == 0 && second.DividerThickness.Top == 0;
            NotesHidden = true;
            var taken = row.NoteVisibility == Visibility.Collapsed;
            var cardsTaken = NotesVisibility == Visibility.Collapsed;
            var firstLine = row.DividerThickness.Top;
            var secondLine = second.DividerThickness.Top;
            NotesHidden = false;
            var given = row.NoteVisibility == Visibility.Visible;
            var linesGone = second.DividerThickness.Top == 0;

            if (!cardsShown || !cardsTaken) return (false, "手写卡片那条说明的收放没跟上「隐藏功能下方说明」");

            var dividers = firstLine == 0 && secondLine == 1 && noLines && linesGone;
            return (shown && taken && given && cardsShown && cardsTaken && dividers,
                $"说明默认{(shown ? "显示" : "没显示")}、精简拨上{(taken ? "收起" : "还在")}、拨回{(given ? "放出来" : "没放出来")}"
                + $"；手写卡片那条同此（{(cardsShown ? "默认显示" : "默认就没显示")}、{(cardsTaken ? "拨上收起" : "拨上没收")}）"
                + $"；分隔线默认{(noLines ? "不画" : "还在")}、精简拨上时首行{(firstLine == 0 ? "不画" : "画了")}"
                + $"其余行{(secondLine == 1 ? "画" : "没画")}、拨回{(linesGone ? "撤掉" : "还在")}");
        }
        finally
        {
            NotesHidden = restore;
        }
    }
}

/// <summary>
/// One entry in a <see cref="SettingChoiceRow"/>'s drop-down. It carries the act of choosing it rather than
/// the value chosen, which is what lets one non-generic row type serve enums, mpv option strings and
/// shader profile names alike: the value stays inside the closure the factory built, correctly typed, and
/// never has to be cast back out of an <c>object</c>.
/// </summary>
public sealed class SettingChoice
{
    private readonly Action _apply;

    internal SettingChoice(string label, Action apply) : this(label, apply, null) { }

    internal SettingChoice(string label, Action apply, SettingChoiceSwatch? swatch)
    {
        Label = label;
        _apply = apply;
        Swatch = swatch;
    }

    /// <summary>What the drop-down shows.</summary>
    public string Label { get; }

    public string DisplayLabel => UiText.Translate(Label);
    public SettingChoiceSwatch? Swatch { get; }
    public Visibility SwatchVisibility => Swatch is null ? Visibility.Collapsed : Visibility.Visible;
    public SolidColorBrush? SwatchBackground => Swatch?.Background;
    public SolidColorBrush? SwatchForeground => Swatch?.Foreground;
    public SolidColorBrush? SwatchSurface => Swatch?.Surface;
    public SolidColorBrush? SwatchText => Swatch?.Text;

    internal void Apply() => _apply();

    public override string ToString() => DisplayLabel;
}

/// <summary>主题选项的装饰色样。画刷只在实际显示时创建，普通设置和无窗口测试不触碰 WinUI。</summary>
public sealed class SettingChoiceSwatch
{
    private readonly ThemeColor _backgroundColor;
    private readonly ThemeColor _foregroundColor;
    private readonly ThemeColor _surfaceColor;
    private readonly ThemeColor _textColor;
    private SolidColorBrush? _background;
    private SolidColorBrush? _foreground;
    private SolidColorBrush? _surface;
    private SolidColorBrush? _text;

    internal SettingChoiceSwatch(UiPalette colors)
    {
        _backgroundColor = colors.Window;
        _foregroundColor = colors.Accent;
        _surfaceColor = colors.Surface;
        _textColor = colors.Text;
    }

    public string BackgroundHex => _backgroundColor.ToRgbHex();
    public string ForegroundHex => _foregroundColor.ToRgbHex();
    public string SurfaceHex => _surfaceColor.ToRgbHex();
    public string TextHex => _textColor.ToRgbHex();
    public SolidColorBrush Background => _background ??= new(ThemeHost.ToColor(_backgroundColor));
    public SolidColorBrush Foreground => _foreground ??= new(ThemeHost.ToColor(_foregroundColor));
    public SolidColorBrush Surface => _surface ??= new(ThemeHost.ToColor(_surfaceColor));
    public SolidColorBrush Text => _text ??= new(ThemeHost.ToColor(_textColor));
}

/// <summary>A drop-down bound to one setting.</summary>
public sealed partial class SettingChoiceRow : SettingRow
{
    private readonly Action _saveAndNotify;

    private bool _selectionRejected;

    internal SettingChoiceRow(
        string label,
        string? note,
        IReadOnlyList<SettingChoice> choices,
        SettingChoice? selected,
        Action save,
        Action? after = null)
        : base(label, note)
    {
        Choices = choices;
        Selected = selected;

        // Set last, so seeding the value above did not write it straight back to the settings file. A guard
        // per row rather than one 「loading」 flag over the whole page: the page-wide version also
        // suppressed genuine edits for as long as it was up, and had to be reasoned about globally.
        _saveAndNotify = save + after;
    }

    /// <summary>
    /// The drop-down's entries.
    /// <para>
    /// Observable for one row: 音频输出设备's list has to be read out of a throwaway libmpv context, which is
    /// tens of milliseconds of native work, so the page is built with 「自动」 plus whatever the settings file
    /// holds and <see cref="Fill"/> puts the real devices in a moment later. Same shape as the 字幕字体 picker.
    /// Every other row's list is fixed at construction.
    /// </para>
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<SettingChoice> Choices { get; private set; }

    public SettingChoice? Selected
    {
        get;
        set
        {
            // 拒绝选择时不触发通知。赋值后再 Fill 旧项会在 WinUI 仍处理选择时重入同一绑定。
            if (ReferenceEquals(field, value)) return;
            if (!Updating && CanWrite is { } canWrite && (value is null || !canWrite() || !Choices.Contains(value)))
            {
                _selectionRejected = true;
                return;
            }
            _selectionRejected = false;
            OnPropertyChanging();
            field = value;
            if (!Updating && _saveAndNotify is not null && value is not null)
            {
                value.Apply();
                _saveAndNotify();
            }
            OnPropertyChanged();
        }
    }

    /// <summary>由行的所有者拒绝过期控件的迟到选择，重填仍走 Fill。</summary>
    internal Func<bool>? CanWrite { get; set; }

    /// <summary>
    /// Swap in a list that had to be fetched, and re-point the selection at the equivalent entry.
    /// <para>
    /// The reseed must not look like an edit — by now the save callback is wired, so a plain assignment would
    /// write the value back to disk and fire <c>after</c>. That is not academic: the entry handed in here is a
    /// different object from the one the page was built with, so <c>Selected</c> genuinely changes every time.
    /// </para>
    /// </summary>
    internal void Fill(IReadOnlyList<SettingChoice> choices, SettingChoice? selected)
    {
        using var update = BeginUpdate();
        Choices = choices;
        Selected = selected;
    }

    /// <summary>
    /// 从属设置改变有效选择时沿用原选项对象，不写盘、不触发 after，也不替换控件。
    /// 目标标签不在现有选项里（或为空）时保持原选择 —— 清空只会让下拉露出空框，看不出发生了什么。
    /// </summary>
    internal void ReseedSelection(string? label)
    {
        var selected = Choices.FirstOrDefault(choice => choice.Label == label);
        if (selected is null) return;
        if (!ReferenceEquals(Selected, selected)) Fill(Choices, selected);
        else if (_selectionRejected)
        {
            // 隐藏窗口会保留下拉框。迟到的选择只改了控件，在重开时按原档位校正一次。
            _selectionRejected = false;
            OnPropertyChanged(nameof(Selected));
        }
    }

    /// <summary>
    /// 自检：选一项之后写盘一次，而且那一行自己的说明真的跟着重写了 —— 就地造一个假的下拉行按一下，不碰设置
    /// 文件、也不碰屏上那一页（同 <see cref="SettingHomeLayoutRow.Probe"/> 的做法）。
    /// <para>
    /// 这一条非有不可，理由和箭头那一条一样：单元测试进不到外壳这个程序集，而这台机器上注不进鼠标事件，所以
    /// 「点开下拉、选一项」这一下没法自动做一遍。而少了 <c>after</c> 这根线，屏上看不出任何区别 —— 说明还在，
    /// 只是说的是上一次的事。视频同步那一行正是这么骗了一轮：它只在「启用插值」变的时候重算，自己被改的时候
    /// 不重算，于是选完显示同步，底下还写着「此刻生效：音频同步」。
    /// </para>
    /// </summary>
    internal static (bool Ok, string Detail) Probe()
    {
        var saves = 0;
        var picked = "";
        SettingChoiceRow? row = null;

        var choices = new List<SettingChoice>
        {
            new("甲", () => picked = "甲"),
            new("乙", () => picked = "乙")
        };

        row = new SettingChoiceRow(
            "探针", "此刻生效：甲", choices, choices[0], () => saves++,
            () => row!.Restate($"此刻生效：{picked}"));

        // 装值那一下不算用户改的：既不写盘，也不重写说明。
        var quiet = saves == 0 && row.Note == "此刻生效：甲" && picked.Length == 0;

        row.Selected = choices[1];

        var applied = picked == "乙" && saves == 1;
        var restated = row.Note == "此刻生效：乙";

        return (quiet && applied && restated,
            $"假下拉行：装值时{(quiet ? "不写盘也不改说明" : "就写盘或者改了说明")}、"
                + $"选一项后{(applied ? "写盘一次" : $"写盘 {saves} 次")}、"
                + $"说明{(restated ? "跟着改成了" : "没跟上，还是")}「{row.Note}」");
    }
}

/// <summary>
/// A switch bound to one setting. Unlike the other rows this one carries its own header and sits full
/// width, so its label is not in the shared left-hand column and its note becomes the tooltip.
/// <para>
/// The optional <c>after</c> hook is the same shape <see cref="SettingChoiceRow"/> has: fired after the
/// save, for the row whose flip has consequences beyond the document. 精简模式 is the one that needs it —
/// the whole page's notes follow that switch, and they live on the rows, not in the file.
/// </para>
/// </summary>
public sealed partial class SettingToggleRow : SettingRow
{
    private readonly Action<bool> _write;
    private readonly Func<bool>? _canWrite;
    private readonly Action _saveAndNotify;

    internal SettingToggleRow(string label, string note, bool value, Action<bool> write, Action save, Action? after = null)
        : this(label, note, value, write, save, after, null)
    {
    }

    internal SettingToggleRow(string label, string note, bool value, Action<bool> write, Action save, Action? after, Func<bool>? canWrite)
        : base(label, note)
    {
        IsOn = value;
        _write = write;
        _canWrite = canWrite;
        _saveAndNotify = save + after;
    }

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    /// <summary>
    /// 把开关摆到它真正生效的那一档，不算一次用户拨动 —— 不写、不存、不再喊 <c>after</c>。
    /// <para>
    /// 只有设置 → 界面那张卡上的「开机自启」用得上：它写的不是设置文件而是机器上的启动项，而那一下可能办不成
    /// （组策略挡住、注册表只读、安全软件拦下）。不摆回去的话，开关停在用户拨的那一档、机器上什么都没变，
    /// 而这一页没有任何别的读数会响 —— 正是这一页最怕的「界面在骗人」。别的开关写的是内存里的文档，失败只会让
    /// 顶上那条「未保存」亮起来，用不到这一手。
    /// </para>
    /// </summary>
    internal void Reseed(bool value)
    {
        using var update = BeginUpdate();
        IsOn = value;
    }

    partial void OnIsOnChanged(bool oldValue, bool newValue)
    {
        if (_saveAndNotify is null || Updating) return;
        if (_canWrite?.Invoke() == false)
        {
            Reseed(oldValue);
            return;
        }
        _write(newValue);
        _saveAndNotify();
    }
}

/// <summary>
/// A heading and a tighter stack of switches, for a set of related on/off options — the passthrough codecs
/// are one setting each but read as one question, so they are grouped instead of spread out like the rest.
/// </summary>
public sealed class SettingToggleGroupRow : SettingRow
{
    internal SettingToggleGroupRow(string heading, IReadOnlyList<SettingToggleRow> toggles)
        : base(heading, null) => Toggles = toggles;

    public IReadOnlyList<SettingToggleRow> Toggles { get; }
}

/// <summary>
/// A spinner bound to one numeric setting, clamped to the range the setting accepts.
/// <para>
/// After the save, the value is read back out of the settings document and shown — which is not always the
/// number that was typed, because saving normalises the document: a subtitle size in the dead band below 16
/// is lifted to 16, and a 低清阈值 that crossed 高清阈值 is pushed under it. Without the read-back the box goes
/// on showing a number the settings file does not contain, and nothing corrects it short of rebuilding the
/// page. The same idea as <see cref="SettingTextRow"/>'s commit handing back the text to display.
/// </para>
/// </summary>
public sealed partial class SettingNumberRow : SettingRow
{
    private readonly Action<double> _write;
    private readonly Func<double> _reread;
    private readonly Action _save;
    private readonly Action? _after;

    internal Action? ResetSize { get; init; }
    public double NumberWidth => ResetSize is null ? 160 : 84;
    public Visibility SizeResetVisibility => ResetSize is null ? Visibility.Collapsed : Visibility.Visible;
    public void RestoreSize() => ResetSize?.Invoke();

    internal SettingNumberRow(string label, string? note, double minimum, double maximum, double value, Action<double> write, Func<double> reread, Action save, Action? after = null)
        : base(label, note)
    {
        Minimum = minimum;
        Maximum = maximum;
        Value = Math.Clamp(value, minimum, maximum);
        Placeholder = Format(Value);
        _write = write;
        _reread = reread;
        _save = save;
        _after = after;
    }

    public double Minimum { get; }

    public double Maximum { get; }

    [ObservableProperty]
    public partial double Value { get; set; }

    /// <summary>
    /// 输入框清空后显示的灰字：此刻仍在生效的值。NumberBox 清空时 Value 变 NaN，提交被忽略（见
    /// OnValueChanged），设置原封不动 —— 没有这个灰字，空框看起来就像「已经归零」，实际全局音频延迟
    /// 还照旧带着（2026-09-30 实测：清空后 UIA 读到空框、配置里仍是 -5000）。跟读回的存储值走，
    /// 提交和 <see cref="Reseed"/> 后都刷新；不清空时它藏在底下不占地方。
    /// </summary>
    [ObservableProperty]
    public partial string Placeholder { get; private set; }

    /// <summary>Re-reads the setting into the box without writing it back — for a value another row moved.</summary>
    internal void Reseed(double value)
    {
        using var update = BeginUpdate();
        Value = value;
        Placeholder = Format(value);
    }

    partial void OnValueChanged(double value)
    {
        // An emptied NumberBox reports NaN. Writing that through would replace a real setting with
        // nothing, so a cleared box leaves the setting where it was until a number is typed — and the
        // placeholder keeps saying what that retained value is, so an empty box cannot read as 「已经归零」.
        if (_save is null || Updating || double.IsNaN(value)) return;

        using (BeginUpdate())
        {
            _write(value);
            _save();

            var stored = _reread();
            if (stored != value) Value = stored;
            Placeholder = Format(stored);
        }

        _after?.Invoke();
    }

    private static string Format(double value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// A slider bound to one numeric setting, for values where dragging beats typing. The step is explicit
/// because WinUI otherwise reports fractions of one; the value rides beside the track as
/// <see cref="ValueLabel"/>, because a dragged thumb says nothing about the number it left — and on rows
/// like 描边大小 a tenth of a unit is the difference the user is dragging for.
/// </summary>
public sealed partial class SettingSliderRow : SettingRow
{
    private readonly Action<double> _write;
    private readonly Action _saveAndNotify;

    internal SettingSliderRow(string label, string? note, double minimum, double maximum, double step, double value,
        Action<double> write, Action save, Action? after = null)
        : base(label, note)
    {
        Minimum = minimum;
        Maximum = maximum;
        Step = step;
        Value = Math.Clamp(value, minimum, maximum);
        _write = write;
        _saveAndNotify = save + after;
    }

    public double Minimum { get; }

    public double Maximum { get; }

    public double Step { get; }

    [ObservableProperty]
    public partial double Value { get; set; }

    /// <summary>
    /// The number beside the track. Two decimals cover every slider built so far — the mpv-unit rows
    /// (描边 0.5、mpv 自己的 1.65) and the percents — without trailing zeros on the integer ones.
    /// </summary>
    public string ValueLabel => Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    internal void Reseed(double value)
    {
        using var update = BeginUpdate();
        Value = Math.Clamp(value, Minimum, Maximum);
        OnPropertyChanged(nameof(ValueLabel));
    }

    partial void OnValueChanged(double value)
    {
        if (_saveAndNotify is null || Updating) return;
        OnPropertyChanged(nameof(ValueLabel));
        _write(value);
        // 保存请求只登记/合并；预览和播放器选项仍在本次 UI 修改中实时反馈。
        _saveAndNotify();
    }
}

/// <summary>
/// A text box bound to one setting.
/// <para>
/// Commits when the box loses focus, not per keystroke — which is what <c>x:Bind</c> does for
/// <c>TextBox.Text</c> without being asked, and is the only sensible choice here: a setting saved per
/// keystroke would rewrite the settings file a dozen times while a path is being typed, and would hand mpv
/// half a font name.
/// </para>
/// <para>
/// The commit hands back the text to display, which is not always the text that was typed: a list setting
/// tidies its separators, a language list is canonicalised by the catalogue, and a pasted path loses its
/// quotes. Showing the typed text in those cases would claim something was saved that was not.
/// </para>
/// </summary>
public sealed partial class SettingTextRow : SettingRow
{
    internal bool IsEditing { get; set; }
    private readonly Func<string, string> _commit;
    private readonly Action _saveAndNotify;

    internal SettingTextRow(string label, string? note, string placeholder, string value, Func<string, string> commit,
        Action save, Action? after = null)
        : base(label, note)
    {
        Placeholder = placeholder;
        Text = value;
        _commit = commit;
        _saveAndNotify = save + after;
    }

    public string Placeholder { get; }

    public string DisplayPlaceholder => UiText.Translate(Placeholder);

    [ObservableProperty]
    public partial string Text { get; set; }

    internal void Reseed(string value)
    {
        if (IsEditing) return;
        using var update = BeginUpdate();
        Text = value;
    }

    partial void OnTextChanged(string value)
    {
        if (_saveAndNotify is null || Updating) return;
        using (BeginUpdate())
        {
            var display = _commit(value);
            if (!string.Equals(display, value, StringComparison.Ordinal)) Text = display;
        }
        _saveAndNotify();
    }
}

/// <summary>
/// A colour bound to one setting, as an HTML 颜色代码 — 「字幕颜色改为使用HTML颜色代码」（2026-09-06）.
/// The stored value is <c>#RRGGBB</c>, or the empty string for 「不设置，跟随 mpv 自己的默认」; the
/// picking itself is the <see cref="Views.HtmlColorPicker"/> the row's swatch opens, which writes this
/// property through a two-way binding only on a real commit (a pointer release, a number box, a typed
/// code) — a drag across the saturation square must not save the settings file forty times on the way.
/// <para>
/// The swatch and the code beside it are drawn from <see cref="Color"/> here rather than held by the
/// picker, because they are the row's value and have to be right even while the picker is closed.
/// </para>
/// </summary>
public sealed partial class SettingColorRow : SettingRow
{
    private readonly Action<string> _write;
    private readonly Action _save;
    private readonly bool _seeded;
    private Action<string?>? _preview;
    private Action? _finish;
    private string? _originalColor;
    private bool _restoring;

    private bool _useDefault;
    internal Action? RefreshColor { get; set; }
    internal event Action? EditInvalidated;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveLabel))]
    public partial string EffectiveHex { get; internal set; } = "";

    public string EffectiveLabel => EffectiveHex.Length == 0 ? "" : UiText.Format("对比度调整后 {0}", EffectiveHex);

    public bool RequiresConfirmation { get; private set; }
    public string DefaultColor { get; private set; } = "";
    public bool IsEditing => _originalColor is not null;

    internal void ConfigureConfirmation(string defaultColor, Action<string?> preview, Action finish)
    {
        RequiresConfirmation = true;
        DefaultColor = defaultColor;
        _preview = preview;
        _finish = finish;
    }

    public void BeginEdit()
    {
        if (!RequiresConfirmation || IsEditing) return;
        _originalColor = Color;
        _useDefault = false;
    }

    internal void PreviewDefault()
    {
        if (!IsEditing) return;
        _useDefault = true;
        SetDisplayColor(DefaultColor);
        _preview?.Invoke(null);
    }

    public bool CommitEdit()
    {
        if (!IsEditing || !HtmlColor.TryParseExact(Color, out var rgb)) return false;
        var original = _originalColor;
        _originalColor = null;
        var value = HtmlColor.Format(rgb);
        SetDisplayColor(value);
        if (_useDefault || !string.Equals(original, value, StringComparison.OrdinalIgnoreCase))
        {
            _write(_useDefault ? "" : value);
            _save();
        }
        _finish?.Invoke();
        return true;
    }

    public void CancelEdit()
    {
        if (_originalColor is not { } original) return;
        _originalColor = null;
        SetDisplayColor(original);
        _finish?.Invoke();
    }

    // 切换深浅或恢复默认仅重填控件，不触发预览或保存。
    internal void Reseed(string value, string defaultColor)
    {
        if (IsEditing)
        {
            _originalColor = null;
            EditInvalidated?.Invoke();
        }
        DefaultColor = defaultColor;
        SetDisplayColor(value);
    }

    private void SetDisplayColor(string value)
    {
        _restoring = true;
        try { Color = value; }
        finally { _restoring = false; }
    }

    internal SettingColorRow(string label, string? note, string value, Action<string> write, Action save)
        : base(label, note)
    {
        Color = value;
        _write = write;
        _save = save;
        _seeded = true;
    }

    /// <summary><c>#RRGGBB</c>, or the empty string for 「不设置」.</summary>
    [ObservableProperty]
    public partial string Color { get; set; }

    /// <summary>The swatch: the colour itself, or null when 「不设置」 is what the row says.</summary>
    public Brush? Swatch
    {
        get
        {
            if (!HtmlColor.TryParse(Color, out var rgb)) return null;
            var (r, g, b) = HtmlColor.Rgb(rgb);
            return new SolidColorBrush(Windows.UI.Color.FromArgb(255, r, g, b));
        }
    }

    /// <summary>The code beside the swatch, or what 「不设置」 looks like when there is none.</summary>
    public string HexLabel => HtmlColor.TryParse(Color, out _) ? Color.ToUpperInvariant() : "不设置";

    public string DisplayHexLabel => UiText.Translate(HexLabel);

    partial void OnColorChanged(string value)
    {
        if (!_seeded) return;

        OnPropertyChanged(nameof(Swatch));
        OnPropertyChanged(nameof(HexLabel));
        OnPropertyChanged(nameof(DisplayHexLabel));

        if (_restoring) return;
        if (RequiresConfirmation)
        {
            if (IsEditing && HtmlColor.TryParseExact(value, out _))
            {
                _useDefault = false;
                _preview?.Invoke(value);
            }
            return;
        }
        _write(value);
        _save();
    }

    /// <summary>
    /// 自检：选一个颜色写盘一次、清除也写盘一次，色块跟着走 —— 就地造一个假的颜色行拨两下，不碰设置
    /// 文件、也不碰屏上那一页（同 <see cref="SettingChoiceRow.Probe"/> 的做法）。
    /// <para>
    /// 这一条非有不可，理由和下拉行那一条一样：单元测试进不到外壳这个程序集，而这台机器上注不进鼠标事件，
    /// 所以「点开色块、拖一块颜色」这一下没法自动做一遍。坏法是看不见的那种：写盘的那根线没接上，屏上色块
    /// 照样跟着拾色器变，只有设置文件还停在旧值上。
    /// </para>
    /// </summary>
    internal static (bool Ok, string Detail) Probe()
    {
        var writes = 0;
        var written = "";
        var row = new SettingColorRow("探针", null, "#AC5D5D", value => { writes++; written = value; }, () => { });

        var seeded = writes == 0 && row.Color == "#AC5D5D" && row.Swatch is not null;
        row.Color = "#00FF00";
        var picked = writes == 1 && written == "#00FF00" && row.HexLabel == "#00FF00";
        row.Color = "";
        var cleared = writes == 2 && written.Length == 0 && row.Swatch is null && row.HexLabel == "不设置";

        return (seeded && picked && cleared,
            $"假颜色行：装值{(seeded ? "不写盘、色块画得出来" : "就写盘或者画不出色块")}、"
                + $"选一个颜色{(picked ? "写盘一次" : $"写盘 {writes} 次")}、"
                + $"清掉{(cleared ? "也写盘、色块退成「不设置」" : "没写盘或者色块没跟上")}");
    }
}

/// <summary>
/// 一行一个可重绑的播放器快捷键：左边动作名，右边一个抓键的方框（<see cref="Views.ShortcutCaptureBox"/>）。
/// <para>
/// 这一行是个过路的：真正的判断（这个键归谁、冲不冲突、存文件长什么样）在 Core 的 <c>ShortcutCatalog</c>，
/// 落盘和冲突提示在 <c>SettingsViewModel</c>。行只做两件事 —— 显示 VM 算好的 <see cref="ComboText"/>，把方框
/// 抛来的「敲定了一个键」经 <see cref="OnCommitted"/> 转交回 VM（token 串，空串=按了 ×）。所以它不写盘、也没有
/// 别的行那套装值护栏：<see cref="ComboText"/> 只是拿来显示的，改它不触发任何写入。
/// </para>
/// </summary>
public sealed partial class SettingShortcutRow : SettingRow
{
    private readonly Action<string> _commit;

    internal SettingShortcutRow(string label, string id, string combo, Action<string> commit)
        : base(label, null)
    {
        Id = id;
        ComboText = combo;
        _commit = commit;
    }

    /// <summary>动作 Id（见 <c>ShortcutCatalog</c>）。VM 刷新和自检按它认这一行。</summary>
    public string Id { get; }

    /// <summary>屏上那串组合键，VM 用 <c>ShortcutCatalog.Format</c> 算好；绑定变了 VM 重设它。</summary>
    [ObservableProperty]
    public partial string ComboText { get; set; }

    /// <summary>方框敲定了一个组合键或按了 × —— 转交回 VM（token 串，空串=清除）。x:Bind 事件绑到这里。</summary>
    public void OnCommitted(object sender, string token) => _commit(token);

    /// <summary>
    /// 自检：装值不喊回调、抓到键喊一次、按 × 喊空串 —— 就地造一个假行拨两下（同别的行 Probe 的做法）。
    /// 真正的判断在 Core 的 <c>ShortcutCatalog</c>（单测钉着）和 VM，这一条只钉住行本身那根转交的线没断。
    /// </summary>
    internal static (bool Ok, string Detail) Probe()
    {
        var commits = new List<string>();
        var row = new SettingShortcutRow("探针", "toggle-pause", "空格", commits.Add);

        var seeded = commits.Count == 0 && row.ComboText == "空格";

        row.OnCommitted(row, "Ctrl+M");
        var bound = commits.Count == 1 && commits[0] == "Ctrl+M";

        row.OnCommitted(row, "");
        var cleared = commits.Count == 2 && commits[1].Length == 0;

        return (seeded && bound && cleared,
            $"假快捷键行：装值{(seeded ? "不喊回调、显示得出「空格」" : "就喊了回调或没显示对")}、"
            + $"抓到组合键{(bound ? "喊一次回调" : $"喊了 {commits.Count} 次")}、"
            + $"按 × {(cleared ? "喊空串" : "没喊空串")}");
    }
}

/// <summary>
/// 一行读数，加一颗可有可无的按钮 —— 「关于」那张卡上的每一行都是这个形状：左边是标签，底下一行是值
/// （版本号、一个目录），右边那颗按钮把那个目录在资源管理器里打开。
/// <para>
/// 和别的行反着：这一行不写设置，所以它没有读写对，也没有 <c>Save</c>。它存在的理由是「这一页上有些事只是
/// 要说出来」—— 在它之前，整个程序没有一处显示自己的版本号，也没有一处能一键打开日志目录（诊断页那颗按钮
/// 只开日志，设置文件和缓存都得自己去找）。
/// </para>
/// </summary>
public sealed partial class SettingFactRow : SettingRow
{
    private readonly Action? _act;

    internal SettingFactRow(string label, string? note, string value, string? actionLabel = null, Action? act = null)
        : base(label, note)
    {
        Value = value;
        ActionLabel = actionLabel ?? "";
        _act = act;
    }

    /// <summary>
    /// 那一行值。等宽字排，因为多数时候它是一个路径。
    /// <para>
    /// <b>可变</b>，2026-09-29 起：截图保存目录住进了设置页（2026-10-11 起在「播放行为」分类的截图分区卡），而它的落点还印在「关于」卡上 —— 改了
    /// 目录不重开设置窗口，这一行就得当场跟上，不然屏上印的就是一个不再生效的路径。今天的另一个写手是
    /// <c>SettingsViewModel.AnnounceScreenshotDirectory</c>；赋同样的值不喊通知，绑定那边不会白动一趟。
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValueVisibility))]
    public partial string Value { get; internal set; }

    /// <summary>
    /// 值那一行空着就不占地方 —— 「关于」卡底下那三颗动作按钮（备份、恢复配置、恢复默认）只有标签、说明和按钮，
    /// 没有值可显示，而一条空的等宽行会在标签和说明之间垫出一道谁也解释不了的缝。同 <see cref="NoteVisibility"/>。
    /// </summary>
    public Visibility ValueVisibility => Value.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public string ActionLabel { get; }

    public string DisplayActionLabel => UiText.Translate(ActionLabel);

    public string ActionAutomationName => ActionLabel.Length == 0
        ? DisplayLabel
        : UiText.Format("{0}，{1}", DisplayLabel, DisplayActionLabel);

    /// <summary>没有按钮的那几行不给它留位置，同 <see cref="SettingRow.NoteVisibility"/>。</summary>
    public Visibility ActionVisibility =>
        _act is null || ActionLabel.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    [RelayCommand]
    private void Run() => _act?.Invoke();
}

/// <summary>
/// 主页与详情卡片共用的版面表：拖拽或箭头换序、勾选显隐。详情表启用弹簧和完整拖拽提交，
/// 主页保留原有固定项规则。
/// <para>
/// 和别的行不一样，它管的不是一个开关而是一份有序清单，所以读写那一对换成了「拿到这一份」和「这一份变了」：换过
/// 一次次序、或者点过一个勾，都当场写回设置并喊一声（见 <see cref="SettingsViewModel"/> 里造它的那一段）。
/// </para>
/// <para>
/// 表里那几项是 <see cref="HomeRowChoice"/>，顺序就是集合自己的顺序 —— <c>ListView</c> 拖动时改的正是这个集合，
/// 所以「屏上的次序」和「要存的次序」是同一件东西，不用在两处之间对齐。
/// </para>
/// <para>
/// 换次序有两条路：按住往上下拖，或者按那一行右边的两颗箭头（<see cref="HomeRowChoice.UpCommand"/>）。两颗箭头
/// 不是替代品，是这件事唯一验得到的形式 —— 这台机器上注不进鼠标事件（见 CLAUDE.md），拖那一下没法自动做一遍，
/// 而一张拖不动的表在屏上和拖得动的长得一模一样。箭头这条路由 <see cref="Probe"/> 钉着，顺带也给了不使指针的人
/// 一条路。
/// </para>
/// <para>
/// 表里可以有一项「固定」（<see cref="HomeRowChoice.Pinned"/>）—— 轮播图开着时「媒体库」那一排。它永远排第一，
/// 箭头两头灰着，别人也拖不到它前面去（2026-10-31 用户令「开启轮播图后 媒体库顺序 里的 媒体库 固定为第一个」）。
/// </para>
/// </summary>
public sealed partial class SettingHomeLayoutRow : SettingRow
{
    private readonly Action<IReadOnlyList<HomeRowChoice>> _changed;
    private bool _quiet;
    private HomeRowChoice[]? _beforeReorder;

    public bool EnableSpring { get; }

    public SettingHomeLayoutRow? LibraryEntries { get; }

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    internal SettingHomeLayoutRow(
        string label,
        string? note,
        IEnumerable<HomeRowChoice> rows,
        Action<IReadOnlyList<HomeRowChoice>> changed,
        bool enableSpring = false,
        SettingHomeLayoutRow? libraryEntries = null)
        : base(label, note)
    {
        _changed = changed;
        EnableSpring = enableSpring;
        LibraryEntries = libraryEntries;

        foreach (var row in rows) Adopt(row);

        Rows.CollectionChanged += (_, args) =>
        {
            OnPropertyChanged(nameof(ListHeight));

            // 拖一次是两下：先把那一排摘掉，再插到新位置上（ListView 换位走的是 Remove ＋ Add，不是 Move）。
            // 摘掉那一下不写盘 —— 那一刻表里少一排，写出去主页就照少一排重排一遍，被拖的那一排在屏上闪一下
            // 不见了，紧接着插回来的那一下又重排一遍。插回去那一下才是最终次序。
            // 箭头那条路走的是 Move，只产生一次集合通知，所以它落在下面那句上。
            if (args.Action is NotifyCollectionChangedAction.Remove) return;

            // 拖到固定项前面也不作数：钉住的那一排拉回来，其余照新的次序排。挪动自己不再写盘，写盘走下面一次。
            PinToFront();
            MarkEnds();
            Save();
        };

        MarkEnds();
    }

    /// <summary>屏上那张表，顺序就是主页上那几排的顺序。</summary>
    public ObservableCollection<HomeRowChoice> Rows { get; } = [];

    /// <summary>
    /// 主页的表随展开内容自然增高，详情排序和子表仍按行数留出空间。滚动统一交给外层设置页。
    /// </summary>
    public double ListHeight => LibraryEntries is not null ? double.NaN : (Rows.Count * RowHeight) + 8;

    /// <summary>一项占多高。<c>ListViewItem</c> 默认那一档加上勾和把手之后量出来的数。</summary>
    private const double RowHeight = 40;

    // 轮播开关只改变媒体库的固定状态和位置。整表 Reset 会让邻卡移动时所有勾选框一起消失。
    // 目录或账户同时变化、拖动还没落定时，仍交给 Seed 解除旧项回调并丢弃旧拖动。
    internal bool TryChangeLibraryPin(IReadOnlyList<HomeRowChoice> wanted)
    {
        if (LibraryEntries is null || _beforeReorder is not null || _quiet || Rows.Count != wanted.Count) return false;

        var media = Rows.FirstOrDefault(row => ReferenceEquals(row.LibraryEntries, LibraryEntries));
        var to = 0;
        while (to < wanted.Count && wanted[to].LibraryEntries is null) to++;
        if (media is null || to == wanted.Count) return false;

        var target = wanted[to];
        if (media.Pinned == target.Pinned || (target.Pinned && to != 0) || !media.SameContent(target)) return false;
        var peers = Rows.Where(row => row != media).Zip(wanted.Where(row => row != target));
        if (peers.Any(pair => pair.First.Pinned != pair.Second.Pinned || !pair.First.SameContent(pair.Second))) return false;

        var from = Rows.IndexOf(media);
        _quiet = true;
        try
        {
            media.Pinned = target.Pinned;
            if (from == to) MarkEnds();
            else Rows.Move(from, to);
        }
        finally { _quiet = false; }
        return true;
    }

    /// <summary>装表的时候先别喊 —— 那不是用户改的。</summary>
    internal void Seed(IEnumerable<HomeRowChoice> rows)
    {
        // A directory refresh replaces the choices. A late drop must not restore the previous account's rows.
        foreach (var row in (_beforeReorder ?? []).Concat(Rows))
        {
            row.Changed = null;
            row.Shift = null;
        }
        _beforeReorder = null;
        _quiet = true;

        try
        {
            Rows.Clear();
            foreach (var row in rows) Adopt(row);
        }
        finally
        {
            _quiet = false;
        }

        OnPropertyChanged(nameof(ListHeight));
    }

    private void Save()
    {
        if (_quiet || _beforeReorder is not null) return;

        _changed([.. Rows]);
    }

    internal void BeginReorder() => _beforeReorder ??= [.. Rows];

    internal void EndReorder() => EndReorder(save: true);

    internal void CancelReorder() => EndReorder(save: false);

    private void EndReorder(bool save)
    {
        if (_beforeReorder is not { } before) return;
        _beforeReorder = null;
        // 原生拖拽先 Remove 再 Add；离页或取消落在中间时还原完整集合，不保存缺项快照。
        if ((!save && !Rows.SequenceEqual(before)) || Rows.Count != before.Length || before.Any(row => !Rows.Contains(row)))
        {
            _quiet = true;
            try
            {
                Rows.Clear();
                foreach (var row in before) Rows.Add(row);
            }
            finally { _quiet = false; }
            MarkEnds();
            return;
        }
        MarkEnds();
        if (save && !Rows.SequenceEqual(before)) Save();
    }

    private void SaveEdit()
    {
        // Esc 或拖出窗口可能漏掉完成事件；下一次明确编辑先结束旧拖拽，不能让之后的修改一直被吞掉。
        EndReorder(save: false);
        Save();
    }

    /// <summary>把一项收进表里，接上它那两根线：勾变了要写盘，箭头按了要换位。</summary>
    private void Adopt(HomeRowChoice row)
    {
        row.Changed = SaveEdit;
        row.Shift = delta =>
        {
            if (row.Pinned) return;
            EndReorder(save: false);
            OrderedChoice.Move(Rows, row, delta, PinnedCount);
        };
        Rows.Add(row);
    }

    /// <summary>固定项有几个 —— 轮播图开着时「媒体库」那一排占第一位。</summary>
    private int PinnedCount => Rows.Count(row => row.Pinned);

    /// <summary>
    /// 把固定项挪回最前面。拖拽换位走的是 Remove ＋ Add，不让拖到固定项前面去 —— 那一下先摘后插，
    /// 等插回来这一拍再拉回原处，屏上看到的还是「拖不过去」。箭头在换位前检查固定项边界。
    /// 挪动期间不写盘也不重算两头，由调用者那一次统一做。
    /// </summary>
    private void PinToFront()
    {
        var pinned = Rows.FirstOrDefault(row => row.Pinned);
        var from = pinned is null ? -1 : Rows.IndexOf(pinned);
        if (from <= 0) return;

        var quiet = _quiet;
        _quiet = true;
        try { Rows.Move(from, 0); }
        finally { _quiet = quiet; }
    }

    /// <summary>
    /// 箭头的置灰：头一排不能再往上，末一排不能再往下，固定项两头都不亮，固定项下面那一排也不能往上
    /// （那是固定项的地盘）—— 按下去也不动的按钮不该是亮的。
    /// </summary>
    private void MarkEnds()
    {
        var floor = PinnedCount;

        for (var index = 0; index < Rows.Count; index++)
            Rows[index].MarkArrows(index, Rows.Count, floor, Rows[index].Pinned);
    }

    /// <summary>
    /// 自检：那两颗箭头真换得了次序。就地造一张三行的假表按几下，不碰设置文件、也不碰屏上那一张（同 HomeBanner
    /// 那颗探针的做法）。
    /// <para>
    /// 这一条非有不可：单元测试进不到外壳这个程序集，而这台机器上注不进鼠标事件，拖那一下没法自动做一遍。少了它，
    /// 「换次序」就只剩一张截图能说明，而拖得动和拖不动的表拍出来一模一样。
    /// </para>
    /// <para>
    /// 数写盘次数是这一条的一半：一次换位只能写一遍盘 —— 写两遍主页就重排两遍，被挪的那一排在屏上闪一下。
    /// </para>
    /// </summary>
    internal static (bool Ok, string Detail) Probe()
    {
        var saves = 0;
        var table = new SettingHomeLayoutRow(
            "探针",
            null,
            [new HomeRowChoice("a", "甲", true), new HomeRowChoice("b", "乙", true), new HomeRowChoice("c", "丙", true)],
            _ => saves++);

        string Order() => string.Concat(table.Rows.Select(row => row.Key));

        var ends = !table.Rows[0].CanUp && table.Rows[0].CanDown
            && table.Rows[2].CanUp && !table.Rows[2].CanDown;

        table.Rows[1].DownCommand.Execute(null);
        var down = Order() == "acb" && saves == 1;

        table.Rows[2].UpCommand.Execute(null);
        var up = Order() == "abc" && saves == 2;

        table.Rows[0].UpCommand.Execute(null);
        var stop = Order() == "abc" && saves == 2;

        // 轮播图开着时「媒体库」那一排钉在第一位：两边箭头都灰着，别的排往上挪也越不过它。
        var pinSaves = 0;
        var pinned = new SettingHomeLayoutRow(
            "探针二",
            null,
            [new HomeRowChoice("a", "甲", true, pinned: true), new HomeRowChoice("b", "乙", true), new HomeRowChoice("c", "丙", true)],
            _ => pinSaves++);
        string PinnedOrder() => string.Concat(pinned.Rows.Select(row => row.Key));

        var locked = !pinned.Rows[0].CanUp && !pinned.Rows[0].CanDown && !pinned.Rows[1].CanUp && pinned.Rows[1].CanDown;
        pinned.Rows[0].DownCommand.Execute(null);
        pinned.Rows[1].UpCommand.Execute(null);
        var held = PinnedOrder() == "abc" && pinSaves == 0;
        pinned.Rows[1].DownCommand.Execute(null);
        var moved = PinnedOrder() == "acb" && pinSaves == 1;

        return (ends && down && up && stop && locked && held && moved,
            $"三行假表：两头{(ends ? "置灰" : "没置灰")}、下移{(down ? "换得动" : "没换动")}、"
                + $"上移{(up ? "换得回" : "没换回")}、到顶再上移{(stop ? "不动也不写盘" : "动了或者写了盘")}"
                + $"，末了 {Order()}、写盘 {saves} 次；固定项{(locked ? "两边置灰" : "还能挪")}、"
                + $"别的排越不过去{(held ? "按不动" : "挪过去了")}、下面照常换位{(moved ? "换得动" : "没换动")}");
    }
}

/// <summary>主页、语言和关键词表共用的排序命令。各表自行处理拖拽、固定项和保存时机。</summary>
public abstract partial class OrderedChoice : ObservableObject
{
    internal Action<int>? Shift { get; set; }

    [ObservableProperty]
    public partial bool CanUp { get; set; }

    [ObservableProperty]
    public partial bool CanDown { get; set; }

    [RelayCommand]
    private void Up() => Shift?.Invoke(-1);

    [RelayCommand]
    private void Down() => Shift?.Invoke(1);

    internal void MarkArrows(int index, int count, int floor = 0, bool pinned = false)
    {
        CanUp = !pinned && index > floor;
        CanDown = !pinned && index < count - 1;
    }

    // 键盘或读屏可能在边界、拆插中途触发命令。核对当前集合，只产生一次 Move 通知。
    internal static void Move<T>(ObservableCollection<T> items, T choice, int delta, int floor = 0) where T : OrderedChoice
    {
        var from = items.IndexOf(choice);
        var to = from + delta;
        if (from >= 0 && to >= floor && to < items.Count) items.Move(from, to);
    }
}

/// <summary>
/// 主页版面表里的一项：屏上那句标题、认它的那把钥匙、勾了没有，加上换次序那两颗箭头。
/// <para>
/// 勾变了就地喊回去（<see cref="Changed"/>），因为 <c>CheckBox</c> 改的是这一项而不是那张表，集合自己的
/// <c>CollectionChanged</c> 听不见。箭头反过来 —— 它要动的是整张表的次序，所以那一下交回给表去做
/// （<see cref="Shift"/>），写盘还是走集合那条路，和拖一下走的是同一段。
/// </para>
/// </summary>
public sealed partial class HomeRowChoice : OrderedChoice
{
    internal HomeRowChoice(string key, string title, bool visible, bool pinned = false, string? caption = null)
    {
        Key = key;
        Title = title;
        Caption = caption ?? title;
        Pinned = pinned;

        // 直接写属性：这一刻 Changed 还是空的（造完才由那一行挂上），所以不会把「装表」当成「用户点了勾」。
        Visible = visible;
    }

    /// <summary>见 <see cref="Momoka.Emby.HomeLayout"/>。</summary>
    public string Key { get; }

    public string Title { get; }

    /// <summary>
    /// 屏上那一句。聚合模式多账号时，库排前面写着账号用户名（<see cref="Momoka.Emby.HomeLayout.Caption"/>）；
    /// 换次序和勾选写回设置文件的仍是 <see cref="Title"/> —— 前缀只是这一页上的字，不能跟着拖拽写进存档，
    /// 否则关掉聚合模式后它会留在标题里、再开时还叠一层。
    /// </summary>
    public string Caption { get; }

    /// <summary>
    /// 固定在第一位：轮播图开着时「媒体库」那一排（2026-10-31 用户令）。它那排摆在第一屏的哪儿由「主页媒体库
    /// 位置」和窗口高度决定，不随这张表的次序走。固定项两头箭头都灰着，也拖不动，别的排挪不到它前面。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HandleGlyph))]
    public partial bool Pinned { get; internal set; }

    internal bool SameContent(HomeRowChoice other) =>
        Key == other.Key && Title == other.Title && Caption == other.Caption && Visible == other.Visible
        && ReferenceEquals(LibraryEntries, other.LibraryEntries);

    public SettingHomeLayoutRow? LibraryEntries { get; init; }

    public Visibility LibraryExpanderVisibility => LibraryEntries is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility PlainCaptionVisibility => LibraryEntries is null ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>行尾那颗图标：能拖的是把手，固定的是锁（同一支 Segoe 图标字体）。</summary>
    public string HandleGlyph => Pinned ? "\uE72E" : "\uE76F";

    /// <summary>勾变了的时候喊一声；由 <see cref="SettingHomeLayoutRow"/> 挂上。</summary>
    internal Action? Changed { get; set; }

    [ObservableProperty]
    public partial bool Visible { get; set; }

    partial void OnVisibleChanged(bool value) => Changed?.Invoke();

    /// <summary>读屏的人听到的那一句，也是拖动时那块浮起来的东西的名字。</summary>
    public override string ToString() => Title;
}

/// <summary>
/// 字幕示例预览里的一层字：一份示例文字的拷贝，画在自己的偏移上。阴影、描边那八份、正文本身都是一层 ——
/// 屏上没有「给文字描边」这一回事，预览的描边就是这几份拷贝叠出来的，所以它们对模板是同一种东西。
/// mpv 的两种「盒子」样式（opaque-box 的逐行描边/阴影盒）不用文字拷贝表达：IsBox 的那一层是一块
/// 带内边距的色块，正文另画在它上面（Padding 与 BoxMargin 互为相反数，让盒子套住字形而不挪版面）。
/// </summary>
public sealed record PreviewLayer(
    double X,
    double Y,
    Brush Brush,
    string Text,
    FontFamily Family,
    double Size,
    FontWeight Weight,
    bool IsBox = false,
    double Padding = 0)
{
    /// <summary>盒子层垫在字下面（模板绑 Background）；字形层只画字（Background 为 null 就是不画）。</summary>
    public Brush? Background => IsBox ? Brush : null;

    /// <summary>字形层的字要露出来；盒子层没有字，只画那块色。</summary>
    public double GlyphOpacity => IsBox ? 0 : 1;

    /// <summary>盒子套住字形所需的内边距。</summary>
    public Thickness BoxPadding => new(Padding);

    /// <summary>负边距抵消 Padding，让盒子的中心仍落在原本的位置上。</summary>
    public Thickness BoxMargin => new(-Padding);
}

public sealed record SubtitlePreviewLine(IReadOnlyList<PreviewLayer> Layers);

/// <summary>
/// 字幕卡顶上那条「字幕示例」：照 字幕外观 各行的当前值画出的一条样字 —— 「参考图2新增字幕外观功能」
/// （2026-09-06）。它不写任何设置，是这一页上唯一只画不写的行，存在的理由和别的行相反：别的行说的是
/// 「这一项是什么」，它说的是「这十几项合在一起是什么样子」，而那件事在按下播放之前没有任何一处能看见。
/// <para>
/// 数字到像素的换算全是 <see cref="SubtitlePreviewPlan.Plan"/> 的事（Core，单测钉着）；这里只管三件事：
/// 装着 <see cref="Settings.Playback"/> 这一份活的设置对象，<see cref="Refresh"/> 时重算一遍模型，再把
/// 模型翻译成画刷和字体对象给模板绑。翻译在行上而不是在模型上，因为 Core 没有画刷这种东西；每次刷新
/// 重建那几支画刷而不是复用，理由是改一行外观才刷一次，省不到哪里去，而「哪支画刷是旧的」这种账不用记。
/// </para>
/// <para>
/// 刷新的线只有一条：<see cref="SettingsViewModel.Live{T}"/> —— 外观每一行的写入口都从它过，所以它喊
/// 一声 <see cref="Refresh"/>，预览就不可能停在旧样子上。底下「外观应用范围」那半句（ASS/SSA 吃不到这些
/// 外观，除非选了强制）是行自己的说明的事，预览永远画配置的样子：它要照的是这张卡，不是某一条字幕。
/// </para>
/// </summary>
public sealed partial class SettingSubtitlePreviewRow : SettingRow
{
    private readonly PlaybackSettings _subtitles;
    private FontFamily? _family;

    /// <summary>
    /// 预览的放大倍数：一个 mpv 单位画成几个像素。mpv 的字号跟着片源分辨率走，预览没有片源，所以这里
    /// 定一个让出厂字号 50 在 91 高的条里像那张参考图一样站得满的数 —— 这是示意的比例，不是屏幕上的
    /// 比例，行说明里写着这一句。
    /// </summary>
    internal const double Scale = 1.3;

    /// <summary>预览画的字。放在行上而不是 Core，因为它是给屏幕看的词。逗号跟着站：示例连标点一起照，外观对逗号也是描边加阴影的一层。</summary>
    public const string Sample = "字幕示例，\n第二行";

    internal SettingSubtitlePreviewRow(string label, string? note, PlaybackSettings subtitles)
        : base(label, note)
    {
        _subtitles = subtitles;
        Refresh();
    }

    /// <summary>换算好的样子。整体替换、不逐项改，重画一次就是一次换新。</summary>
    [ObservableProperty]
    public partial SubtitlePreviewPlan Model { get; set; }

    /// <summary>重画。外观任一行写完设置后由 <see cref="SettingsViewModel.Live{T}"/> 喊。</summary>
    internal void Refresh()
    {
        _family = null;
        Model = SubtitlePreviewPlan.Plan(_subtitles, Scale, Sample);
    }

    partial void OnModelChanged(SubtitlePreviewPlan value)
    {
        OnPropertyChanged(nameof(StripHeight));
        OnPropertyChanged(nameof(FontFamilyValue));
        OnPropertyChanged(nameof(PlateBrush));
        OnPropertyChanged(nameof(PlatePadding));
        OnPropertyChanged(nameof(Layers));
        OnPropertyChanged(nameof(Lines));
    }

    public double StripHeight => Model.FontSize * 2.6 + 26 + 2 * Model.PlatePadding;

    public FontFamily FontFamilyValue => _family ??= new FontFamily(Model.FontFamily);

    /// <summary>底板那块色，没有底板时是空 —— <c>Background</c> 对 null 的回答就是「不画」。</summary>
    public Brush? PlateBrush => Model.Plate ? BrushFor(Model.PlateColor, Model.PlateOpacity) : null;

    public Thickness PlatePadding => new(Model.PlatePadding);

    public IReadOnlyList<SubtitlePreviewLine> Lines =>
        [.. UiText.Translate(Model.Text).Split('\n').Select(text => new SubtitlePreviewLine(
            [.. Layers.Select(layer => layer with { Text = text })]))];

    /// <summary>
    /// 要叠的几层字，先画的在底下：阴影、描边那一圈，最后是正文本身 —— 所以模板只需要一个叠着画的
    /// <c>ItemsControl</c>，谁在上谁在下就是这份清单的次序，没有第二处要知道这件事。
    /// </summary>
    public IReadOnlyList<PreviewLayer> Layers =>
    [
        .. Model.Layers.Select(layer => new PreviewLayer(
            layer.X, layer.Y, BrushFor(layer.Color, layer.Opacity),
            UiText.Translate(Model.Text), FontFamilyValue, Model.FontSize, Bold(Model.Bold),
            layer.IsBox, layer.Padding)),
        new(0, 0, BrushFor(Model.TextColor, 1), UiText.Translate(Model.Text), FontFamilyValue, Model.FontSize, Bold(Model.Bold))
    ];

    private static Brush BrushFor(string color, double opacity)
    {
        // 模型里的颜色要么来自设置文件（归一化过的 #RRGGBB），要么是写明的 mpv 兜底，走到解析不动这一步
        // 说明上面有人改了规则 —— 画成透明而不是抛，预览坏的样子应该是「少一层」而不是「整页崩」。
        if (!Infrastructure.HtmlColor.TryParse(color, out var rgb))
            return new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));

        var (r, g, b) = Infrastructure.HtmlColor.Rgb(rgb);
        return new SolidColorBrush(Windows.UI.Color.FromArgb((byte)Math.Round(opacity * 255), r, g, b));
    }

    /// <summary>字幕加粗映射到 WinUI 的 <see cref="FontWeight"/>：预览用应用自己的文字栈，开就是 700（粗）、
    /// 关就是 400（常规）。这只是屏上那条示例的近似，libass 那套字体匹配不在这里。</summary>
    private static FontWeight Bold(bool bold) => new() { Weight = bold ? (ushort)700 : (ushort)400 };

    /// <summary>
    /// 自检：改设置 → 重画这根线通不通。就地造一个假行、拿着一份假设置拨三下（同
    /// <see cref="SettingChoiceRow.Probe"/> 的做法），不碰设置文件、也不碰屏上那一页。坏法是看不见的那种：
    /// 模型换好了而屏上没跟上，或者反过来 —— 无论哪种，怎么调外观那条示例都是一个样子。
    /// </summary>
    internal static (bool Ok, string Detail) Probe()
    {
        var subtitles = new PlaybackSettings
        {
            SubtitleBold = true,
            SubtitleColor = "#AC5D5D",
            SubtitleBorderSize = "3",
            SubtitleBorderColor = "#000000",
            SubtitleShadowOffset = "1",
            SubtitleBackColor = "#123456",
            SubtitleBackOpacity = 40
        };

        var row = new SettingSubtitlePreviewRow("探针", null, subtitles);
        var drawn = row.Model;

        // 出厂那张：描边 3 换成 3.9 像素的一圈八份，阴影 1 换成 1.3 像素的一份，底板关着 —— 共九层。
        var initial = drawn.Bold && drawn.TextColor == "#AC5D5D" && !drawn.Plate
            && drawn.Layers.Count == 9
            && Math.Abs(drawn.Layers[0].X - 1.3) < 0.001 && drawn.Layers[0].Color == "#123456"
            && drawn.Layers[0].Opacity > 0.39 && drawn.Layers[0].Opacity < 0.41
            && Math.Abs(drawn.Layers[1].X - 3.9) < 0.001 && Math.Abs(drawn.Layers[1].Y) < 0.001
            && drawn.Layers[1].Color == "#000000";

        // 逐行描边/阴影盒（opaque-box）：阴影盒用底板色、描边盒用描边色，各一块、按各自透明度画 ——
        // 不再是「底板一律 100% 不透明」的旧说法。
        subtitles.SubtitleBackStyle = "opaque-box";
        row.Refresh();
        var opaque = row.Model.Layers.Count == 2
            && row.Model.Layers[0].IsBox && Math.Abs(row.Model.Layers[0].Opacity - 0.4) < 0.001
            && row.Model.Layers[0].Color == "#123456"
            && row.Model.Layers[1].IsBox && row.Model.Layers[1].Color == "#000000"
            && Math.Abs(row.Model.Layers[1].Padding - 3.9) < 0.001;

        // 描边关掉（阴影也归零后）：什么都不剩，只剩背景盒（background-box）那一块。
        subtitles.SubtitleBackStyle = "background-box";
        row.Refresh();
        var boxed = row.Model.Plate && row.Model.Layers.Count == 8
            && Math.Abs(row.Model.PlatePadding - 5.2) < 0.001
            && Math.Abs(row.Model.PlateOpacity - 0.4) < 0.001;
        subtitles.SubtitleShadowOffset = "0";
        subtitles.SubtitleBorderSize = "0";
        row.Refresh();
        var bare = row.Model.Plate && row.Model.Layers.Count == 0;

        var beforeScale = row.Model.FontSize;
        subtitles.SubtitleScalePercent = 200;
        row.Refresh();
        var scaled = Math.Abs(row.Model.FontSize - beforeScale * 2) < 0.001;

        return (initial && opaque && boxed && bare && scaled,
            $"假行：文字描边阴影={initial}、逐行盒颜色={opaque}、整体背景盒={boxed}、去描边={bare}、缩放={scaled}");
    }
}
