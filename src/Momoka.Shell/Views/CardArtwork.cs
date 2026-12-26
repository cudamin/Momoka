using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// 给原生 Image 接上 CardItem 的图片需求，不额外包一层卡片控件。
/// 数据绑定只负责显示 RowPoster；容器进树、换项和回收负责领取、读取与释放。
/// </summary>
public static class CardArtwork
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.RegisterAttached(
        "Item", typeof(CardItem), typeof(CardArtwork), new PropertyMetadata(null, OnItemChanged));
    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(State), typeof(CardArtwork), new PropertyMetadata(null));
    private static readonly DependencyProperty RealizedProperty = DependencyProperty.RegisterAttached(
        "Realized", typeof(bool), typeof(CardArtwork), new PropertyMetadata(true, OnRealizedChanged));
    private static readonly DependencyProperty SuppressArrivalProperty = DependencyProperty.RegisterAttached(
        "SuppressArrival", typeof(bool), typeof(CardArtwork), new PropertyMetadata(false));

    public static CardItem? GetItem(DependencyObject element) => (CardItem?)element.GetValue(ItemProperty);
    public static void SetItem(DependencyObject element, CardItem? value) => element.SetValue(ItemProperty, value);

    // 回收池可把元素留在原Repeater里。XamlRoot仍在不能表示layout仍需要这项，
    // 显式realized状态独立于Item绑定，换项与幻影Loaded都不能重新抬起已回收的需求。
    internal static void SetRealized(Image image, bool value) => image.SetValue(RealizedProperty, value);
    internal static bool IsRealized(Image image) => image.GetValue(RealizedProperty) is true;

    // 专用交接层在首次绑定前声明自己负责过渡；图片需求、解码和回收仍共用同一条路径。
    internal static void SuppressArrival(Image image) => image.SetValue(SuppressArrivalProperty, true);

    // 只在旧封面确实覆盖住新图时交接当前项。初次到图、旧图超时以及下一次换项仍能正常淡入。
    internal static void SettleCoveredArrival(Image image)
    {
        if (image.GetValue(StateProperty) is State state) state.SettleCoveredArrival();
    }

    private static void OnRealizedChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element.GetValue(StateProperty) is State state) state.ApplyRealization();
    }

    private static void OnItemChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not Image image) return;
        var state = image.GetValue(StateProperty) as State;
        if (args.NewValue is not CardItem item)
        {
            state?.Dispose();
            image.ClearValue(StateProperty);
            return;
        }

        if (state is null)
        {
            state = new State(image);
            image.SetValue(StateProperty, state);
        }
        state.Use(item);
    }

    private sealed class State : IDisposable
    {
        private readonly Image _image;
        private CardItem? _item;
        private ImageArrivalFade? _arrival;
        private bool _watching;

        internal State(Image image)
        {
            _image = image;
            image.Loaded += OnLoaded;
            image.Unloaded += OnUnloaded;
        }

        internal void Use(CardItem item)
        {
            if (ReferenceEquals(_item, item)) return;
            _arrival?.Stop();
            StopDemand();
            _item = item;
            Begin();
        }

        private void OnLoaded(object sender, RoutedEventArgs args) => Begin();

        internal void SettleCoveredArrival() => _arrival?.Suppress();

        internal void ApplyRealization()
        {
            if (_image.GetValue(RealizedProperty) is true) Begin();
            else StopDemand();
        }

        private void Begin()
        {
            // 回收池会对仍在屏上的元素喊 Unloaded；XamlRoot 比一次性 Loaded 标记可靠。
            // 首次离树赋项也不能下载整页，真正进树之后才登记图片需求。
            if (_image.GetValue(RealizedProperty) is not true || _image.XamlRoot is null || _item is null) return;
            // 同一项重新解码出新位图只是换清晰度，按当前项身份落定；换项走 StopDemand 清图重建，新项照常淡入。
            if (_image.GetValue(SuppressArrivalProperty) is not true)
                _arrival ??= new ImageArrivalFade(_image, () => _item);
            if (!_watching)
            {
                _item.PropertyChanged += OnArtworkChanged;
                _watching = true;
            }
            _item.ClaimCard(_image);
            _image.Source = _item.RowPoster;
            _ = _item.EnsurePosterAsync(BrowsePresentation.WaitForImagesAsync(_image));
        }

        private void OnArtworkChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (!_watching || !ReferenceEquals(sender, _item) || !IsRealized(_image)) return;
            if (args.PropertyName is null or "" or nameof(CardItem.RowPoster)) _image.Source = _item?.RowPoster;
        }

        private void OnUnloaded(object sender, RoutedEventArgs args)
        {
            if (_image.XamlRoot is not null) return;
            // 音乐 Image 真离树时停止保留晚到位图；重新进树会重新 Claim/Ensure 并同步复用缓存。
            // CardItem 自己判断当前持有者，旧容器的迟到释放不能清掉新容器的图。
            StopDemand();
        }

        private void StopDemand()
        {
            if (_watching && _item is not null) _item.PropertyChanged -= OnArtworkChanged;
            _watching = false;
            _item?.ReleasePoster(_image, keepWaiting: false);
            // x:Bind模板Recycle会先停止PropertyChanged监听，池仍留Image.Source；
            // 此行为是音乐原生Image的唯一source所有者，明确清掉池里的位图引用。
            _image.Source = null;
            _arrival?.Dispose();
            _arrival = null;
        }

        public void Dispose()
        {
            _image.Loaded -= OnLoaded;
            _image.Unloaded -= OnUnloaded;
            StopDemand();
            _item = null;
        }
    }
}
