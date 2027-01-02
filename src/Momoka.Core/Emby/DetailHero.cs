using Momoka.Theming;

namespace Momoka.Emby;

/// <summary>
/// 详情页与订阅详情共用的尺寸与可见性规则。头部依照内容实高，正文补齐剩余视口。
/// 剧照与预告使用相同的宽屏视口，窄窗的剧照还要覆盖晚到的详情内容。
/// </summary>
public static class DetailHero
{
    /// <summary>
    /// 商店详情从单列换成宽版式的断点：页面宽到这个数就不再走「整幅背景 + 亚克力 + 内容一列」的窄档，
    /// 改成顶部右侧留出剧照／预告视口，内容列排在左边。
    /// <para>
    /// 原先是 1100。2026-11-14 用户在一张 1338 宽的窗口实拍上报「才这个窗口大小你就切窄窗模式了？右边还留着
    /// 一大片空位」——那扇窗的内容区只有 1072，差 28 就掉进窄档，右侧空出一整块。取 1024 之后，常见窗口
    /// （1280 级及更宽）都留在宽版式；窄档只在真正放不下右侧视口时才出现。
    /// </para>
    /// <para>
    /// 2026-12-21 用户令「降低窄窗模式的触发阈值，使界面需要缩得更窄才会进入窄窗模式（即更晚、更难触发窄窗
    /// 布局）」：取 1024 × 90% = 921.6（同日先取 80% 后按用户「你数值调的过大了」收到 90%），与 2026-11-08
    /// 用户令「窄窗口的触发阈值调更窄一些，改为当前数值的百分之八十」同一取法（同 <see cref="CompactFloor"/>），
    /// 留小数不取整。页宽到 921.6 仍是宽版式，窄过它才切整幅背景 + 亚克力的窄窗；1024 及更宽的表现不变，
    /// 原来 922～1023 会误进窄档的那一段现在继续按宽版式排。
    /// </para>
    /// <para>
    /// 同一档起两侧留白也换成 96（见 <see cref="StorePageInset"/>）：宽版式的内容列因此比窄档的 56 再往右
    /// 让一截，正是用户那句「触发时往右移一点点」；2026-11-15 起三档一起加宽，让开侧栏和窗口边。
    /// </para>
    /// </summary>
    public const double StoreWideFloor = 921.6;

    /// <summary>
    /// 商店剧照／预告视口与内容右沿之间留的那道空隙（2026-11-15 用户令「收窄窗口时候自动向右上角缩小，
    /// 最右边要留一点空隙」）。视口靠右站，但不贴着滚动条；窗口越窄它越往右上角收。
    /// </summary>
    public const double StorePreviewGap = 16;

    /// <summary>
    /// 预告片那排控制键在画面里的内缩：2026-11-18 用户令「放预告片的时候下面会出现大片空位，请修复」，
    /// 那一排从画面下沿外侧挪进画框；同日用户又令「移到右下」，现在挂在画框的右下角，
    /// 与下沿、右沿各留这么多。
    /// <para>
    /// 从前它在画面下沿再往下 32（<c>StoreTrailerControlsRoom = 72</c>），尾部要替它让出那 72，
    /// 卡片于是被推下去一块、播放前后还会跳一下。
    /// </para>
    /// </summary>
    public const double StoreTrailerControlsInset = 12;

    /// <summary>
    /// 那排控制键还没排过一遍时的兜底高：按钮 40（见两页 XAML 的 <c>AppBarButton</c> 样式）再加一点余量，取 48。
    /// <para>
    /// 只用在一支预告刚铺上、控件还没量到的那一帧；<c>SizeChanged</c> 量到真高后重摆。
    /// 兜底故意取大不取小：那一帧里那排键宁可离下沿远一点，也不会探出画面下沿。
    /// </para>
    /// </summary>
    public const double StoreTrailerControlsRowHeight = 48;

    /// <summary>控制排与视频同格，但格子还包含正文。按画框下沿定位，不能按整格底部对齐。</summary>
    public static (double Top, double Right) StoreTrailerControlsOffset(double videoHeight, double measuredHeight, double rightMargin)
    {
        var row = measuredHeight > 0 ? measuredHeight : StoreTrailerControlsRowHeight;
        return (Math.Max(0, videoHeight - row - StoreTrailerControlsInset), rightMargin + StoreTrailerControlsInset);
    }

    /// <summary>
    /// 商店模式头图尾部至少要补多高，下方卡片才不会压在剧照／预告上。
    /// <para>
    /// 剧照盒在宽版式里跟窗口宽走、并不跟头图内容走；头图内容（封面、片名、简介、版本框和那排键）比它矮时，
    /// 正文卡片会从画面中间开始，把画面下沿盖掉。这里把差额交给尾部（那一档是透明的），卡片就排在画面
    /// 与右沿空隙下面。内容已经高过画面时返回 0，一个像素都不多占。
    /// </para>
    /// <para>
    /// 2026-11-18 起不再有「预告控制排」那一档：控制键挪进了画框（见 <see cref="StoreTrailerControlsInset"/>），
    /// 卡片的位置跟这支预告有没有开播无关，播放前后不再上下跳。
    /// </para>
    /// </summary>
    /// <param name="pictureHeight">剧照盒这一次的高（<see cref="StoreBackdropHeight"/>）。</param>
    /// <param name="heroHeight">头图这一格已经占掉的高。</param>
    /// <param name="gap">画面与下方卡片之间的空隙（<see cref="StorePreviewGap"/>）。</param>
    public static double StoreTailHeight(double pictureHeight, double heroHeight, double gap)
    {
        if (!double.IsFinite(pictureHeight) || pictureHeight <= 0) return 0;

        var hero = double.IsFinite(heroHeight) ? Math.Max(0, heroHeight) : 0;
        var room = double.IsFinite(gap) ? Math.Max(0, gap) : 0;
        return Math.Max(0, Math.Round(pictureHeight + room - hero));
    }

    /// <summary>
    /// 商店内容两侧留白；超宽页面由视图的居中最大宽度继续留出外侧空间。
    /// <para>
    /// 2026-11-15 用户令「加宽组件和侧边栏／窗口边缘之间的间距」：三档一起加宽（64→96、40→56、24→32），
    /// 内容列与封面不再贴着侧栏和窗口边。宽版式那一档仍从 <see cref="StoreWideFloor"/> 起。
    /// </para>
    /// </summary>
    public static double StorePageInset(double width) => width >= StoreWideFloor ? 96 : width >= 600 ? 56 : 32;

    /// <summary>
    /// 详情页整列内容（头部与正文卡片）与窗口左右边缘的间距 —— 2026-11-17 用户令「2k屏下（其他分辨率你
    /// 看着调吧），订阅详情页的卡片和媒体详情页的卡片：窗口宽度大于 1500 时卡片和窗口的间距自动切换为 170，
    /// 窗口大于 2250 时拉宽窗口不直接切换间距，而是跟随窗口大小调整」。
    /// <para>
    /// 2026-11-18 用户补「窗口最宽时卡片和侧边栏的间距为 300」：2250 到 2560（2K 屏最大化）之间线性放大
    /// 170 → 300，2560 及以上保持 300，不再无限变宽。宽度按<em>整扇窗口</em>（含左侧栏）算 —— 侧栏拖宽只
    /// 收窄内容列，不改变「窗口最宽」这一刻的判定。
    /// </para>
    /// <para>
    /// 1500 及以下交 0，表示沿用各档原有留白（商店 96、沉浸／纸面 18、集页板 38）；刚过 1500 到 2250 之间
    /// 固定 170。返回的是<em>卡片外沿</em>到窗口左右边（左侧即侧边栏右沿）的目标距离，两页的头部、尾部与
    /// 卡片共用这一份。
    /// </para>
    /// </summary>
    /// <param name="windowWidth">整扇窗口的宽（含左侧栏，<c>XamlRoot.Size.Width</c>）。</param>
    public static double CardWindowGap(double windowWidth)
    {
        if (!(windowWidth > CardWindowGapFrom) || !double.IsFinite(windowWidth)) return 0;
        if (windowWidth <= CardWindowGapScaleFrom) return CardWindowGapValue;
        if (windowWidth >= CardWindowGapWidest) return CardWindowGapMax;
        var share = (windowWidth - CardWindowGapScaleFrom)
            / (CardWindowGapWidest - CardWindowGapScaleFrom);
        return CardWindowGapValue + ((CardWindowGapMax - CardWindowGapValue) * share);
    }

    /// <summary>
    /// 在现有页边留白之外还要再向左右各收窄多少 —— 目标间距（<see cref="CardWindowGap"/>）减掉卡片原本
    /// 离内容列边缘的距离。1500 及以下、或原有留白已经大过目标时交 0，版面一个像素不动。
    /// </summary>
    /// <param name="windowWidth">同 <see cref="CardWindowGap"/>。</param>
    /// <param name="cardEdgeInset">卡片外沿原本离内容列边缘的距离。</param>
    public static double CardWindowGutter(double windowWidth, double cardEdgeInset)
    {
        var gap = CardWindowGap(windowWidth);
        return gap <= 0 ? 0 : Math.Max(0, gap - Math.Max(0, cardEdgeInset));
    }

    /// <summary>间距从这一档窗口宽之后启用（1500 本身仍沿用原有留白）。</summary>
    public const double CardWindowGapFrom = 1500;

    /// <summary>1500～2250 之间卡片与窗口边的间距。</summary>
    public const double CardWindowGapValue = 170;

    /// <summary>超过这一档窗口宽之后，间距从 170 开始向 <see cref="CardWindowGapMax"/> 放大。</summary>
    public const double CardWindowGapScaleFrom = 2250;

    /// <summary>2K 屏最大化时整扇窗口的宽（工作区 2560）；到这一档间距正好是 <see cref="CardWindowGapMax"/>。</summary>
    public const double CardWindowGapWidest = 2560;

    /// <summary>窗口最宽时卡片与侧边栏／窗口边的间距；再宽也保持这一档。</summary>
    public const double CardWindowGapMax = 300;

    /// <summary>
    /// 商店模式下详情页整列内容（头部、尾部与正文卡片）的宽度上限 —— 2026-11-24 用户令「媒体详情页和订阅详情页
    /// 的卡片最大宽度，要和主页轮播图的最大宽度一致」：主页轮播在 1860 停住（<c>HomePage.StoreContentMaxWidth</c>
    /// 直接读这一档），媒体详情页与订阅详情页的卡片也停在这里，超出的宽度两侧平分、整列在页里居中 ——
    /// 两处卡片的左右外沿因此与轮播同一条线。
    /// <para>
    /// 只在自然宽超过这一档时生效：页宽减两侧目标间距（<see cref="CardWindowGap"/>）还不到 1860 的窗口，
    /// 卡片宽度与 170／300 的间距一个像素都不动。
    /// </para>
    /// </summary>
    public const double StoreCardMaxWidth = 1860;

    /// <summary>
    /// 卡片封顶之后两侧各自还要再收多少 —— 0 表示还没到 <see cref="StoreCardMaxWidth"/>、版面不动；
    /// 超过时给出「自然宽减上限」的一半，两页把它叠在 <c>ContentGutterWidth</c> 上，头、尾、纸面、
    /// 片名栏与卡片一起收，列内对齐不变。
    /// <para>
    /// 自然宽 = 页宽 − 2 ×（卡片原本离页边的留白 + <see cref="CardWindowGutter"/> 那一份）。加完这一笔之后的
    /// 卡片外沿可能比 <see cref="CardWindowGap"/> 的 170／300 离页边更远，那是封顶档的正常形态：宽度上限优先。
    /// 「还没量」（页宽 0 或坏数）交 0，第一帧按未封顶的版面排，量到之后再来。
    /// </para>
    /// </summary>
    /// <param name="pageWidth">这一页看得见的那一段有多宽（内容区，不含侧栏）。</param>
    /// <param name="cardEdgeInset">同 <see cref="CardWindowGutter"/>：卡片原本离内容列边缘的距离。</param>
    /// <param name="windowWidth">同 <see cref="CardWindowGap"/>：整扇窗口的宽（含侧栏）。</param>
    public static double StoreCardCapGutter(double pageWidth, double cardEdgeInset, double windowWidth)
    {
        // 三个数任一没量到（0／NaN／∞）都不封顶：第一帧按未封顶的旧版面排，量到之后再来。
        if (!(pageWidth > 0) || !double.IsFinite(pageWidth)) return 0;
        if (!(windowWidth > 0) || !double.IsFinite(windowWidth)) return 0;
        if (!double.IsFinite(cardEdgeInset)) return 0;

        var natural = pageWidth - (2 * (Math.Max(0, cardEdgeInset) + CardWindowGutter(windowWidth, cardEdgeInset)));
        return Math.Max(0, (natural - StoreCardMaxWidth) / 2);
    }

    /// <summary>
    /// 商店档左栏里封面那一栏至少占多宽 —— 四颗 44 的命中格共 176，加两侧一点余量就是 180
    /// （同 <c>DetailPage.StoreCoverColumnWidth</c>）。
    /// </summary>
    public const double StoreCoverColumn = 180;

    /// <summary>
    /// 商店档封面还没有实测高、或者这一档没有主播放键时的兜底盒：180×270，和其余详情页的封面同形、小一号。
    /// </summary>
    public const double StoreStillWidth = 180;

    /// <inheritdoc cref="StoreStillWidth"/>
    public const double StoreStillHeight = 270;

    /// <summary>
    /// 商店档封面放大之后最宽到多少 —— 其余详情页那一档封面的 260。比这更宽的图按宽收住，
    /// 不会被「徽标到播放键下沿」那一段高拉成一条通栏。
    /// </summary>
    public const double StoreStillMaxWidth = 260;

    /// <summary>
    /// 商店档片名栏（封面右边那一栏）的保底宽度。
    /// <para>
    /// 2026-11-16 用户令「位置不够时不要裁切，直接压在背景图上」：宽版式给右侧剧照让位之后，片名栏在
    /// 刚过 1024 断点的那一段窗口上只剩一百来像素（1024 时几乎为零）—— 片名折行、片名头上那枚徽标跟着缩小、
    /// 三颗图标和主播放键在栏的右沿被切掉。撑到 300 之后，徽标按 280×56 的上限整枚画得下，播放键那句
    /// 「继续播放 1:05:33」也放得下；多出来的那一截压在右侧剧照上 —— 画面是装饰，字和键不该为它让到读不清。
    /// </para>
    /// <para>
    /// 2026-12-07 用户令「加大片名压在背景图上的面积，让片名更不容易被省略」：300 在 1240 上只放得下
    /// 五六个汉字（屏上是「我们不可能…」），而右边还压着一大片没被用到的画面。抬到 420 之后同一档能
    /// 放下九个汉字（「我们不可能成为恋人…」），多出来的一截仍压在剧照上；窗口越宽这一档越早退场
    /// （1600 起正文列自己就宽过 420，一个像素都不多让）。
    /// </para>
    /// </summary>
    public const double StoreTextFloor = 420;

    /// <summary>
    /// 展开的侧栏可把详情区挤到 320。按封面上限和带时间的播放键预留宽度判断，
    /// 不读异步到达的位图或折行后的实测高度，避免在临界宽度反复换行。
    /// </summary>
    public static bool StackStoreHeader(double pageWidth, double columnSpacing) =>
        pageWidth > 0 && pageWidth - 2 * StorePageInset(pageWidth) < StoreStillMaxWidth + 2 * columnSpacing + 180;

    /// <summary>
    /// 商店档片名栏这一次的宽。<paramref name="contentWidth"/> 是让位给右侧剧照之后剩下的内容宽
    /// （<c>DetailViewModel.StoreContentWidth</c>），减掉封面与栏距就是原本留给字的那一截；它比
    /// <see cref="StoreTextFloor"/> 还窄时撑到保底宽度，上限是整幅内容宽 —— 窗口窄到连保底都放不下时
    /// 只收到页边，不顶出页面。
    /// <para>
    /// 上限减的是<em>两道</em>栏距：头图那一行有三栏（封面、字、右上角艺术图），商店档第三栏虽然收起，
    /// <c>Grid.ColumnSpacing</c> 仍在它前面留一格 —— 只减一道的话片名栏实际比保底窄 22，
    /// 2026-12-07 的 420 保底在 1240 上量出来只有 398。
    /// </para>
    /// </summary>
    /// <param name="pageWidth">这一页这一次的宽（<c>DetailViewModel.PageWidth</c>）。</param>
    /// <param name="contentWidth">让位给右侧剧照之后剩下的内容宽。</param>
    /// <param name="stillWidth">封面这一次画多宽；商店档按 180×270 的盒子收窄。</param>
    /// <param name="columnSpacing">封面与片名栏之间那一格（<c>DetailViewModel.ColumnSpacing</c>）。</param>
    public static double StoreTextColumn(double pageWidth, double contentWidth, double stillWidth, double columnSpacing)
    {
        if (StackStoreHeader(pageWidth, columnSpacing)) return Math.Max(0, pageWidth - 2 * StorePageInset(pageWidth));
        var cover = Math.Max(StoreCoverColumn, stillWidth);
        var full = Math.Max(0, pageWidth - (2 * StorePageInset(pageWidth)) - cover - (2 * columnSpacing));
        return Math.Min(Math.Max(contentWidth - cover - columnSpacing, StoreTextFloor), full);
    }

    /// <summary>
    /// 商店档头图那一行（封面 + 片名栏）这一次占多宽 —— 片名栏撑到保底宽度时这一行跟着往右长，
    /// 多出来的那一截压在右侧剧照上；上限是整幅内容宽（页宽减两侧留白）。
    /// <para>
    /// 两道路距都要算进去：第三栏（右上角艺术图）在商店档收起，但它在 <c>Grid.ColumnSpacing</c> 里
    /// 仍然占着一格；只算一道的话片名栏拿到的是「保底减 22」，这一行也跟着短一截。
    /// </para>
    /// </summary>
    /// <param name="pageWidth">同 <see cref="StoreTextColumn"/>。</param>
    /// <param name="contentWidth">同 <see cref="StoreTextColumn"/>。</param>
    /// <param name="stillWidth">同 <see cref="StoreTextColumn"/>。</param>
    /// <param name="columnSpacing">同 <see cref="StoreTextColumn"/>。</param>
    public static double StoreHeroColumn(double pageWidth, double contentWidth, double stillWidth, double columnSpacing)
    {
        var cover = Math.Max(StoreCoverColumn, stillWidth);
        var full = Math.Max(0, pageWidth - (2 * StorePageInset(pageWidth)));
        var room = cover + (2 * columnSpacing) + StoreTextColumn(pageWidth, contentWidth, stillWidth, columnSpacing);
        return Math.Min(full, Math.Max(contentWidth, room));
    }

    /// <summary>
    /// 商店详情头部内容离内容区上沿的空白。2026-11-15 用户令「增加详情页/订阅详情页上方的空位」
    /// （参考微软商店条目页：标题栏下先空一段，封面、片名和按钮才起排）。
    /// <para>
    /// 电影／剧／季／集详情页（<c>DetailViewModel.HeroInset</c> 的商店档）与 MoviePilot
    /// 订阅详情页（<c>MoviePilotMediaViewModel.HeaderPadding</c> 的简洁档）读同一个数，两页顶线一致。
    /// 沉浸档不读它：那一档压着铺满的背景图排，收进去反而把片名推离画面。
    /// </para>
    /// <para>
    /// 窄档（亚克力那一档）不直接读这个常量，读 <see cref="StoreHeroInsetTop"/>：那里上留白收成与
    /// 左右留白同值；本常量是宽版式的那一道空位。
    /// </para>
    /// </summary>
    public const double StoreHeroTop = 72;

    /// <summary>
    /// 商店详情头部内容这一次的上留白。2026-11-17 用户令「窄窗口出现亚克力背景时候组件整体向上移
    /// 一点，左边跟上面的间距要一致」：窄档（<see cref="StoreWideFloor"/> 以下，顶部铺满剧照并由
    /// 页面内亚克力压住）里封面、片名那一叠与左沿、上沿的距离相同，上留白因此跟着
    /// <see cref="StorePageInset"/> 走；宽版式仍是 <see cref="StoreHeroTop"/> 那一道空位 ——
    /// 那一档右侧要给剧照／预告视口让位，顶线不跟左沿挂钩。
    /// <para>
    /// 判据与亚克力本身同一档：<c>StoreBackdropAcrylic</c> 只在页宽窄过 <see cref="StoreWideFloor"/>
    /// 时出现，两句话说的是同一段窗口。页宽还没量到（0／NaN）时按宽版式给，和亚克力不画对上。
    /// </para>
    /// </summary>
    /// <param name="width">这一页这一次的宽（<c>DetailViewModel.PageWidth</c>）。</param>
    public static double StoreHeroInsetTop(double width) =>
        width is > 0 and < StoreWideFloor ? StorePageInset(width) : StoreHeroTop;

    /// <summary>窄商店窗口将静态背景铺在顶部内容后，由页面内亚克力遮住。</summary>
    public static double StoreBackdropWidth(double width) => width is > 0 and < StoreWideFloor
        ? width : TrailerPreview.BackgroundWidth(width);

    public static double StoreBackdropHeight(double width, double heroHeight) => width is > 0 and < StoreWideFloor
        ? Math.Max(420, double.IsFinite(heroHeight) ? heroHeight : 0) : TrailerPreview.BackgroundHeight(width);

    /// <summary>
    /// 商店背景图底部边缘渐变带的起点（占整张图高的比例）：图高 90% 起剧照与环境底都已淡到半透明以下，
    /// 底部 10% 就是那道边缘渐变带。
    /// <para>
    /// 2026-12-21 用户令「提高商店模式剧情说明向右延申的阈值，允许该说明文字向右延伸并覆盖在背景图下方的
    /// 边缘渐变区域上」：触发线从原来的图底（图高 100%）上移到图高 90% 处（同日先取 80% 后按用户「你数值
    /// 调的过大了」收到 90%）—— 首行中线一进入底部 10% 的边缘渐变带就放宽到正文行长，文字可以提前向右
    /// 压在已经淡出的渐变上；仍在图高 90% 以上、压着清晰画面时保持原来的 520 窄宽。1088 宽（图底约 375）
    /// 时首行约 360 起排（中线 372），进入底部 10% 渐隐带后向右延展；1240 宽图底约 428、触发线 385.2，
    /// 首行中线 372 仍压在图高约 87% 的清晰画面里，保持 520。
    /// </para>
    /// </summary>
    public const double OverviewBackdropFadeFrom = 0.9;

    /// <summary>
    /// 剧照底部边缘已渐隐：首行中线进入底部渐变带（<see cref="OverviewBackdropFadeFrom"/>）就可以利用右侧空间。
    /// 尚未排版或无图时保留原宽。
    /// </summary>
    internal static bool OverviewBelowBackdrop(double top, double lineHeight, double pictureBottom) =>
        top > 0 && lineHeight > 0 && pictureBottom > 0
        && top + lineHeight / 2 >= pictureBottom * OverviewBackdropFadeFrom;

    /// <summary>
    /// 商店宽版式右上角这一次摆不摆剧照（2026-11-17 用户令「商店模式新增去掉背景图、渐变，右上角改为显示
    /// 艺术图的功能。做个选择框，选择背景图/预告 或者 艺术图」）。
    /// <para>
    /// 默认那一档铺剧照；选了艺术图之后整块让开 —— 剧照、环境色、渐变和预告片都跟着这一句收起，右上角改由
    /// <see cref="StoreCornerArtShown"/> 那一张占着。背景图有没有是另一句（调用方传 <c>HeroImage</c> 在不在）。
    /// </para>
    /// </summary>
    /// <param name="store">这一页是不是商店模式。</param>
    /// <param name="artwork">设置里选的是不是「艺术图」。</param>
    /// <param name="backdrop">这条目有没有那张剧照。</param>
    public static bool StoreBackdropShown(bool store, bool artwork, bool backdrop) =>
        store && !artwork && backdrop;

    /// <summary>
    /// 商店宽版式右上角的艺术图摆不摆（同上的用户令）：选了艺术图、窗口还在宽版式、而且这一条目的艺术图
    /// （<see cref="ItemArtwork.Corner"/>，集页可能借剧集那一层）已经解出来了。
    /// <para>
    /// 窄窗不在里头：那一档本来就没有右上角这一格，两种选择在那一档都是没有装饰背景的光板，和用户确认的
    /// 「只在宽版式显示」一致。季页没有艺术图可画 —— 取图那一头不为季问它，这一句自然也是否。
    /// </para>
    /// </summary>
    /// <param name="store">这一页是不是商店模式。</param>
    /// <param name="artwork">设置里选的是不是「艺术图」。</param>
    /// <param name="wide">窗口是否还在宽版式（<see cref="StoreWideFloor"/> 及以上）。</param>
    /// <param name="art">这一条目的艺术图解出来没有。</param>
    public static bool StoreCornerArtShown(bool store, bool artwork, bool wide, bool art) =>
        store && artwork && wide && art;

    /// <summary>
    /// 商店宽版式右侧剧照／预告视口与<em>窗口右边缘</em>之间的空隙 —— 2026-11-17 用户令「加大背景图和
    /// 右边窗口边缘之间的间距，跟随窗口不断变宽」，随后「全屏应再向左移动 200」「全屏挡再加 50」「再加 25」；
    /// 2026-11-24 再令「背景图与边框的最大间距增加150（最大化时／窗口宽度占满屏幕两边时候与窗口右侧的间距
    /// 增加150，2k屏幕下）」；2026-12-24 又令中等窗口不要始终贴靠窗口右侧、随窗口宽度增加平滑向右靠拢，
    /// 同时最大化时位置不变、各窗口尺寸过渡无跳变。
    /// <para>
    /// 窄档（<see cref="StoreWideFloor"/> 以下或非法输入）保持 16。宽版式从断点的 32.256（斜率 3.5%）到
    /// <see cref="StorePreviewEdgeGapConverge"/>（2240，对应 290.9 与旧坡道斜率）用三次 Hermite 基底保证两端
    /// 一阶连续（顺带消除旧曲线在 1920 处的斜率折角），中段再叠一个两端零斜率的 smoothstep 单峰抬升，
    /// 在 <see cref="StorePreviewEdgeGapMediumPeak"/>（1740）附近比基底多让出
    /// <see cref="StorePreviewEdgeGapMediumExtra"/>（120）：视口因此在中等宽度离开右窗框、向左内容靠拢，
    /// 并随窗宽一路单调向右推进到最大化锚点，右隙本身仍随窗宽单调加大。
    /// </para>
    /// <para>
    /// 页宽达到 <see cref="StorePreviewEdgeGapConverge"/> 后直接走 <see cref="StorePreviewBaseEdgeGap"/>，
    /// 与旧公式逐像素一致（覆盖 2K 最大化紧凑侧栏 2504、展开侧栏 2304、无侧栏 2560 及 3840 后 545 封顶）。
    /// 视口自身尺寸仍走 <see cref="StoreBackdropWidth"/>，预告视口、控制键边距与淡墨几何共用本右隙同步联动。
    /// </para>
    /// </summary>
    /// <param name="windowWidth">这一页看得见的宽（窗口内容区，<c>Body.ActualWidth</c>）。</param>
    public static double StorePreviewEdgeGap(double windowWidth)
    {
        if (!(windowWidth > 0) || !double.IsFinite(windowWidth)) return StorePreviewGap;
        if (windowWidth < StoreWideFloor) return StorePreviewGap;
        if (windowWidth >= StorePreviewEdgeGapConverge) return StorePreviewBaseEdgeGap(windowWidth);

        var span = StorePreviewEdgeGapConverge - StoreWideFloor;
        var endGap = StorePreviewBaseEdgeGap(StorePreviewEdgeGapConverge);
        var endSlope = StorePreviewEdgeGapShare
            + (StorePreviewEdgeGapRampExtra / (StorePreviewEdgeGapRampTo - StorePreviewEdgeGapRampFrom));
        var t = (windowWidth - StoreWideFloor) / span;
        var t2 = t * t;
        var t3 = t2 * t;
        var hermite = ((2 * t3 - (3 * t2)) + 1) * (StoreWideFloor * StorePreviewEdgeGapShare)
            + ((t3 - (2 * t2) + t) * span * StorePreviewEdgeGapShare)
            + (((-2 * t3) + (3 * t2)) * endGap)
            + ((t3 - t2) * span * endSlope);
        var bump = windowWidth <= StorePreviewEdgeGapMediumPeak
            ? SmoothStep((windowWidth - StoreWideFloor) / (StorePreviewEdgeGapMediumPeak - StoreWideFloor))
            : 1 - SmoothStep((windowWidth - StorePreviewEdgeGapMediumPeak) / (StorePreviewEdgeGapConverge - StorePreviewEdgeGapMediumPeak));
        return hermite + (StorePreviewEdgeGapMediumExtra * bump);
    }

    /// <summary>2026-11-24 定下的原最大化右隙曲线（3.5% 比例 + 1920→2560 坡道、545 封顶），2240 起原样沿用。</summary>
    private static double StorePreviewBaseEdgeGap(double windowWidth)
    {
        var ramp = Math.Clamp(
            (windowWidth - StorePreviewEdgeGapRampFrom) / (StorePreviewEdgeGapRampTo - StorePreviewEdgeGapRampFrom),
            0, 1) * StorePreviewEdgeGapRampExtra;
        return Math.Min(StorePreviewEdgeGapLimit, (windowWidth * StorePreviewEdgeGapShare) + ramp);
    }

    /// <summary>端点取值与一阶导数都平滑衔接的 smoothstep（入参已由两端区间限制在 0..1）。</summary>
    private static double SmoothStep(double t) => t * t * (3 - (2 * t));

    /// <inheritdoc cref="StorePreviewEdgeGap"/>
    public const double StorePreviewEdgeGapShare = 0.035;

    /// <summary>全屏那一段额外让出的起点、终点与量（2026-11-17 用户令「全屏应再向左移动 200」）。</summary>
    public const double StorePreviewEdgeGapRampFrom = 1920;

    /// <inheritdoc cref="StorePreviewEdgeGapRampFrom"/>
    public const double StorePreviewEdgeGapRampTo = 2560;

    /// <inheritdoc cref="StorePreviewEdgeGapRampFrom"/>
    public const double StorePreviewEdgeGapRampExtra = 425;

    /// <inheritdoc cref="StorePreviewEdgeGap"/>
    public const double StorePreviewEdgeGapLimit = 545;

    /// <summary>宽版式右隙回到原最大化曲线的收敛页宽；高于它的 2K 最大化（紧凑侧栏 2504、展开侧栏 2304）位置不变。</summary>
    public const double StorePreviewEdgeGapConverge = 2240;

    /// <summary>中宽段额外抬升的单峰顶点页宽（视口离右沿最远、最靠向左侧内容的甜点区）。</summary>
    public const double StorePreviewEdgeGapMediumPeak = 1740;

    /// <inheritdoc cref="StorePreviewEdgeGapMediumPeak"/>
    public const double StorePreviewEdgeGapMediumExtra = 120;

    /// <summary>
    /// 商店视口这回的右边距（<c>Margin.Right</c>，相对内容列的右沿）。内容列 2026-11-17 起铺满窗口，
    /// 窗口比它宽时两侧各让出的 bleed 只是保留的兜底（居中列仍走这一支）；视口右沿要离<em>窗口</em>右边
    /// <see cref="StorePreviewEdgeGap"/>，所以这里要把右边那一段减掉 —— 窗口不超过内容列时就是那道空隙本身。
    /// </summary>
    /// <param name="windowWidth">这一页看得见的宽（<c>DetailViewModel.WindowWidth</c>）。</param>
    /// <param name="contentWidth">居中内容列的宽（<c>DetailViewModel.PageWidth</c>）。</param>
    public static double StorePreviewRightMargin(double windowWidth, double contentWidth)
    {
        var gap = StorePreviewEdgeGap(windowWidth);
        return windowWidth > 0 && contentWidth > 0 && windowWidth > contentWidth
            ? gap - ((windowWidth - contentWidth) / 2)
            : gap;
    }

    /// <summary>单集预览前，尾部间距和上下内边距随可用宽度一起缩小。</summary>
    public const double TailGapRoom = 12;

    /// <inheritdoc cref="TailGapRoom"/>
    public const double TailGapTight = 6;

    /// <summary>
    /// 尾部件板自己的上下内边距：常态 24、最紧 8。8 就是紧凑版式与沉浸档已经用过的那一档（2026-10-13
    /// 「窄窗口下这些组件上下之间弄紧凑一点」），不是为这一轮新编的数。
    /// </summary>
    public const double TailPadRoom = 24;

    /// <inheritdoc cref="TailPadRoom"/>
    public const double TailPadTight = 8;

    /// <summary>
    /// 「窗口越窄越紧凑」那条曲线的起点：宽到这个数以上一分不收。1440 是一个常见的窗口宽，也是 16:9 的图
    /// 在下沿开始躲到纸后面之前的最后一档；再往窄走，画面条每窄一像素就矮 0.56 像素，留白才真正开始值钱。
    /// </summary>
    public const double NarrowFrom = 1440;

    /// <summary>
    /// 收到最紧的那条线：就是紧凑版式的断点（<see cref="CompactFloor"/>）。过线之后换的是整套单列版面，
    /// 「再紧一点」由那一档自己的数去说，不在这条曲线里。
    /// </summary>
    public const double NarrowTo = CompactFloor;

    /// <summary>
    /// 这一页这一次收多紧 —— 0 是常态，1 是最紧。窗口从 <see cref="NarrowFrom"/> 收到
    /// <see cref="NarrowTo"/>，曲线是一条 smoothstep（两头平、中间快），拖窗口时看不出起止的折角。
    /// <para>
    /// 单集首载后使用测量结果，已应用详情的页面不再走这条曲线。
    /// </para>
    /// </summary>
    /// <param name="pageWidth">这一页看得见的那一段有多宽。</param>
    public static double Narrow(double pageWidth)
    {
        // 0 是「还没量」（第一次布局之前），不是「窗口窄到没有」—— 那一档按宽版式布，跟 IsCompact 一个约定。
        if (!(pageWidth > 0) || pageWidth >= NarrowFrom) return 0;
        if (pageWidth <= NarrowTo) return 1;

        var along = (NarrowFrom - pageWidth) / (NarrowFrom - NarrowTo);
        return SmoothStep(along);
    }

    /// <summary>
    /// 两档之间按 <paramref name="share"/> 取一个值 —— 0 给常态、1 给最紧，中间线性。所有竖留白都走这一支，
    /// 屏上才是「一起收」而不是某一道先塌下去。
    /// </summary>
    /// <param name="roomy">常态那一档。</param>
    /// <param name="tight">最紧那一档。</param>
    /// <param name="share"><see cref="Narrow"/> 给出的 0..1。</param>
    public static double Between(double roomy, double tight, double share)
    {
        var along = double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0;
        return roomy + ((tight - roomy) * along);
    }

    /// <summary>单集首屏诊断采用的最小参照高度，不干预内容布局。</summary>
    public const double EpisodeFloor = 200;

    /// <summary>艺术图没有像素尺寸时采用的比例，解码上限仍按 360 × 1.5 取宽。</summary>
    public const double CornerWidth = 360;
    public const double CornerHeight = 202.5;
    public const double CornerScaleLimit = 1.5;

    /// <summary>
    /// 片名左边那张封面真正画多大 —— 「海报下方会被裁切，要能看到完整的海报」。集页上摆的是剧的那张海报
    /// （2026-09-12「集页面的封面改用剧页面的封面」），和其余页面同一张图，只是那一格的大小不同。
    /// <para>
    /// 把这张图整个装进 <paramref name="maxWidth"/>×<paramref name="maxHeight"/> 那个盒子里，比例一分不动，所以
    /// 一张图要么贴着盒子的宽、要么贴着它的高，另一边比盒子小 —— 那一边少掉的宽度就是从前被裁掉的部分。盒子只会
    /// 收窄不会变宽（结果两边都不超过传进来的上限），于是版面一格都不用改：那一栏的宽由这张图给，带子的高按海报
    /// 那一档算，两个数原来是什么量级现在还是。
    /// </para>
    /// <para>
    /// 从前这一格是写死的 210×300（0.7:1），图按 <c>UniformToFill</c> 铺满它 —— 而服务器上的海报是 2:3
    /// （0.667:1），于是上下各裁掉七八个像素。海报底下那一条常常正是片名和演员表，所以「裁掉一点」屏上就是
    /// 「这张海报缺了一块」。0.7 这个数本身也不是海报的形状，只是一格看着差不多的方框。
    /// </para>
    /// <para>
    /// 传进来的是这张位图自己的像素尺寸，不是服务器那个 <c>PrimaryImageAspectRatio</c>：屏上画的是解出来的这一张，
    /// 而它可能压根不是海报（没有海报的条目退到缩略图，那是一张 16:9 的图）。两个数不一样的时候，对得上屏幕的
    /// 是位图那一份。
    /// </para>
    /// </summary>
    /// <param name="pixelWidth">解出来那张位图的像素宽。</param>
    /// <param name="pixelHeight">同上，像素高。</param>
    /// <param name="maxWidth">这一格最宽能到多少 —— 海报那一档 210，集页那一格 260。</param>
    /// <param name="maxHeight">这一格最高能到多少 —— 海报那一档 300，集页那一格 375。</param>
    /// <returns>
    /// 这一格该画多大，取整到像素。位图的尺寸还不成话（没解出来、或者报的是 0）就是 null —— 那一格照旧用默认
    /// 那一档，而不是缩成一条线。
    /// </returns>
    public static (double Width, double Height)? StillBox(
        double pixelWidth, double pixelHeight, double maxWidth, double maxHeight)
    {
        if (!Sane(pixelWidth) || !Sane(pixelHeight) || !Sane(maxWidth) || !Sane(maxHeight)) return null;

        var scale = Math.Min(maxWidth / pixelWidth, maxHeight / pixelHeight);

        return (Math.Min(Math.Round(pixelWidth * scale), maxWidth),
            Math.Min(Math.Round(pixelHeight * scale), maxHeight));

        static bool Sane(double value) => double.IsFinite(value) && value > 0;
    }

    /// <summary>
    /// 商店档封面这一次画多大（2026-11-17 用户令「把商店模式下媒体详情页左上角的封面放大一点，让它上方和
    /// 徽标上方平行，下方和播放按钮下方平行」）。
    /// <para>
    /// 高取右栏「徽标上沿到主播放键下沿」的实测（<paramref name="coverRoom"/>，由视图量给），比兜底 270 还小时
    /// 不再缩 —— 用户要的是放大，没长到 270 的版面不该被这一句压小。宽按这张位图自己的比例乘出来，最宽收到
    /// <see cref="StoreStillMaxWidth"/>（其余详情页那一档的 260）；横图由宽度收住，不会因为这一段高变成通栏。
    /// 像素还没到、或者这一档没有图时，按 180×270 那个比例给一个同形的空框。
    /// </para>
    /// </summary>
    /// <param name="pixelWidth">解出来那张位图的像素宽。</param>
    /// <param name="pixelHeight">同上，像素高。</param>
    /// <param name="coverRoom">封面这一格要长到的高（右栏徽标上沿到主播放键下沿）；0 或无效值表示还没量到。</param>
    public static (double Width, double Height) StoreStillBox(
        double pixelWidth, double pixelHeight, double coverRoom)
    {
        var height = Math.Max(StoreStillHeight,
            double.IsFinite(coverRoom) ? Math.Max(0, coverRoom) : 0);

        return StillBox(pixelWidth, pixelHeight, StoreStillMaxWidth, height)
            ?? (Math.Round(height * StoreStillWidth / StoreStillHeight), Math.Round(height));
    }

    /// <summary>
    /// 这一页这次走哪套版式 —— 页面窄过 <see cref="CompactFloor"/> 就换成单列的紧凑版式（参考图上那种：等比的
    /// 画面条占满页宽，片名压在画面下沿，文件选项、播放、进度和带字的那排操作排在画面底下的暗区里，一列到底，
    /// 不再缩小整个桌面版式）。
    /// <para>
    /// 「缩小到一定程度后 UI 参考手机版式切换」的那条线。桌面版式在 <see cref="CompactFloor"/> 以上照旧：
    /// 组件不缩小，靠行装不下就换行把窄页面排开（2026-09-12「收窄窗口后组件要自动换行」—— 从前 1024 到 1280
    /// 那一段整体等比缩小，缩到八成的组件又小又松，换行把它替了）。0 是「还没量」（第一次布局之前），那一档照走
    /// 桌面版式 —— 先按宽的布一遍、量出来再换，就是「点击主页封面后窗口会闪一下」那一类跳。
    /// </para>
    /// </summary>
    /// <param name="pageWidth">这一页看得见的那一段有多宽，由页面量出来交进来（<c>DetailPage.OnBodySizeChanged</c>）。</param>
    public static bool IsCompact(double pageWidth) => pageWidth > 0 && pageWidth < CompactFloor;

    /// <summary>
    /// <see cref="IsCompact"/> 那条线：页面窄过这个数就换紧凑版式。
    /// <para>
    /// 819.2 = 1024 × 80%：2026-11-08 用户令「窄窗口的触发阈值调更窄一些，改为当前数值的百分之八十」。
    /// 1024 那一段的来历是 2026-09-12 的「我是说窄窗口下组件不够紧凑」（配图 850 宽）—— 720 到 1024 从前
    /// 归「桌面版式整体缩小」，缩到六七成的组件又小又松，所以线抬到 1024。现在用户把这条线压回八成：宽版式
    /// 一直撑到 819，再窄才换单列。
    /// </para>
    /// <para>
    /// 留小数是照用户说的「百分之八十」直接算的，没有取整到 819 或 820 —— 断点两侧各有一条测试与探针用例
    /// （<c>819.2 − 0.2</c> 是紧凑、<c>819.2</c> 是宽），取整会让那句「八成」变成一个说不清来路的整数。
    /// 页面宽是 DIP，缩放显示器上本来就不是整数。
    /// </para>
    /// </summary>
    public const double CompactFloor = 819.2;

    /// <summary>短页面补齐视口剩余部分，尚未量到视口或头部已经占满时不额外撑高。</summary>
    public static double BodyHeight(double viewport, double heroHeight) =>
        viewport <= 0 ? 0 : Math.Max(0, Math.Round(viewport) - heroHeight);

    /// <summary>头部遮罩靠底对齐，留出上沿，最高 440。首帧未测量时采用上限。</summary>
    public const double ScrimInset = 20;

    public const double ScrimHeight = 440;

    public static double ScrimSpan(double bandHeight) => bandHeight <= 0
        ? ScrimHeight
        : Math.Min(ScrimHeight, Math.Max(0, bandHeight - ScrimInset));

    /// <summary>
    /// 罩子最浓那一档有多不透明 —— 「太黑了都看不清背景」。
    /// <para>
    /// 这一档原来是满黑（0xFF）：罩子走到带子下沿时把画面压死，而底下那段延到剧情说明的尾部又必须和它同色，
    /// 于是从片名往下整整一屏都是纯黑，那张铺满页面的剧照只在最上面露出一条。压到 0xB8（七成二）之后，画面
    /// 在片名、音轨和剧情说明背后一直看得见，而遮住它的仍然只有正文那张纸。
    /// </para>
    /// <para>
    /// 这个数是这一段里最小最淡的那行字定的，不是挑出来的：简介是 14 的字、用压在图上那支淡墨（#C9D0D9）。
    /// 把剧照最亮处按纯白算，七成二的罩子底下它仍有 6:1 上下的对比；再压到六成就掉到 4.5:1 那条线上，一张
    /// 雪景剧照上那一段就读不动了。所以「再透一点」不是把这个数往下调，是把那段字换成更亮的墨。
    /// </para>
    /// <para>
    /// 尾部那一块（<c>DetailPage.HeroTail</c>）必须写成同一个 alpha，否则罩子末端和它之间横着一道明暗接缝；
    /// 自检对着这一条读（<c>DetailPage.BodySeal</c> 里那句「尾部接住头图末色」）。
    /// </para>
    /// </summary>
    public const byte ScrimCeiling = 0xB8;

    /// <summary>
    /// 罩子那支墨的底色。停点之间变的只有 alpha，RGB 全程是这一个。
    /// <para>
    /// 和主题里那支 <c>UiTheme.Scrim</c> 同色，但不是同一件事，所以没有共用一个来源：那一支跟着主题深浅换
    /// alpha，这一支不换 —— 它压的是一张剧照，剧照不会因为用户挑了浅色主题就变亮，白墨的字也照旧压在它上面。
    /// </para>
    /// </summary>
    public static ThemeColor ScrimInk { get; } = ThemeColor.Parse("#0C0E11");
}
