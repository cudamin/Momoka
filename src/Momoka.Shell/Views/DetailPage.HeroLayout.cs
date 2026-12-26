using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Emby;
using Momoka.Shell.Views;
using Windows.Foundation;

namespace Momoka.Shell.Views;

public sealed partial class DetailPage
{
    /// <summary>
    /// 宽版式使用片名栏内的文件选项，紧凑版式使用尾部播放操作之前的一份。
    /// </summary>
    private (FrameworkElement Panel, Thickness Padding, ComboBox Source, ComboBox Audio, ComboBox Subtitle) PickerSet =>
        !ViewModel.IsCompact
            ? (ColumnPickers, default, ColumnSourcePicker, ColumnAudioPicker, ColumnSubtitlePicker)
            : (PickerPanel, PickerPanel.Padding, SourcePicker, AudioPicker, SubtitlePicker);

    /// <summary>
    /// 自检：「媒体源／音频／字幕」那一行该不该有，以及有的那一次三个下拉有没有被窗口右沿切掉。
    /// <para>
    /// 该不该有：这一行讲的是「这一个文件放哪一条轨道」，所以它只摆在讲一个文件的页面上 —— 电影和单集有，剧和
    /// 季没有（判据在 <c>DetailViewModel.PickersVisibility</c>，和 媒体信息 那张表同一条理）。剧页上那三个下拉
    /// 底下什么都没有可挑：一部剧不是一个文件。收着的那一次这一句成立，而它在剧页上冒出来是这一条会红的那种坏法。
    /// </para>
    /// <para>
    /// 三个下拉的宽度是按各自最长那条轨道名撑出来的，所以「一行装得下」不是一句能算出来的话 —— 它跟这台
    /// 服务器上的轨道叫什么名字、跟窗口有多宽都有关。原来那个横排 <c>StackPanel</c> 在装不下的时候不换行也
    /// 不收窄，只是把最右边那个切在窗口右沿上：屏上是「字幕」那一格缺了一块，而报告里三条读数一条都不会响。
    /// 现在里面那一层是 <see cref="WrapRow"/>，装不下就换行，这一条读的就是「换完之后真的没人出界」。
    /// </para>
    /// <para>
    /// 比的是这一块板自己的内边距围出来的那条右沿，不是窗口的右沿 —— 板子有 18 的内边距，压着边框画到窗口
    /// 上就已经是错的。窗口宽一起报出来，因为这一条在宽窗口上永远成立：它只在窄窗口下才有话说，而读数里那句
    /// 「摆成几行」正是「这一次到底窄没窄」的证据。
    /// </para>
    /// <para>
    /// 顺带钉住第二件事：整排必须贴着那条左沿。换行的面板要是把「我占了多宽」当成摆完的尺寸交回去，框架会把
    /// 差出来的空当对半分（<see cref="WrapRow.ArrangeOverride"/> 那一段），整排就往右飘 —— 三个下拉照旧全在
    /// 界内，只有这一句会响。
    /// </para>
    /// </summary>
    internal (bool Ok, string Detail) PickerFit()
    {
        if (XamlRoot?.Content is not UIElement root) return (false, "页面还没上树");

        // 这一行说的是播放键指着的那个文件 —— 电影和单集是自己，剧页和季页是解析出来的那一集（判据在
        // DetailViewModel.PickersVisibility）。所以判的不再是「这一页是不是文件」，而是「有没有那个落点」：
        // 落点是空的（人物页，或者一部剧的集还没回来）还把这一行画出来，挑的就是另一个条目留下的轨道。
        // 屏上那一份由 PickerSet 给：集页的宽版式在片名那一栏里，别的页面和紧凑版式在尾部。
        var target = ViewModel.PlayTarget;
        var kind = EmbyItemType.ToChinese(ViewModel.ItemType);
        var (panel0, padding, source, audio, subtitle) = PickerSet;

        // 两份只该露一份 —— 都露是同一个问题在屏上问两遍（三个下拉 ×2），而 DetailViewModel 那两句判据是
        // 同一句 Pickable 的两半，这里钉的就是那两半真的对上了（都收着是另一回事：那一条没有可挑的）。
        var doubled = PickerPanel.Visibility == Visibility.Visible
            && ColumnPickers.Visibility == Visibility.Visible;

        if (panel0.Visibility != Visibility.Visible)
        {
            if (doubled) return (false, $"{kind}页，两份文件选项都露着");
            return (true, target is null ? $"{kind}页没有播放落点，那一行收着" : $"{kind}页，没什么可挑的，那一行收着");
        }

        if (doubled) return (false, $"{kind}页，两份文件选项都露着");
        if (target is null) return (false, $"{kind}页没有播放落点，可文件选项那一行画出来了");

        var panel = panel0.TransformToVisual(root)
            .TransformBounds(new Rect(0, 0, panel0.ActualWidth, panel0.ActualHeight));
        var window = XamlRoot.Size;
        var edge = panel.Right - padding.Right;
        // 商店版式把音频与字幕并排放在 TrackRowPanel 内（2026-11-16 用户令「不要省略，直接压在背景图上」），
        // 长轨道名允许越过片名栏落到背景图上。这一档的右界是窗口，不是片名栏；越出窗口仍然红。
        if (ViewModel.StoreMode && !ViewModel.IsCompact) edge = window.Width - padding.Right;

        var read = new List<string>();
        var rows = new List<double>();
        var lefts = new List<double>();
        var ok = true;

        foreach (var (name, picker) in new[]
        {
            ("媒体源", source),
            ("音频", audio),
            ("字幕", subtitle)
        })
        {
            if (picker.Visibility != Visibility.Visible) continue;

            // 集页把显隐绑在带标签的父行；隐藏行里的控件仍是 Visible，不能拿它的零尺寸作读数。
            var row = !ViewModel.IsCompact ? (FrameworkElement)picker.Parent : picker;
            if (row.Visibility != Visibility.Visible) continue;

            var box = picker.TransformToVisual(root)
                .TransformBounds(new Rect(0, 0, picker.ActualWidth, picker.ActualHeight));
            var fits = box.Width > 0 && box.Height > 0
                && box.Left >= panel.Left + padding.Left - 0.5 && box.Right <= edge + 0.5;
            ok &= fits;

            if (!rows.Any(top => Math.Abs(top - box.Top) < 1.5)) rows.Add(box.Top);
            lefts.Add(row.TransformToVisual(root).TransformPoint(new Point()).X);
            read.Add($"{name} {box.Left:0}–{box.Right:0}{(fits ? "" : "（出界）")}");
        }

        // 商店宽版的单音轨用文字占住左列，字幕跟在它右边；隐藏的音频选择框没有读数，
        // 但实际可见的文字行仍是这一排的左沿。只纳入已排出尺寸的行，不能借隐藏/空行洗掉偏移。
        if (ViewModel.StoreMode && !ViewModel.IsCompact
            && audio.Visibility != Visibility.Visible
            && AudioPickerRow.Visibility == Visibility.Visible
            && ColumnAudioText.Visibility == Visibility.Visible
            && AudioPickerRow.ActualWidth > 0 && AudioPickerRow.ActualHeight > 0
            && ColumnAudioText.ActualWidth > 0 && ColumnAudioText.ActualHeight > 0)
            lefts.Add(AudioPickerRow.TransformToVisual(root).TransformPoint(new Point()).X);

        if (read.Count == 0) return (true, "三个下拉这一次都没露面");

        // 每一行都从这一块板的内容左沿起排，所以最靠左那个必须正好贴着它。这一句钉的是另一种坏法：面板摆完之后
        // 要是交回「我占了多宽」而不是「给我的这一格多宽」，框架就把差出来的那点空当对半分到两边（Stretch 算对齐
        // 偏移时和 Center 同一支），整排往右挪 —— 挪多少还跟着轨道名的长短变。屏上是它比上下两段都缩进一块，
        // 而三个下拉全在界内、换行也对，只看上面那三条读数一个都不会响。
        var contentLeft = panel.Left + padding.Left;
        var drift = Math.Abs(lefts.Min() - contentLeft);
        ok &= drift < 1.5;

        return (ok, $"{string.Join("、", read)}，可用 {contentLeft:0}–{edge:0}"
            + $"（窗口宽 {window.Width:0}），摆成 {rows.Count} 行"
            + $"，在{(!ViewModel.IsCompact ? "片名那一栏" : "尾部")}"
            + (drift < 1.5 ? "，整排贴着左边" : $"，整排偏离左沿 {drift:0}"));
    }

    /// <summary>那一栏各行的常态竖距 —— 与 <c>HeroStack</c> 的 XAML、<c>PlaceStoreComponents</c> 共用同一个数。</summary>
    private const double HeroStackSpacing = 10;

    /// <summary>商店档那一栏的竖距比常态紧一档（操作键全排在日期行下面，这一栏只剩片名、读数与那一块）。</summary>
    private const double StoreHeroStackSpacing = 6;

    /// <summary>
    /// 片名为首的右栏从封面上沿按常态竖距排列，不用封面的剩余高度撑开行距。
    /// <para>
    /// 2026-11-15 用户撤回「均匀撑开各行」并要求「不要均摊间距，向上收紧」：字幕与操作键之间只留常态
    /// <see cref="HeroStackSpacing"/>，内容少也不放大，不再把操作键推到封面下沿。
    /// </para>
    /// <para>
    /// 保留 <c>HeroStack.MinHeight</c>，只让空白留在整组内容下方，剧情仍从封面下沿之后起排。商店档保留
    /// <see cref="StoreHeroStackSpacing"/>，纸面档和紧凑版式也维持原有常态竖距。
    /// </para>
    /// Gallery Samples/Grid/GridPage.xaml 与 Styles/ItemTemplates.xaml，v2.9.3 / 14a4a1a2：原生常态间距与上对齐组合。
    /// </summary>
    private void LayoutHeroColumn()
    {
        // 商店档那一栏是另一套竖距（6），这里只回写「这一档的常态」，不是无条件写 10。
        var spacing = ViewModel.StoreMode ? StoreHeroStackSpacing : HeroStackSpacing;

        if (Math.Abs(HeroStack.Spacing - spacing) > 0.5) HeroStack.Spacing = spacing;

        // 旧版曾把富余堆成操作块的上边距；恢复小间距时也不能留下那块空洞。
        var margin = ColumnActions.Margin;
        if (margin.Left != 0 || margin.Top != 0 || margin.Bottom != 0 || margin.Right != 0)
            ColumnActions.Margin = default;
    }
}
