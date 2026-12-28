using Momoka.MoviePilot;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

/// <summary>
/// 订阅墙里的一张宽背景卡片。画法参照 <see cref="MoviePilotSubscriptionPoster"/>：Card 一换就无条件发起图片请求
/// （容器回收时 Loaded/Unloaded 不可信，权威信号是 Card 变更），其余视觉全部 x:Bind OneWay 跟着卡片走。
/// 整卡的打开／选择由宿主 ListView 的 ItemClick 接，这里只抛出更多键与图片请求两个事件。
/// </summary>
public sealed partial class MoviePilotSubscriptionWallCard : UserControl
{
    public static readonly DependencyProperty CardProperty = DependencyProperty.Register(nameof(Card),
        typeof(MoviePilotSubscriptionCard), typeof(MoviePilotSubscriptionWallCard), new PropertyMetadata(null, OnCardChanged));

    private MoviePilotSubscriptionCard? _observed;
    private bool _pending;

    public MoviePilotSubscriptionWallCard()
    {
        InitializeComponent();
        Loaded += (_, _) => Observe(Card);
        Unloaded += (_, _) => Observe(null);
    }

    public MoviePilotSubscriptionCard? Card
    {
        get => (MoviePilotSubscriptionCard?)GetValue(CardProperty);
        set => SetValue(CardProperty, value);
    }

    /// <summary>更多键（订阅管理菜单）。sender 是本卡片，宿主从 <see cref="Card"/> 取订阅。</summary>
    public event EventHandler? MenuRequested;
    /// <summary>容器换卡即发起：宿主据此加载海报、底图与订阅人头像。</summary>
    public event EventHandler? ImageRequested;

    // 菜单定位跟着触发按钮，不能把整张宽卡当成目标。
    internal FrameworkElement MenuAnchor => CardMore;

    private static void OnCardChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var card = (MoviePilotSubscriptionWallCard)sender;
        if (card.IsLoaded) card.Observe(card.Card);
        // 换卡只有一个含义：这个容器要显示这条订阅了。无条件发起，不依赖 Loaded（回收容器不会再补 Loaded）。
        if (card.Card is not null) card.ImageRequested?.Invoke(card, EventArgs.Empty);
    }

    // 只给同一张可见卡从排队或搜索转到已提交的那一刻加动效，回收、重挂和轮询回填均静态显示。
    private void Observe(MoviePilotSubscriptionCard? card)
    {
        if (ReferenceEquals(_observed, card)) return;
        HomeMotion.Stop(SubmittedMark);
        if (_observed is not null) _observed.PropertyChanged -= OnExecutionChanged;
        _observed = card;
        _pending = card?.ExecutionTone is MoviePilotExecutionTone.Primary or MoviePilotExecutionTone.Info;
        if (card is not null) card.PropertyChanged += OnExecutionChanged;
    }

    private void OnExecutionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(MoviePilotSubscriptionCard.ExecutionTone) || _observed is not { } card
            || !ReferenceEquals(sender, card)) return;
        if (_pending && card.ExecutionTone == MoviePilotExecutionTone.Success)
            HomeMotion.Reveal(SubmittedMark, 0, 180, 3);
        else HomeMotion.Stop(SubmittedMark);
        _pending = card.ExecutionTone is MoviePilotExecutionTone.Primary or MoviePilotExecutionTone.Info;
    }

    private Visibility SubmittedVisible(MoviePilotExecutionTone tone) => MoviePilotWallUi.Show(tone == MoviePilotExecutionTone.Success);

    private void OnMore(object sender, RoutedEventArgs e) => MenuRequested?.Invoke(this, EventArgs.Empty);

    // 只选样式。颜色仍由 ThemeResource 跟踪，切换系统高对比度时无需等待下一次执行状态变化。
    private Style StateStyle(MoviePilotExecutionTone tone) => (Style)Application.Current.Resources[tone switch
    {
        MoviePilotExecutionTone.Info => "EgMediaInfoStyle",
        MoviePilotExecutionTone.Primary or MoviePilotExecutionTone.Success => "EgMediaAccentStyle",
        MoviePilotExecutionTone.Error => "EgMediaDangerStyle",
        MoviePilotExecutionTone.Warning => "EgMediaWarningStyle",
        _ => "EgMediaCaptionSecondaryStyle"
    }];

    private Visibility VisibleWhen(bool value) => MoviePilotWallUi.Show(value);
    private Visibility SelectedVisible(bool selected, bool batch) => MoviePilotWallUi.Show(batch && selected);
    private Visibility MoreVisible(bool batch) => MoviePilotWallUi.Show(!batch);
    private Visibility BestVersionVisible(bool bestVersion) => MoviePilotWallUi.Show(bestVersion);
    private Visibility UpdatedVisible(Visibility state, Visibility updated) =>
        state == Visibility.Visible ? Visibility.Collapsed : updated;
    private string SelectionGlyph(bool selected) => selected ? "\uE73E" : "\uE739";
}
