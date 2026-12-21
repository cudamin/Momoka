using Momoka.Theming;

namespace Momoka.Emby;

/// <summary>
/// 详情页头上那一格有多高，以及它底下的正文至少要多高 —— 「让背景图填满页面，别只显示一个框」加上
/// 「图一页面怎么改的一大片空白，改回去」「滑到下面不用显示背景了」。
/// <para>
/// 三版的账：最早它是一格写死 376 高、四周留 28、围一圈发丝线的胶片 —— 一张剧照裱在页面中间的框里，正是
/// 「别只显示一个框」说的那副样子。第二版把它铺满一屏，框没了，可是海报、片名和那排键全被压到窗口下沿，
/// 上面剩大半屏没有一个字的画面 —— 那就是「一大片空白」。这一版回到一格带子：高由内容定（<see
/// cref="ArtHeight"/>），跟窗口无关，所以窗口再大也不会撑出空白；铺满页面那件事交给背景那一层（它在滚动
/// 视图外面，独立于这一格铺满整窗），而正文是一张不透明的纸，往下滚就把那张图盖住。
/// </para>
/// <para>
/// 和 <see cref="HomeCarousel.Height"/> 一样放在这里、一样是纯函数：这两块是整个界面上最大的两张图，而
/// 「多高」这种事一旦写在 SizeChanged 里，就没人能再问它一句了。
/// </para>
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

    /// <summary>商店剧照与预告使用同一顶部右侧视口，原图在视口内等比裁切。</summary>
    public static double StorePictureWidth(double width, double ratio) => TrailerPreview.BackgroundWidth(width);

    public static double StorePictureHeight(double width, double ratio) =>
        TrailerPreview.BackgroundHeight(width);

    /// <summary>窄商店窗口将静态背景铺在顶部内容后，由页面内亚克力遮住。</summary>
    public static double StoreBackdropWidth(double width) => width is > 0 and < StoreWideFloor
        ? width : StorePictureWidth(width, 9d / 16);

    public static double StoreBackdropHeight(double width, double heroHeight) => width is > 0 and < StoreWideFloor
        ? Math.Max(420, double.IsFinite(heroHeight) ? heroHeight : 0) : StorePictureHeight(width, 9d / 16);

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
    /// 增加150，2k屏幕下）」。
    /// <para>
    /// 窄档保持原来的 16；宽版式先按窗口宽的 3.5% 增长，再从 1920 到 2560 再让出
    /// <see cref="StorePreviewEdgeGapRampExtra"/> —— 全屏（2560／3840 一类窗口）比只按比例那一版再往左让出
    /// 这一截；封顶 <see cref="StorePreviewEdgeGapLimit"/>。视口自身的大小不参与：它仍按内容列的 60% 走，
    /// 变的只有画面与窗口边之间的距离。
    /// </para>
    /// <para>
    /// 2026-11-24 之前全屏那一段额外让 275、封顶 395（2560 上是 364.6）；这一次两处一起加 150，2K 最大化
    /// 正好 514.6、再宽封在 545。
    /// </para>
    /// </summary>
    /// <param name="windowWidth">这一页看得见的宽（窗口内容区，<c>Body.ActualWidth</c>）。</param>
    public static double StorePreviewEdgeGap(double windowWidth)
    {
        if (!(windowWidth > 0) || !double.IsFinite(windowWidth)) return StorePreviewGap;
        if (windowWidth < StoreWideFloor) return StorePreviewGap;

        var ramp = Math.Clamp(
            (windowWidth - StorePreviewEdgeGapRampFrom) / (StorePreviewEdgeGapRampTo - StorePreviewEdgeGapRampFrom),
            0, 1) * StorePreviewEdgeGapRampExtra;
        return Math.Min(StorePreviewEdgeGapLimit, (windowWidth * StorePreviewEdgeGapShare) + ramp);
    }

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

    /// <summary>
    /// 没有剧照的条目上这一格有多高：一格底色加一层罩子，垫住海报、片名和那排键。
    /// <para>
    /// 和 <see cref="ArtHeight"/> 同值（<see cref="Height"/> 上面那段说明为什么留着两个名字）。
    /// </para>
    /// </summary>
    public const double PlainHeight = 412;

    /// <summary>
    /// 有剧照时这一格有多高。数是内容给的，不是窗口给的：海报 300 高、上下两道边 28 和 24、那排键在自己
    /// 一行上另占 60（44 的键加头上 16），加起来 412 —— 内容正好把这一格填满，一像素富余也不留。
    /// <para>
    /// <b>2026-09-13 起屏上不再是这个数</b>：那排键搬回片名那一栏的叠里（「排列在封面右边」），独立那一行
    /// 退役，宽版式的带高改走 <see cref="WideHeight"/>（那一叠内容加这一格自己的上下留白，常态 352）。
    /// 2026-11-02 起留白本身也会跟着窗口宽收（<see cref="Narrow"/>），常态 352 不再是唯一的一档。
    /// 这个 412 留着还有两个用处：罩子和标题条洗的锚点（<see cref="ScrimSpan"/> 的上限按它算富余、
    /// <see cref="TopWash"/> 不传带高时兜底）、老测试的账本。
    /// </para>
    /// <para>
    /// 写死而不是跟着视口走，就是「一大片空白」那句话的修法：跟着视口走的那一版在 1440 高的窗口上要留出
    /// 一屏的画面，而画面上只有角上一枚记号。
    /// </para>
    /// <para>
    /// 「统一改为在剧名上方显示徽标」之后那一叠字里多了一枚徽标（最高 56，连间距 66），这一格装得下：海报那
    /// 300 仍是两者里高的那个（那一叠连徽标算下来两百三上下，片名折两行也才两百六，都比海报矮）。
    /// <em>集页不一样</em> —— 那一格的高本来就按那一叠实测给（<see cref="EpisodeHeight"/>），屏上真的多了
    /// 一样东西，它就真的长高，这是诚实的。
    /// </para>
    /// <para>
    /// 2026-09-12 从 460 压到 380 —— 「剧页面和电影页面上方空位太多了，把下面的组件往上移动一些」：460 的
    /// 年代海报头顶上留着 108 的空画面，红框圈的就是它。同一天那排键从片名那一栏里搬出来、自己占一行（他：
    /// 「继续播放 从头开始还有后面的那些图标单独一行」），这一格跟着长回 412 —— 长的这 60 就是那排键那一行，
    /// 海报那一栏的 300 一个像素没动。两档仍然同高，<see cref="Height"/> 的判据留着，是因为按「有没有图」
    /// 分档的版面值不止带高一处（背景层、尾部、纸面下限都跟它走）。
    /// </para>
    /// <para>
    /// 这一格里的内容靠下站（集页的宽版式除外，那一页靠上，见 <c>DetailViewModel.HeroContentAlignment</c>）：
    /// 带高和内容一般高的时候（<see cref="WideHeight"/> 的常态）对齐不改变什么，封面比那一叠矮的条目上
    /// 那点富余留在头顶上，海报和那一栏字的下沿照旧对齐。
    /// </para>
    /// </summary>
    public const double ArtHeight = 412;

    /// <summary>
    /// 那排键 2026-09-12 到 2026-09-13 两天里在带子底下独立占的那一行的行情：44 的键加头上 16 的间距，
    /// 共 60。键排回片名那一栏的叠里之后（「排列在封面右边」）这一行不存在了，宽版式的带高从
    /// <see cref="Height"/> 的老档里把它减掉 —— 老档量的是「海报加键行加两道边」，减掉键行剩下的正好是
    /// 「海报加两道边」。2026-11-02 起带高改成「内容加留白」（<see cref="WideHeight"/>），这笔减法不再参与
    /// 运算，这个数只留给注释和历史账。
    /// </summary>
    public const double ActionsRow = 60;

    /// <summary>
    /// 这一格的高：有剧照、没有剧照两档同值（见 <see cref="ArtHeight"/> 那段「并轨」）；判据继续传，分档
    /// 落在带高之外的版面值上。
    /// </summary>
    /// <param name="artwork">
    /// 服务器上有没有这一张图 —— <see cref="ItemArtwork.Hero"/>，不是「位图解出来了没有」。
    /// <para>
    /// 这两句话差着一次网络往返，而版面按它分档（背景层、尾部、纸面下限都跟着翻），所以拿后一句当判据就是
    /// 「先按没有图布一遍，图到了再翻一遍」 —— 屏上看着就是「点击主页封面后窗口会闪一下，然后才会进入页面」。
    /// 列表接口回来的条目已经带着 ImageTags，所以前一句在导航那一刻就答得出，第一帧的版面就是最后的版面。
    /// </para>
    /// </param>
    public static double Height(bool artwork) => artwork ? ArtHeight : PlainHeight;

    /// <summary>详情沉浸开关直接决定宽窗布局；无图、窄窗和其它条目类型不收起正文纸面。</summary>
    public static bool Immersive(bool enabled, bool compact, bool artwork, string type) =>
        enabled && !compact && artwork
        && type is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season or EmbyItemType.Episode;

    /// <summary>
    /// 背景图上那层亚克力画不画：有图、窗口宽过紧凑断点，并且这一档本来就该铺材料（沉浸档，或电影/剧/季的
    /// 宽窗卡面）。
    /// <para>
    /// 2026-11-08 用户令「窄窗口的背景图不要加亚克力」：窄窗那一档不画这块玻璃，压在图上的换回固定 40% 的
    /// 实色阅读罩（<c>DetailPage.PaintScrim</c> 的 HeroTail／HeroBand 那一支）—— 和集页卡面同一档。判据是
    /// 窗口宽窄本身，不是「紧凑版式」：简洁模式没有紧凑版式，但屏上一样是窄窗，那一档同样不铺材料。
    /// </para>
    /// </summary>
    /// <param name="artwork">背后有没有那张图。</param>
    /// <param name="narrow">窗口宽是不是窄过 <see cref="CompactFloor"/>。</param>
    /// <param name="immersive">这一页此刻是不是沉浸版式（<see cref="Immersive"/>）。</param>
    /// <param name="type">条目类型。</param>
    public static bool BackdropMaterial(bool artwork, bool narrow, bool immersive, string type) =>
        artwork && !narrow && (immersive || type is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Season);

    /// <summary>
    /// MoviePilot 订阅详情页的沉浸档（2026-11-03 用户令「给 mp 订阅页面也增强大窗模式」；2026-11-09
    /// 用户令「给 MP 订阅也新增沉浸模式还有简洁模式」，把它并进设置里那条显示模式）。
    /// <para>
    /// 三句同时成立：设置里选的是沉浸模式（<paramref name="immersive"/>）、资料卡能并排的宽版式
    /// （<paramref name="wide"/>）、背后有那张图。与电影／剧／季详情页的 <see cref="Immersive"/> 同一条判据 ——
    /// 窗口铺没铺开不再参与：显示模式是用户亲口选的一档，宽版式一成立就该按他选的那一档排，不必再把窗口
    /// 拖到最大化才算数（从前那两句 <c>Spacious</c>／<c>NearCrop</c> 连同它们量的窗口几何一起退役）。
    /// </para>
    /// <para>
    /// 关掉就是简洁模式：不铺背景图、头部收成一张卡面，正文纸面与面板照旧。
    /// </para>
    /// </summary>
    /// <param name="immersive">设置 → 详情页外观里「显示模式」是不是沉浸模式。</param>
    /// <param name="wide">这一页这一次的资料卡能不能并排在右端（内容区够宽）。</param>
    /// <param name="artwork">背后有没有那张背景图。</param>
    public static bool SubscriptionImmersive(bool immersive, bool wide, bool artwork) =>
        immersive && wide && artwork;

    /// <summary>
    /// 订阅详情页沉浸档里背景图铺多高 —— 直接铺到窗口下沿：那一档正文纸面变成半透明洗色，背景要从片名
    /// 一直透到页尾。加 <paramref name="headerLift"/> 是因为背景那一层被顶上了标题栏（页面给它一个负的
    /// 上边距），盒子从窗口上沿起画，而视口高只到标题栏下面那一线 —— 差的那一截不补回来就是窗口下沿
    /// 一条黑边（同详情页 <c>DetailViewModel.PictureHeight</c> 的沉浸档）。
    /// </summary>
    /// <param name="viewport">滚动视图的高（DIP）。</param>
    /// <param name="headerLift">标题栏加面包屑让出来的那一截（DIP）。</param>
    public static double ImmersivePictureHeight(double viewport, double headerLift) =>
        viewport <= 0 ? 0 : Math.Round(viewport + Math.Max(0, headerLift));

    /// <summary>沉浸档正文纸面上沿的留白（<c>BodySheet.Padding.Top</c>）—— 同详情页 <c>SheetPadding</c>。</summary>
    public const double ShowcaseSheetTop = 10;

    /// <summary>沉浸档正文纸面下沿的留白 —— 同详情页 <c>SheetPadding</c>。</summary>
    public const double ShowcaseSheetBottom = 14;

    /// <summary>沉浸档正文纸面上几块面板之间的竖距（<c>BodySheet.Spacing</c>）—— 同详情页 <c>SheetSpacing</c>。</summary>
    public const double ShowcaseSheetSpacing = 8;

    /// <summary>沉浸档正文面板自己的上下内边距 —— 同详情页 <c>BodyPanelPadding</c>；左右不动。</summary>
    public const double ShowcasePanelPadding = 10;

    /// <summary>
    /// 沉浸切换那一下，第几块正文面板第几个起步 —— 「设计一个过渡动画」（2026-10-31 晚间，用户在「分块错峰浮起」
    /// 与另外三种手感里选了它）。
    /// <para>
    /// 只说顺序，不说时间：隔多久一块（<c>DetailPage.FloatStagger</c>）是手感，可以调；而「进入沉浸从上往下、
    /// 还原倒序」是版面的意思，调了就不是同一件事了。切进沉浸时内容整体往上收，第一块先到、下面几块一块接一块
    /// 地追上来，读起来像纸面被抽走之后那一叠自己归位；还原时纸从下面盖回来，离纸最近的那块（最下面）先落稳，
    /// 上面几块再依次跟上 —— 两个方向都顺着内容行进的方向，不是各走各的。
    /// </para>
    /// <para>
    /// 数的来源是<em>可见</em>的那几块：剧页上单集、剧季、相似、演职人员常在，电影页常常只剩一块，而只有一块
    /// 时没有错峰可言 —— 所以调用方要先滤掉 <c>Collapsed</c> 的，别把看不见的块也算进格子里，否则「第一块」
    /// 可能是一块根本没画出来的面板。
    /// </para>
    /// </summary>
    /// <param name="slot">这一块在可见面板里从上往下数的序号，0 起。</param>
    /// <param name="shown">这一次真正可见的面板共几块。</param>
    /// <param name="immersive">这一次是切进沉浸（true）还是切回纸面（false）。</param>
    /// <returns>第几格起步；乘上页面那个间隔就是延迟，越界与空集都夹回 0。</returns>
    public static int FloatOrder(int slot, int shown, bool immersive)
    {
        if (shown <= 1) return 0;

        var index = Math.Clamp(slot, 0, shown - 1);
        return immersive ? index : shown - 1 - index;
    }

    /// <summary>
    /// 电影、剧、季那三页宽版式的带高：那一叠内容（海报、片名那一栏、角图取大）加上这一格自己的上下留白。
    /// <para>
    /// 常态是「海报 + 两道边」：2026-11-08 起上沿那道是 30（<see cref="HeroTopRoom"/>，封面右移到 42 之后
    /// 上沿补同样的 10），下沿 24 —— 一像素富余不留 —— 键进了片名那一栏的叠里，「下方那一行」
    /// 的地方整个收回来（「向右移动剧页面和电影页面的这样按钮，不要放在封面下方 然后向上移动，排列在封面
    /// 右边，然后调整下方组件的位置」，2026-09-13）。从前这里拿 <see cref="Height"/> 减掉键行当底、再和实测
    /// 取大；**留白不再是一个定值之后**（<see cref="Narrow"/> 与 <see cref="Fit"/> 会把它收到最紧），那笔减法
    /// 交回调用方：海报那一栏的高在第一次布局之前就有默认值（<c>DetailViewModel.FitStill</c> 给的 300），
    /// 所以「内容加留白」在第一帧就是「300 + 30 + 24」，不需要另一条固定高度的底。
    /// </para>
    /// <para>
    /// 留白收起来时带子跟着矮，页面下方那一段整体上移 —— 这正是「窗口越窄布局越紧凑」要的那一手；封死在
    /// 带高的话，收窄窗口时头部纹丝不动，剧情说明只能往画面外面掉。
    /// </para>
    /// </summary>
    /// <param name="heroContent">那一叠内容实测要占多高，不算这一格自己的上下留白。</param>
    /// <param name="topInset">这一格上沿的内边距，由 <see cref="Between"/> 在常态与最紧之间取。</param>
    /// <param name="bottomInset">下沿那一道，同上。</param>
    public static double WideHeight(double heroContent, double topInset, double bottomInset) =>
        EpisodeHeight(Math.Max(0, heroContent) + Math.Max(0, topInset) + Math.Max(0, bottomInset));

    // ============ 窄窗口的竖留白 ============

    /// <summary>
    /// 电影、剧、季三页宽版式的两道头部留白：顶部30，底部常态24、最紧12。
    /// <para>
    /// 封面靠上站；顶部30接面包屑文字下方约12的模板/外壳留白，合为42，与左侧留白一致
    /// （2026-11-08 左边从 32 挪到 42 —— 正文纸面左右各让 10 的那一笔，封面跟着右移 10，上沿补同样的
    /// 10 才不歪；探针「详情封面与面包屑等距」读的就是这两个数相等）。
    /// </para>
    /// </summary>
    public const double HeroTopRoom = 30;

    /// <inheritdoc cref="HeroTopRoom"/>
    public const double HeroBottomRoom = 24;

    /// <inheritdoc cref="HeroTopRoom"/>
    public const double HeroTopTight = 30;

    /// <inheritdoc cref="HeroTopRoom"/>
    public const double HeroBottomTight = 12;

    /// <summary>
    /// 尾部那一段的上沿留白：常态 14、最紧 10。底下那 4 不参与 —— 它和正文纸面之间本来就没有可看的缝。
    /// </summary>
    public const double TailTopRoom = 14;

    /// <inheritdoc cref="TailTopRoom"/>
    public const double TailTopTight = 10;

    /// <summary>
    /// 尾部几块之间的竖距：常态 12、最紧 6。最紧那档和沉浸档的 8 不同 —— 那一档没有纸面，这一档还压着剧照，
    /// 块与块贴得太近会让「音频」那一行和剧情说明读成一段。
    /// </summary>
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
    /// 它只管「窗口越窄越紧凑」这半句；「剧情说明要留在画面里」那半句是 <see cref="Fit"/>，两者取大。
    /// </para>
    /// </summary>
    /// <param name="pageWidth">这一页看得见的那一段有多宽。</param>
    public static double Narrow(double pageWidth)
    {
        // 0 是「还没量」（第一次布局之前），不是「窗口窄到没有」—— 那一档按宽版式布，跟 IsCompact 一个约定。
        if (!(pageWidth > 0) || pageWidth >= NarrowFrom) return 0;
        if (pageWidth <= NarrowTo) return 1;

        var along = (NarrowFrom - pageWidth) / (NarrowFrom - NarrowTo);
        return along * along * (3 - (2 * along));
    }

    /// <summary>
    /// 两档之间按 <paramref name="share"/> 取一个值 —— 0 给常态、1 给最紧，中间线性。所有竖留白都走这一支，
    /// 屏上才是「一起收」而不是某一道先塌下去。
    /// </summary>
    /// <param name="roomy">常态那一档。</param>
    /// <param name="tight">最紧那一档。</param>
    /// <param name="share"><see cref="Narrow"/> 或 <see cref="Fit"/> 给的那个 0..1。</param>
    public static double Between(double roomy, double tight, double share)
    {
        var along = double.IsFinite(share) ? Math.Clamp(share, 0, 1) : 0;
        return roomy + ((tight - roomy) * along);
    }

    /// <summary>
    /// 收口算到哪儿为止：让背景图下沿和剧情说明那一块之间还留这么多像素。留一点而不是贴着算，一是那一段
    /// 底下还有面板自己的内边距、贴着算读起来像被画面切了一刀；二是布局取整会让「正好为零」偶尔变成
    /// 半像素的溢出，留在外面一点点就不必靠自检放宽判定。
    /// </summary>
    public const double FitMargin = 8;

    /// <summary>
    /// 为了把剧情说明留在背景图里，这一页的竖留白还要再收多少 —— 0 是不用收，1 是收到最紧。
    /// <para>
    /// 自变量只有三个：同一叠内容在<em>常态</em>与<em>最紧</em>两档留白下的总高
    /// （<paramref name="roomyTotal"/>／<paramref name="tightTotal"/>），以及背景图的下沿
    /// （<paramref name="pictureBottom"/>，折进滚动内容的坐标）。三样都在版面上、都跟「这一次收多紧」无关，
    /// 所以这一支不会自己喂自己：留白收了之后内容本身一个像素都不变，下一拍算出来还是同一个答案。
    /// </para>
    /// <para>
    /// 两档总高由调用方拼：那一叠内容（海报、片名栏、角图取大）、尾部<em>内容</em>的高（把当前的留白减掉，
    /// 见 <c>DetailPage.OnTailContentSizeChanged</c>），再加上两档各自的竖留白。尾部内容高不由这一支改，
    /// 所以不会出现「收 → 尾变矮 → 算出不用收 → 放 → 尾变高」那种来回抖。
    /// </para>
    /// <para>
    /// 收到最紧还不够时返回 1：用户 2026-11-02 的话是「无法再收缩时允许剧情说明超出背景图范围」——
    /// 收不动了就停手，不靠把间距压成负数去凑。
    /// </para>
    /// </summary>
    /// <param name="roomyTotal">常态那一档的总高（内容 + 常态留白）。</param>
    /// <param name="tightTotal">最紧那一档的总高（同一份内容 + 最紧留白）。</param>
    /// <param name="pictureBottom">背景图下沿在滚动内容里的纵坐标；0 是还没量到。</param>
    public static double Fit(double roomyTotal, double tightTotal, double pictureBottom)
    {
        var slack = roomyTotal - tightTotal;
        if (!(slack > 0.5) || pictureBottom <= 0) return 0;

        return Math.Clamp((roomyTotal - (pictureBottom - FitMargin)) / slack, 0, 1);
    }

    /// <summary>
    /// 背景那张图的不透明度：常态 0.9 —— 压暗那么一档，亮图不把标题栏那一行字吃掉。
    /// <para>
    /// 2026-11-06 起只有 MoviePilot 订阅／媒体页还读它：Emby 详情页那一格改成用户设置里的强度
    /// （<c>UiSettings.BackdropOpacity</c>，出厂 40%，0 不遮不糊、100 遮罩完全不透明），普通与沉浸共用同一个数。
    /// </para>
    /// </summary>
    public const double BackdropOpacity = 0.9;

    /// <summary>
    /// 无遮挡版式（<see cref="Immersive"/>）里那张图的不透明度：0.96，比常态略微不透明一点
    /// （2026-11-02 用户令「将页面背景图透明度略微降低（更不透明）」）。那一档没有纸面、也没有渐变挡住画面，
    /// 图本身就是整页的底，压暗那一档的收益没有了，留一点透明度只为和窗口底色过渡。
    /// <para>
    /// 只抬 0.06：再往上就是「满图」，而常态那一档的 0.9 是用户看过并留下的（2026-09-12「0.9 是原来的 0.6
    /// 抬上来的」），两档之间该看得出是同一个页面的两种状态，不是两张不同的图。
    /// </para>
    /// <para>
    /// 2026-11-06 起 Emby 详情页不再读它（那一档改成设置里的强度，普通与沉浸共用一个数）；留着的是 MoviePilot
    /// 媒体页那条按图铺底的版式，它没有用户设置可读。
    /// </para>
    /// </summary>
    public const double ShowcaseBackdropOpacity = 0.96;

    /// <summary>
    /// 集页那一格最矮能到多少，同时也是还没量到那一叠字和键有多高时用的那个数（见 <see cref="EpisodeHeight"/>）。
    /// 一张 16:9 剧照加上下那两道留白就是这个量级，所以第一帧按它布出来的版面和量完之后只差几个像素，屏上看不
    /// 出挪动 —— 反过来拿 <see cref="ArtHeight"/> 兜底的那一版每进一次集页都要从 460 缩到实测值，那是一次看得
    /// 见的跳。比这个数再矮也不是「紧凑」而是「什么都放不下」。
    /// </summary>
    public const double EpisodeFloor = 200;

    /// <summary>
    /// 右上角那张艺术图最宽能画到多少 —— 「给集页面右上角添加艺术图」。
    /// <para>
    /// 默认上限由 480×270 缩到 360×202.5，为常规 1280 DIP 窗口的操作排留位；继续拉宽时逐渐放大到 540×303.75。
    /// 解码宽度按放大后的上限取，避免拉大窗口时把小位图放糊。
    /// </para>
    /// <para>
    /// 它和 <see cref="CornerHeight"/> 一起定死这一格的形状，所以这一格的<em>高</em>是可算的、不跟着版面走 ——
    /// 这一栏的宽会挤到中间那一栏（片名折行的位置随之变），而一叠字的实测高又回头喂带高（<see
    /// cref="EpisodeHeight"/>）；让这一格跟着实测走，两个数就互相追着改，屏上是这张画缓缓地缩（同
    /// <c>DetailViewModel.HeroLayoutWidth</c> 上那段「不能读回缩放后的内容高度」）。
    /// </para>
    /// </summary>
    public const double CornerWidth = 360;

    /// <summary>
    /// 右上角艺术图的默认高度，和 <see cref="CornerWidth"/> 组成 360×202.5 的 16:9 上限盒。
    /// <para>
    /// 这一格<b>算进带高</b>（<c>DetailViewModel.HeroRoom</c>，摆出来的那一档都算，不只集页）：艺术图顶对齐摆在
    /// 这一格里，带子矮过它就是一截画压在底下的音轨那一行上。放大后的高度仍须参与带高计算。
    /// </para>
    /// </summary>
    public const double CornerHeight = 202.5;

    public const double CornerGrowFrom = 1280;
    public const double CornerScaleLimit = 1.5;

    /// <summary>按窗口逻辑宽度渐增；1280 以内保持默认，当前显示器工作区宽度处达到最大档。</summary>
    public static double CornerScale(double windowWidth, double maximumWidth)
    {
        if (!double.IsFinite(windowWidth) || !double.IsFinite(maximumWidth)
            || windowWidth <= CornerGrowFrom || maximumWidth <= CornerGrowFrom) return 1;

        return 1 + (CornerScaleLimit - 1)
            * Math.Clamp((windowWidth - CornerGrowFrom) / (maximumWidth - CornerGrowFrom), 0, 1);
    }

    /// <summary>
    /// 没有画面可铺时那一格的高：由它里面那一叠（剧照、片名、副标题、读数、那排键）连上下留白实测给出。
    /// 两处走它 —— 集页的宽版式，和<em>没有背景图可铺</em>的紧凑版式。
    /// <para>
    /// 有了图中那种画面可铺的档案，这一支让位给 <see cref="CompactHeight"/>（画面条和这一叠取大）；没有的
    /// 那一档从前写死 <see cref="PlainHeight"/>，而屏上就是「窄窗口时候上方有大片空位」（2026-09-12）：底对齐
    /// 的那一叠头上空着一百多像素，什么都没有。现在两处同一个答案 —— 带子不多不少就是那一叠要的高。
    /// </para>
    /// <para>
    /// 规矩和别的页面是同一条 —— 高由内容定、不跟窗口走（<see cref="ArtHeight"/> 上那一段），只是集页量在
    /// 运行时。为什么不能跟着用写死的档：单集配的是一张 16:9 剧照，比 2:3 的海报矮一大截，那一叠字也比
    /// 电影页少两行，而这一叠是底对齐的 —— 给它整档带高就等于在它头上留出上百像素只有画面的地方，「集拉大
    /// 窗口后会导致左上角空空的，画面不协调，电影那边处理的就很好」说的正是那一块。（电影、剧、季 2026-09-13
    /// 起也量在运行时了 —— <see cref="WideHeight"/>：常态 352 正好装下海报加两道边，那一叠长过海报时跟着长。）
    /// </para>
    /// <para>
    /// 上一版是「从视口里减掉底下那一段」：窗口越高带子越高，一直到 460 封顶，于是那块空白跟着窗口一起长 ——
    /// 拉大窗口才看得明显。那一版夹着的下限就是这里的实测值本身，所以矮窗口上的版面一个像素没变（音轨那一行
    /// 和同季那一带集照旧尽量落在第一屏里，只是靠「带子不多占」而不是靠「带子算得准」）；变的只是高窗口上
    /// 不再拿画面去凑高度。
    /// </para>
    /// </summary>
    /// <param name="heroRoom">
    /// 那一叠连上下留白实测要占多高，由页面量出来交进来（<c>DetailPage.OnHeroStackSizeChanged</c>）。不封顶：
    /// 片名折两行、窗口窄到读数换行的时候它会超过 <see cref="ArtHeight"/>，那时候带子就该跟着长 —— 封了顶的
    /// 那一版会让那一叠从带子里溢出去，压在底下的音轨那一行上。0 是「还没量」，按 <see cref="EpisodeFloor"/> 给。
    /// </param>
    public static double EpisodeHeight(double heroRoom) => Math.Max(EpisodeFloor, Math.Round(heroRoom));

    /// <summary>
    /// 右上角那张艺术图这一次最宽能画多少 —— 题栏保底。
    /// <para>
    /// 角图占的是第三栏（Auto），中间题栏拿剩下的；窗口窄下来的时候它必须让位，不然题栏会被挤得放不下一行
    /// 片名。保底的数是参考宽（1280）上题栏本来就有的那一份：1280 − 内边距 96（板沿 28 加板内 20，两道）−
    /// 封面 352 − 两道栏距 44 − 当时的角图 480 ＝ 308。那 352 是封面还按 1280 等比缩放的那一版
    /// 在参考宽上的取值，是这道钳制的来历，不是今天画出来的宽 —— 今天参考宽上封面是 260
    /// （<c>DetailViewModel.EpisodeStillWidth</c>）；这道钳制本身一个数没动，所以参考宽上题栏仍然只宽不窄。
    /// 默认上限现在是 360，窗口大于 1280 后上限随 scale 增至 540；空间不足仍线性让位 —— 2026-09-12 他那句
    /// 「徽标跟艺术图不要动」说的是位置和画法不动，不是让它在窄窗口上把片名挤没。
    /// </para>
    /// </summary>
    /// <param name="pageWidth">这一页看得见的那一段有多宽。</param>
    /// <param name="stillWidth">封面这一次画多宽 —— 集页 <c>DetailViewModel.EpisodeStillWidth</c>（260），
    /// 其余页面 <c>PosterStillWidth</c>（210）；紧凑版式下封面整个不画（<see cref="ShowsStill"/>），
    /// 交进来的是 0，而那一档角图本来也不画（<see cref="ShowsCorner"/>）。</param>
    public static double CornerBoxWidth(double pageWidth, double stillWidth, double scale = 1)
    {
        const double insets = 96, spacings = 44, minTitle = 308;

        return Math.Clamp(pageWidth - insets - stillWidth - spacings - minTitle, 0,
            CornerWidth * Math.Clamp(scale, 1, CornerScaleLimit));
    }

    /// <summary>
    /// 右上角那张艺术图这一档版面摆不摆 —— 四句话：这张图解出来了没有、这一档是不是紧凑版式、题栏之外还让不让得出
    /// 位置（<see cref="CornerBoxWidth"/>），以及这一页是不是电影、剧或集。
    /// <para>
    /// 2026-11-08 用户令「沉浸模式下在右上角显示艺术图」：从前这一角按模式分档 —— 集页和简洁模式的电影、剧页摆
    /// （2026-11-07「简洁模式的电影和剧页也显示自身艺术图」），沉浸档整页站在背景图上，于是它被一起收掉了。现在
    /// 两种模式同一个答案：这一角占的是带子里第三栏，和背后铺不铺背景图没有关系，翻模式时它不跟着来去。
    /// </para>
    /// <para>
    /// 季页不在里头，而且不必写在这一句里：<c>ItemArtwork.Corner</c> 只认艺术图一种，季自己几乎不会有，取图那一头
    /// 也只替电影、剧、集三页问它（<c>DetailViewModel.CornerAsync</c>）—— 于是季页上这个答案永远是「没有图」。
    /// 紧凑版式那一档连封面都收着（<see cref="ShowsStill"/>），第一屏全给那一叠字，角上再钉一张画就是把字挤窄。
    /// </para>
    /// </summary>
    /// <param name="artwork">这张艺术图解出来没有（不是「服务器上有没有」—— 这一角没有按标签预排的版面）。</param>
    /// <param name="compact">这一页走不走紧凑版式。</param>
    /// <param name="room">题栏之外还让得出多宽；0 就是让不出。</param>
    /// <param name="type">条目类型。</param>
    public static bool ShowsCorner(bool artwork, bool compact, double room, string type) =>
        artwork && !compact && room > 0
        && type is EmbyItemType.Movie or EmbyItemType.Series or EmbyItemType.Episode;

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
    /// 头图左边那张封面（<see cref="StillBox"/> 画的那张）这一档版面要不要画 —— 紧凑版式（<paramref name="compact"/>）
    /// 下一律不画，四种页面同一个答案。
    /// <para>
    /// 单列版式里那一叠（片名、徽标、按键、文件选项）自己就占满了第一屏，左边再钉一张竖海报只是把下面的东西
    /// 往下推一截；而画面条铺的常常就是同一部剧的图，竖着再说一遍。从前这句话按条目类型分档（2026-09-12 一天
    /// 四句：早上把「紧凑版式不画海报」整个作废、中午「剧页面和集页面窄窗口下不用显示封面」点走剧和集两页、
    /// 傍晚「集页面的封面留着」把集页还回来、再一句「电影页面窄窗口也要隐藏左上角的封面」把电影页收了回去，
    /// 最后落在「剧、电影两页不画，季、集照旧」）—— 2026-10-13 一句「窄窗口下不要封面」把那条按页分的规矩整个
    /// 作废：季、集两页也不画了，<c>type</c> 这个自变量随之退役。
    /// </para>
    /// <para>
    /// 宽版式照旧画（<see cref="IsCompact"/> 对 0 是 false，第一次布局量到宽之前也算宽）。图解出来没有不在这句话
    /// 的范围里（那是 <c>DetailViewModel.StillVisibility</c> 的另一半），这里只回答「这一档版面要不要它」。取图那
    /// 一头也不看它（<c>StillDecodeWidth</c> 照旧取）：窗口从窄拉宽跨过 <see cref="CompactFloor"/> 的那一下答案从
    /// 不要翻成要，图已经在手，封面就地回来，不用再等一趟往返。
    /// </para>
    /// </summary>
    /// <param name="compact">这一页这次走不走紧凑版式（<see cref="IsCompact"/>）。</param>
    public static bool ShowsStill(bool compact) => !compact;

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

    /// <summary>
    /// 紧凑版式里头图那一格有多高，分两档 —— 判据是「有没有画面可铺」（<paramref name="artwork"/>）。
    /// <list type="bullet">
    /// <item>有：画面条按「页宽 × 高宽比」给（宽 600 的页面上一张 16:9 就是 337 高），但至少要站得下片名那一叠
    /// （<paramref name="contentRoom"/>，实测进来的）：比画面条还高的那一叠在底对齐的摆法里会从带子里冒出去。
    /// 画面条比那一叠矮的时候带子就地长高，背景那张图铺满带子（<see cref="PictureHeight"/> 的带子那一档），
    /// 画面上下多裁一点 —— 挤的是画面，不是字。</item>
    /// <item>没有：带子就是那一叠要的高（<see cref="EpisodeHeight"/>），一像素不多。从前它写死
    /// <see cref="PlainHeight"/>，而屏上就是「窄窗口时候上方有大片空位」（2026-09-12）：底对齐的那一叠头上空着
    /// 一百多像素。画面条和那一叠取大在有画面的时候是对的（高出来的是画面），没有画面的时候就是把空气算成了
    /// 内容。集页 2026-10-13 起也走有画面那一档了（「再给集页面的窄窗口加背景图」）：那一页的宽版式照旧不铺
    /// 背景图，紧凑版式铺。</item>
    /// </list>
    /// </summary>
    /// <param name="pageWidth">这一页有多宽。</param>
    /// <param name="heightRatio">背景那张位图的高 ÷ 宽（16:9 是 0.5625），解出来后由视图模型送来。</param>
    /// <param name="contentRoom">片名那一叠连海报、带子上下留白实测要占多高（<c>DetailViewModel.HeroRoom</c>）。</param>
    /// <param name="artwork">
    /// 这一页背后有没有那张图 —— 同 <see cref="BackdropShown"/> 那一头的判据（<c>DetailViewModel.HeroArt</c>），
    /// 不是「位图解出来了没有」。
    /// </param>
    public static double CompactHeight(double pageWidth, double heightRatio, double contentRoom, bool artwork)
    {
        if (!artwork) return EpisodeHeight(contentRoom);

        var strip = SaneRatio(heightRatio) ? Math.Max(pageWidth, 0) * heightRatio : 0;
        return Math.Max(Math.Max(strip, contentRoom), 0);
    }

    /// <summary>
    /// 背景那一张这一次画多高 —— 「窗口收窄时背景图要等比例缩放」。
    /// <para>
    /// 从前它是一支铺满整层的 <c>ImageBrush</c>（UniformToFill，钉在视口上）：窗口越窄，按高撑满的那张被裁得
    /// 越狠，图「人不动、衣裳在缩」—— 屏上是越窄越放大。现在它画在一个跟宽走的高度的盒子里：宽的窗口上这个
    /// 高被视口封顶，照旧铺满第一屏；窄到「页宽 × 图的高宽比」够不着视口之后，盒高就跟着页宽走 —— 整张图等比
    /// 缩小、一像素不裁，盒子底下多出来的那一段交给压暗的尾部，参考图上正是这个样子。
    /// </para>
    /// <para>
    /// 至少垫住带子（<paramref name="bandHeight"/>）：罩子画在带子里，画面条比带子矮的时候罩子的下半就站在
    /// 空底上 —— 至少垫住它，挤的才是画面而不是字。视口还没量到（0，第一次布局之前）不封顶，先按等比那条给。
    /// </para>
    /// </summary>
    /// <param name="pageWidth">这一页有多宽。</param>
    /// <param name="heightRatio">背景那张位图的高 ÷ 宽；不成话（没解出来、或是 0）就按 16:9（0.5625）兜底。</param>
    /// <param name="viewport">页面可视区的高；0 是「还没量」。</param>
    /// <param name="bandHeight">头图那一格这一次的高 —— 画面条的下限。</param>
    public static double PictureHeight(double pageWidth, double heightRatio, double viewport, double bandHeight)
    {
        var ratio = SaneRatio(heightRatio) ? heightRatio : 9d / 16;
        var height = Math.Max(Math.Max(bandHeight, Math.Max(pageWidth, 0) * ratio), 0);
        return viewport > 0 ? Math.Min(viewport, height) : height;
    }

    private static bool SaneRatio(double value) => double.IsFinite(value) && value > 0;

    /// <summary>
    /// 背景那一张这次被裁掉多少 —— 0..1，只在「铺满」那一档非零（<see cref="PictureHeight"/> 被视口封顶、
    /// 图按宽撑满、底部被裁掉的那一档），画面条那一档整张图都看得见，给 0。
    /// <para>
    /// 「当窗口拉宽导致背景图下方被裁切的时候，触发背景图模糊，裁切越多越模糊」（2026-09-12）的自变量：
    /// 拉宽让「页宽 × 高宽比」长过视口，图按宽撑满、顶部对齐，裁掉的全在下方；裁掉的占比就是 1 − 画面条高 ÷
    /// 视口。它喂 <see cref="BackdropBlur.CropRadius"/>（基础半径 + 占比 × 加量，量化成档）。
    /// </para>
    /// </summary>
    /// <param name="pageWidth">这一页有多宽。</param>
    /// <param name="heightRatio">背景那张位图的高 ÷ 宽，同 <see cref="PictureHeight"/>。</param>
    /// <param name="viewport">页面可视区的高；0 是「还没量」。</param>
    public static double PictureCrop(double pageWidth, double heightRatio, double viewport)
    {
        if (viewport <= 0) return 0;

        var ratio = SaneRatio(heightRatio) ? heightRatio : 9d / 16;
        var natural = Math.Max(pageWidth, 0) * ratio;

        return natural <= viewport ? 0 : Math.Clamp(1 - viewport / natural, 0, 1);
    }

    /// <summary>
    /// 头图下面那整段至少要多高 —— 「滑到下面不用显示背景了，五颜六色的太丑了」。
    /// <para>
    /// 背景那一层铺满整个窗口并且固定不动，所以底下这一整段必须至少补满视口减掉头图后的空间。没有剧照的那一档
    /// 靠的就是这个下限：页面把它给 BodyRegion，上面先由 HeroTail 占掉音轨和剧情说明的实高，星号行再把剩余高度
    /// 交给不透明 BodySheet，于是短页面的纸面下沿仍然落到窗口底。
    /// </para>
    /// <para>
    /// 有剧照的那一档不再把富余高度交给纸，而是交给尾部（<see cref="TailHeight"/> 就是拿这一支算的），理由在
    /// 那一段上：纸的上沿一进第一屏就是一块盖住剧照的板子。这一支于是有两个用处 —— 那一档的下限，和「富余多少」
    /// 这个数本身。
    /// </para>
    /// <para>
    /// 视口是 0 的那一下是第一次布局之前，那时候量出来的不是「窗口很矮」而是「还没量」，给 0：撑不出高来的
    /// 一版会在第一帧留一格空白，而这个值随后一定会再来一次（<c>DetailPage.OnBodySizeChanged</c>）。
    /// </para>
    /// </summary>
    /// <param name="viewport">页面可视区的高，也就是滚动视图自己的高。</param>
    /// <param name="heroHeight">头图那一格这一次真正的高（<see cref="Height"/> 或 <see cref="EpisodeHeight"/>）。</param>
    public static double BodyHeight(double viewport, double heroHeight) =>
        viewport <= 0 ? 0 : Math.Max(0, Math.Round(viewport) - heroHeight);

    /// <inheritdoc cref="TailHeight(double, double, bool, double, double)"/>
    /// <remarks>
    /// 画面铺满第一屏的那一档（<paramref name="pictureBottom"/> = <paramref name="viewport"/>）：老规矩原样，
    /// 旧调用和老测试走的都是它。精确的下沿其实是视口减掉标题栏加面包屑那一截（画面盒顶在窗口上沿，见
    /// 五参版本 <paramref name="pictureBottom"/> 的说明）—— 这一个重载只为老测试留着，屏上走的是五参那一个。
    /// </remarks>
    public static double TailHeight(double viewport, double heroHeight, bool artwork, double paperLine) =>
        TailHeight(viewport, heroHeight, artwork, paperLine, viewport);

    /// <summary>
    /// 头图底下那段压暗的尾部至多撑多高 —— 「下方的媒体信息等，要往下滑才能看到」加上「拉大或拉小窗口会导致
    /// 背景图被遮挡」。
    /// <para>
    /// 两句话是同一处：正文那张纸不透明，它的上沿一落进第一屏就是一块盖在剧照上的板子，而它从前落在哪儿只由
    /// 内容定 —— 带子那 460 加上音轨和剧情说明实测的高，跟窗口一点关系没有。于是同一个条目在不同窗口上盖掉的
    /// 量完全不同：1280 宽的窗口上那道边正好落在视口下沿外面（屏上看不见），拉到 1760 宽就有三百像素的纸浮在
    /// 剧照上，而拖的过程里它一直在动。<em>纸的上沿该由视口定，不该由内容定。</em>
    /// </para>
    /// <para>
    /// 富余的高度给尾部而不给纸（<see cref="BodyHeight"/> 那一版给的是纸）：尾部里那一叠是顶对齐的，撑高它只是
    /// 在剧情说明底下多出一段同色的画面 —— 音轨和剧情说明一个像素都不动，那道明暗分界照旧贴在剧情说明下沿；撑高
    /// 纸是把那道不透明的边往上提，也就是这一条要修的东西。撑出来的那一段和罩子末端同色（<see cref="ScrimCeiling"/>），
    /// 所以第一屏下半截仍然透着剧照，不是一块黑。
    /// </para>
    /// <para>
    /// 「透着剧照」以画面的下沿为界（<see cref="PictureHeight"/>）：背景改成等比缩放之后，画面条底下已经没有
    /// 画面，尾部再往下撑就只是一段空黑 —— 中间一大块空位、纸面和货架被压到老下面去（2026-09-12 他指着的
    /// 那张截图）。所以这一版多了第三道上限：尾部至多撑到画面的下沿，底下的空当交给正文的内容自动补上。画面
    /// 铺满第一屏的那一档这道上限就是第一屏本身，版面一像素不动（无参那个重载就是它，老测试走的也是它）。
    /// </para>
    /// <para>
    /// 没有剧照的条目上给 0，那一档照旧走 <see cref="BodyHeight"/>：背后没有图可露，撑起来的只是一段空黑，而
    /// 媒体信息 却要多滚一屏才看得到。
    /// </para>
    /// <para>
    /// 撑<em>多少</em>是这一处来回最多的地方，最后钉在用户的两句话上（2026-09-05）：「窗口大于1600*900后开始
    /// 显示下方的黑边，小于1600*900时海报占满整个窗口」，加上分界跟显示器走——「显示器分别为4k时设定为1920×1080
    /// 2k时1600×900 1080p时1366×768」。尾部一直撑到把第一屏补满为止，但纸面的上沿最深走到
    /// <paramref name="paperLine"/> 那条线为止（阈值窗口高换算成视口，见 <see cref="PaperLineFor"/>）—— 线以内
    /// 四种页面都是「画面铺满第一屏」，过了线纸面带着下一节的内容一像素一像素地回来。带子矮的
    /// 页面（集页）和带子高的页面（电影页）由此在同一个窗口上给出同一个答案：纸面的位置只看这条线，不看带子
    /// 多高、内容多长。
    /// </para>
    /// <para>
    /// 另一句是「不许跳」—— 「拉大窗口之后下面突然冒出一大截」：所以这里只有 <c>Math.Min</c>，没有台阶。
    /// 纸的上沿就是「带子加封了顶的尾部」，窗口每高一像素它就多露一像素，从 0 开始长。上一版在这儿留了一道
    /// 120 的门槛（露不够那么多就当封顶不存在、整屏归剧照），本意是别露出「一条几乎什么都没有的暗带」，可屏上
    /// 的样子是拖窗口拖到某一下，底下那一叠<em>整块冒出来</em>。宁可在某几个尺寸上先露出纸的上边那一条，也不要
    /// 那一下跳 —— 拖窗口的人看得见的是变化，不是某一个尺寸下的定格。
    /// </para>
    /// </summary>
    /// <param name="viewport">同 <see cref="BodyHeight"/>。</param>
    /// <param name="heroHeight">同 <see cref="BodyHeight"/>。</param>
    /// <param name="artwork">同 <see cref="TailHeight(double, double, bool, double)"/>：服务器上有没有那张图。</param>
    /// <param name="paperLine">
    /// 纸面上沿的线，视口坐标 —— 阈值窗口的高（<see cref="PaperLineFor"/>）减掉标题栏加面包屑那截，由页面量好
    /// 传进来。0 是「显示器还没读到」：不撑，纸面回到由内容定的位置，等线到了再来。
    /// </param>
    /// <param name="pictureBottom">
    /// 背景那一张的下沿，滚动内容的坐标 —— 画面盒顶在窗口的上沿（<c>DetailPage.LiftBackdrop</c>），折算要拿
    /// <see cref="PictureHeight"/> 减掉标题栏加面包屑那一截；直接用盒高，尾部就永远多撑出一截标题栏高的空黑
    /// （「黑色渐变下方不要留太大的空位」，2026-09-13）。尾部是「压暗的画面」，画面条以下没有画面可压，撑过去
    /// 就是空位。
    /// </param>
    public static double TailHeight(
        double viewport, double heroHeight, bool artwork, double paperLine, double pictureBottom) =>
        artwork && paperLine > 0
            ? Math.Max(0, Math.Round(Math.Min(
                Math.Min(BodyHeight(viewport, heroHeight), Math.Max(0, paperLine - heroHeight)),
                Math.Max(0, pictureBottom - heroHeight))))
            : 0;

    /// <summary>
    /// 沉浸版式（<see cref="Immersive"/>）下的尾部高：不撑第一屏，内容多高就是多高 —— 下方组件因此紧跟着
    /// 剧情说明站，而不是被推到第一屏的下沿。还原那一档原样交给五参版本，一个数都不改。
    /// </summary>
    /// <param name="viewport">同 <see cref="BodyHeight"/>。</param>
    /// <param name="heroHeight">同 <see cref="BodyHeight"/>。</param>
    /// <param name="artwork">同五参版本。</param>
    /// <param name="paperLine">同五参版本。</param>
    /// <param name="pictureBottom">同五参版本。</param>
    /// <param name="immersive">这一页这一刻走不走沉浸版式（<see cref="Immersive"/>）。</param>
    public static double TailHeight(
        double viewport, double heroHeight, bool artwork, double paperLine, double pictureBottom,
        bool immersive) =>
        immersive ? 0 : TailHeight(viewport, heroHeight, artwork, paperLine, pictureBottom);

    /// <summary>
    /// 「剩余 x 分钟」那一行到剧情说明之间至少留的空 ——「接到 剩余18分钟下面（多留点空位）」（2026-11-02）。
    /// <para>
    /// 同一天再一句「不要固定间距，以封面下沿为准」之后，它只是兜底：封面画出来时说明的第一行跟随封面的下沿
    /// （见 <see cref="TailPull"/>），只有封面下沿离那一行比这个数还近（或者没有封面）时才用它撑开。
    /// </para>
    /// </summary>
    public const double OverviewMinGap = 32 + OverviewExtraGap;

    /// <summary>集页剧情说明上方增加的留白；封面下沿与播放进度两种定位都多让 8（2026-11-05 用户令）。</summary>
    public const double OverviewExtraGap = 8;

    /// <summary>
    /// 集页那块板最后给圆角留的收尾高度（尾部那一段最下面一格）。
    /// <para>
    /// 板底那两个圆角是 16，要画出来就得在字底下真的留出 16 的板面 —— 说明被提上去之后（<see
    /// cref="TailPull"/>）尾部自己的高可能收成一截都没有，那时候屏上看到的是一块直角的板。收尾格吃住的正是
    /// 这一档：说明自己只留 8，<c>8 + 16 = 24</c> 就是用户 2026-11-02 那句「自动剪裁下方空位（留点空位）」
    /// 里的「一点空位」。
    /// </para>
    /// </summary>
    public const double CardTailGap = 16;

    /// <summary>
    /// 集页宽版式：尾部那一段为了让剧情说明的第一行落到该落的地方，要往上提多少 —— <c>TailContent</c> 的负上边距，
    /// 0 表示不提。
    /// <para>
    /// 集页的带高按「封面和片名那一叠取大」给（<see cref="EpisodeHeight"/>）。封面高过那一叠时，多出来的那一截落在
    /// 带子底下、片名那一栏以外的左侧；剧情说明原本接在带子下沿之后，于是它离「剩余 x 分钟」隔着一整截空气
    /// （2026-11-02 用户圈出来的那块红框）。提的量让剧情说明的第一行跟随<em>封面下沿</em>
    /// （2026-11-02 同日：「不要固定间距，以封面下沿为准」，2026-11-05 再往下留 8）；封面下沿离「剩余 x 分钟」比
    /// <paramref name="minGap"/> 还近、或者没有封面时，才退回那一行底下 <paramref name="minGap"/> 处。
    /// 多出来的那一截由尾部负的上边距吃掉，尾部自己的高随之少同样多，纸面／板底跟着内容收
    /// （「自动剪裁下方空位」）。
    /// </para>
    /// <para>
    /// 只算宽版式集页（调用方判）；<paramref name="stackRoom"/> 是 0（还没量到那一叠）时给 0 —— 第一拍按原版面布，
    /// 量到之后再来一次，不拿一个猜的数把内容提上去。要的空比尾部自己那几道上边距还大时也不倒着提。
    /// </para>
    /// </summary>
    /// <param name="heroHeight">带子的高（<see cref="EpisodeHeight"/> 那个数）。</param>
    /// <param name="heroInsetTop">带子上沿到内容之间的留白（<c>DetailViewModel.HeroInset.Top</c>）。</param>
    /// <param name="stackRoom">片名那一叠实测的高（<c>DetailViewModel.StackRoom</c>）。</param>
    /// <param name="tailInsetTop">尾部那一段自己的上留白（<c>DetailViewModel.TailInset.Top</c>）。</param>
    /// <param name="panelPaddingTop">剧情说明那一块自己的上内边距（<c>DetailViewModel.OverviewPanelPadding.Top</c>）。</param>
    /// <param name="minGap">封面下沿不够低（或没有封面）时，「剩余 x 分钟」到说明第一行至少留的空。</param>
    /// <param name="coverBottom">
    /// 左侧封面的下沿离带子上沿多远，由页面实测（<c>DetailViewModel.CoverBottom</c>）；没有封面时传 0。
    /// </param>
    public static double TailPull(
        double heroHeight,
        double heroInsetTop,
        double stackRoom,
        double tailInsetTop,
        double panelPaddingTop,
        double minGap,
        double coverBottom)
    {
        if (!(heroHeight > 0) || !(stackRoom > 0) || !(minGap >= 0)) return 0;

        // 说明的第一行（带顶 − 提量 + 尾部与面板的上留白）要落的 y。有封面时以封面下沿为准，只有它比
        // 「那一叠底下 minGap」还高时才退到后者 —— 封面矮过那一叠时第一行本来就在封面下面，不能反过来倒挂。
        var stackBottom = Math.Max(0, heroInsetTop) + stackRoom;
        var target = Math.Max(stackBottom + minGap, coverBottom > 0 ? coverBottom + OverviewExtraGap : 0);
        var inset = Math.Max(0, tailInsetTop) + Math.Max(0, panelPaddingTop);

        return Math.Max(0, heroHeight + inset - target);
    }

    /// <summary>
    /// 纸面上沿那条线对应的<em>窗口</em>高，跟着显示器走 —— 用户原话（2026-09-05）：「显示器分别为4k时设定为
    /// 1920×1080 2k时1600×900 1080p时1366×768」，接在他前一句「窗口大于1600*900后开始显示下方的黑边，
    /// 小于1600*900时海报占满整个窗口」后面。判的是<em>显示器</em>（这张屏有多大），给的是<em>窗口</em>
    /// （黑边从多高的窗口开始回来）：4K（屏高 ≥ 2000：2160、2880）→ 1080，2K（屏高 ≥ 1300：1440，带鱼屏
    /// 3440×1440 一并落这儿）→ 900，其余（1080p 一类：1080、1200、768）→ 768。
    /// <para>
    /// 宽度不参与：黑边是竖着的事，同一条线上 3440×1440 的带鱼屏和 2560×1440 一个答案。0（显示器读不到）就是 0，
    /// 调用方那一线不撑 —— 纸面回到由内容定的位置，等下一次量到了再来。
    /// </para>
    /// <para>
    /// 换算成视口（减掉标题栏加面包屑那截，自检量出来 68 上下）是页面的事：那截高度跟着主题字号和面包屑的显隐
    /// 走，Core 里没有一个能读到它的地方。这条线同时就是「下面越改空位越大」的封顶：剧情说明（集页是集带）底下
    /// 那段透着画面的暗区最长是「线 − 带子 − 内容高」，窗口再高也是这个数，多出来的全归纸 —— 8 月在 1974×1082
    /// 上圈过的三百像素空画面就是「撑满整个视口」的写法，这条线把它限死了。
    /// </para>
    /// </summary>
    /// <param name="monitorWidth">窗口所在显示器的像素宽（<c>HostWindow.MonitorSize</c>）。</param>
    /// <param name="monitorHeight">同上，像素高。</param>
    public static double PaperLineFor(int monitorWidth, int monitorHeight)
    {
        if (monitorHeight >= 2000) return 1080;
        if (monitorHeight >= 1300) return 900;
        return monitorHeight > 0 ? 768 : 0;
    }

    /// <summary>
    /// 正文那张纸自己至少要多高 —— 一整屏。
    /// <para>
    /// 有了 <see cref="TailHeight"/> 就必须有这一条：滚到底的那一屏只能有纸（还是「滑到下面不用显示背景了」），
    /// 而纸不再接在尾部的内容后面、跟它合起来正好一屏，它现在从第一屏的下沿起（封顶那一档从更早一点起）。
    /// 纸自己的内容凑不满一屏的条目（没有单集、相似也寥寥的电影）就靠这个下限补上 —— 少了它，滚到底的屏幕上沿
    /// 会漏出一截压暗的剧照。
    /// </para>
    /// <para>
    /// 和 <see cref="PaperLineFor"/> 无关：那条线只改「纸从哪儿开始」，不改「滚到底那一屏必须全是纸」，而后者要
    /// 的正好是一屏。
    /// </para>
    /// </summary>
    /// <param name="viewport">同 <see cref="BodyHeight"/>。</param>
    /// <param name="artwork">同 <see cref="TailHeight"/>：没有剧照的那一档不撑尾部，也就不用撑纸。</param>
    public static double PaperHeight(double viewport, bool artwork) =>
        !artwork || viewport <= 0 ? 0 : Math.Round(viewport);

    /// <summary>
    /// 沉浸版式（<see cref="Immersive"/>）下的纸面下限：0 —— 不再要求纸自己站满一屏。那一档纸本来就透明，
    /// 「滚到底那一屏全是纸」不再是一条要守的规矩；多出来的整屏只是一段没有内容的滚动余量。
    /// </summary>
    /// <param name="viewport">同 <see cref="PaperHeight(double, bool)"/>。</param>
    /// <param name="artwork">同上。</param>
    /// <param name="immersive">这一页这一刻走不走沉浸版式（<see cref="Immersive"/>）。</param>
    public static double PaperHeight(double viewport, bool artwork, bool immersive) =>
        immersive ? 0 : PaperHeight(viewport, artwork);

    /// <summary>
    /// 头图底下那道渐深的罩子：它坐在带子的下沿，上面留 <see cref="ScrimInset"/>，自己高
    /// <see cref="ScrimSpan"/>（最高 <see cref="ScrimHeight"/>），五个停点各说「走了这道罩子的百分之几」和
    /// 「那儿有多黑」。
    /// <para>
    /// 屏上那支画刷就是拿这张表生成的（<c>DetailPage.PaintScrim</c>）—— 从前 DetailPage.xaml 里另写了一份
    /// 同样的五个停点，一份看得见、一份算得出，改一份忘另一份就是标题条上接出一道横缝。现在只有这一份。
    /// 自检照旧拿元素上真正的那几个停点跟这张表对一遍（<c>DetailPage.WashRead</c>）：生成这件事本身也会坏 ——
    /// 画刷没赋上、方向画反、被样式盖掉，都得有人看着。
    /// </para>
    /// </summary>
    public const double ScrimInset = 20;

    /// <inheritdoc cref="ScrimInset"/>
    /// <remarks>
    /// 上限，不是定值：要垫的是海报、片名和那排键那一叠东西，而那一叠多高跟窗口没关系。电影、剧、季那档
    /// 带子常态 352（<see cref="WideHeight"/>：海报 300 加两道边），罩子由 <see cref="ScrimSpan"/> 收成 332
    /// 正好坐满；窗口窄下来时留白收到最紧，带子 328、罩子 308，一并跟着收。上限 440 只在更高的带子上咬合
    /// （那一叠长过海报的时候，和集页按那一叠实测给的那一档，见 <see cref="EpisodeHeight"/>，片名折行时会高过
    /// 440）—— 罩子比带子还高就会从带子的上沿溢出去，屏上是顶边突然暗一档，而标题条那层洗照着另一套坐标算，
    /// 两边就错开。
    /// </remarks>
    public const double ScrimHeight = 440;

    /// <summary>
    /// 这一格里那道罩子真正有多高：坐在带子的下沿，上面留 <see cref="ScrimInset"/>，最高
    /// <see cref="ScrimHeight"/>。带子和罩子的高一旦各说各话，标题条上那道横缝就回来了（见
    /// <see cref="TopWash"/>），所以屏上那一块和算浓度的这一支读的是同一个函数。
    /// </summary>
    /// <param name="bandHeight">头图那一格这一次的高；0 或负数当「还没量」，按 <see cref="ScrimHeight"/> 给。</param>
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
    /// 五个停点。曲线比等比缩放更陡、末段几乎放平：片名、读数和那排键都落在带子下面那三分之一里，所以浓度
    /// 要在它们头上就爬够（0.62 处已经到 0xAA），而最后那 38% 只走 0xAA→0xB8 —— 末端的斜率接近零，接上那块
    /// 同色的尾部时连一道折角都看不出来。
    /// <para>
    /// 公开是为了让屏上那支画刷直接由它生成，见 <see cref="ScrimInset"/> 上那一段。<c>Along</c> 是「走了这道
    /// 罩子的百分之几」，正好就是渐变停点的 <c>Offset</c>；<c>Alpha</c> 配上 <see cref="ScrimInk"/> 就是那一
    /// 档的颜色。
    /// </para>
    /// </summary>
    public static IReadOnlyList<(double Along, byte Alpha)> ScrimStops { get; } =
        [(0, 0x00), (0.14, 0x40), (0.34, 0x7A), (0.62, 0xAA), (1, ScrimCeiling)];

    /// <summary>
    /// 罩子那支墨的底色。停点之间变的只有 alpha，RGB 全程是这一个。
    /// <para>
    /// 和主题里那支 <c>UiTheme.Scrim</c> 同色，但不是同一件事，所以没有共用一个来源：那一支跟着主题深浅换
    /// alpha，这一支不换 —— 它压的是一张剧照，剧照不会因为用户挑了浅色主题就变亮，白墨的字也照旧压在它上面。
    /// </para>
    /// </summary>
    public static ThemeColor ScrimInk { get; } = ThemeColor.Parse("#0C0E11");

    /// <summary>
    /// 标题栏那一条上要压多浓 —— 0 是不压，<see cref="ScrimCeiling"/>／255 是头图罩子已经走到最浓的末端。
    /// <para>
    /// 为什么要洗：那张剧照和它顶上那层罩子是钉在窗口上的（<c>DetailPage.LiftBackdrop</c>），而这道渐深的罩子
    /// 跟着内容滚。于是滚到一半时，罩子在视口上沿那一行的浓度就成了一道横线：线上面只有剧照，线下面是剧照加
    /// 这么浓的罩子 —— 「一往下拉颜色就不一样了」。这个函数给的就是那一行的浓度，页面把同样浓的 HeroTail
    /// 黑色压到线上面，线两边就一样深。
    /// </para>
    /// <para>
    /// 曲线是罩子自己的曲线，不是另编的一条：<paramref name="offset"/> 就是视口上沿在内容里的位置，所以
    /// <c>TopWash(offset)</c> 读的正是罩子在那一行的 alpha。滚过一格带子之后浓度停在 <see cref="ScrimCeiling"/>，
    /// 接下来经过的是同一档浓度的 HeroTail —— 两边都还透着那张固定的剧照，所以那一行照旧看不出来；正文纸面何时
    /// 到达由 <see cref="PaperCover"/> 另算，不能再把这两个阶段混成一个数。
    /// </para>
    /// </summary>
    /// <param name="offset">页面滚到哪儿了（滚动视图的竖向偏移，也就是视口上沿在内容里的位置）。</param>
    /// <param name="artwork">同 <see cref="Height"/>：服务器上有没有那张图。没有图就没有那道罩子，也就不用洗。</param>
    public static double TopWash(double offset, bool artwork) => TopWash(offset, artwork, ArtHeight);

    /// <inheritdoc cref="TopWash(double, bool)"/>
    /// <param name="offset">同上。</param>
    /// <param name="artwork">同上。</param>
    /// <param name="bandHeight">
    /// 头图那一格这一次的高。集页那一格按里面那一叠实测给（<see cref="EpisodeHeight"/>），电影、剧、季
    /// 走 <see cref="WideHeight"/>（常态 352），罩子跟着收（<see cref="ScrimSpan"/>），这条曲线也就得按
    /// 收完的那一块算 —— 不传的那个重载按 <see cref="ArtHeight"/> 兜底，那是老调用和老测试走的。
    /// </param>
    public static double TopWash(double offset, bool artwork, double bandHeight)
    {
        if (!artwork) return 0;

        var band = bandHeight > 0 ? bandHeight : ArtHeight;
        var span = ScrimSpan(band);
        var top = band - span;
        var y = Math.Clamp(offset, 0, band);
        var fromY = 0d;
        var fromValue = 0d;

        foreach (var (along, alpha) in ScrimStops)
        {
            var at = top + (along * span);
            var value = alpha / 255d;

            // 第一个停点在罩子的上沿上而不是 0 上：那条线以上没有罩子，那一段是平的 0。
            if (y <= at) return at <= fromY ? value : fromValue + ((value - fromValue) * (y - fromY) / (at - fromY));

            (fromY, fromValue) = (at, value);
        }

        return ScrimCeiling / 255d;
    }

    /// <summary>
    /// 真正正文纸面覆盖标题栏的比例。纸面上沿刚到标题栏底边时是 0，继续上滚一个标题栏高度后是 1；中间值
    /// 直接给页面那支黑色/纸色硬边渐变使用。
    /// </summary>
    /// <param name="offset">页面当前滚动位置。</param>
    /// <param name="paperTop">正文纸面在滚动内容里的真实纵坐标。</param>
    /// <param name="titleHeight">标题栏与面包屑合起来、由 TitleWash 覆盖的实际高度。</param>
    public static double PaperCover(double offset, double paperTop, double titleHeight)
    {
        if (offset <= paperTop) return 0;
        if (titleHeight <= 0) return 1;
        return Math.Clamp((offset - paperTop) / titleHeight, 0, 1);
    }

    /// <summary>
    /// 正文纸面覆盖到这么多时，标题栏那行字该不该换回主题自己的墨。
    /// <para>
    /// 压在剧照和黑色 HeroTail 上都用固定浅墨（<c>EgOnScrimBrush</c>）；浅色主题那张纸盖上来之后，白字会
    /// 消失，所以这件事只跟纸面覆盖比例翻，不能再跟头图罩子的浓度翻。
    /// </para>
    /// <para>
    /// 两个门槛而不是一个：一条线上翻墨，指针在那条线附近轻轻一滚就会来回跳。往上要洗到 0.75（标题条这时候
    /// 基本上就是纸的颜色了），退回去要跌到 0.6 以下。
    /// </para>
    /// </summary>
    /// <param name="wash">正文纸面现在覆盖多少，<see cref="PaperCover"/> 给的那个数。</param>
    /// <param name="washed">上一次算出来的结果 —— 回差的那一半，没有它就只是一条线。</param>
    public static bool WashedOver(double wash, bool washed) => wash >= (washed ? 0.60 : 0.75);
}
