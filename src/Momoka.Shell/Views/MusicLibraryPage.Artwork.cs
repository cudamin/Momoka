using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

public sealed partial class MusicLibraryPage
{
    private ItemsRepeater? _artworkRepeater;
    private long _wallTemplateToken;
    private bool _watchingWallTemplate;
    private static readonly DependencyProperty TrackDemandGenerationProperty = DependencyProperty.RegisterAttached(
        "TrackDemandGeneration", typeof(int), typeof(MusicLibraryPage), new PropertyMetadata(0));

    private void OnWallLoaded(object sender, RoutedEventArgs args)
    {
        if (_released) return;
        if (!_watchingWallTemplate)
        {
            _wallTemplateToken = MusicWall.RegisterPropertyChangedCallback(ItemsView.ScrollViewProperty, OnWallTemplateChanged);
            _watchingWallTemplate = true;
        }
        ConnectWallArtwork();
    }

    private void OnWallTemplateChanged(DependencyObject sender, DependencyProperty property)
    {
        if (!_released && _watchingWallTemplate) ConnectWallArtwork();
    }

    private void ConnectWallArtwork()
    {
        // 初始曲目模式里墙被Collapsed，Loaded可能先于ControlTemplate创建。
        // 等原生只读ScrollView属性出现，其Content在模板中就是Repeater；不靠再次Loaded。
        var repeater = MusicWall.ScrollView?.Content as ItemsRepeater
            ?? ArtworkTree(MusicWall).OfType<ItemsRepeater>().FirstOrDefault();
        if (ReferenceEquals(repeater, _artworkRepeater)) return;
        DisconnectWallRepeater();
        _artworkRepeater = repeater;
        if (repeater is null) return;
        repeater.ElementPrepared += OnArtworkPrepared;
        repeater.ElementClearing += OnArtworkClearing;
        // 模板首次Loaded前可能已经prepared；同属主池元素仍在树中，按实际索引区分，不能全claim。
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(repeater); index++)
        {
            var element = VisualTreeHelper.GetChild(repeater, index);
            SetArtworkRealized(element, element is UIElement item && repeater.GetElementIndex(item) >= 0);
        }
    }

    private void OnWallUnloaded(object sender, RoutedEventArgs args)
    {
        if (MusicWall.XamlRoot is null) DetachWallArtwork();
    }

    private static void OnArtworkPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args) =>
        SetArtworkRealized(args.Element, true);

    private static void OnArtworkClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args) =>
        SetArtworkRealized(args.Element, false);

    private void OnTrackContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        var container = args.ItemContainer;
        var generation = (container.GetValue(TrackDemandGenerationProperty) is int previous ? previous : 0) + 1;
        container.SetValue(TrackDemandGenerationProperty, generation);
        // 原生CCC先raise、之后才ProcessBindings phase0。此刻图片仍可绑着旧项，
        // 先关需求，到平台下一phase确认绑定身份再开启，不能凭XamlRoot先读旧图。
        SetArtworkRealized(container, false);
        if (_released || args.InRecycleQueue || args.Item is not CardItem item) return;
        args.RegisterUpdateCallback((_, current) =>
        {
            if (_released || current.InRecycleQueue || !ReferenceEquals(current.ItemContainer, container)
                || !ReferenceEquals(current.Item, item)
                || container.GetValue(TrackDemandGenerationProperty) is not int currentGeneration || currentGeneration != generation) return;
            SetArtworkRealized(container, true, item);
        });
    }

    private void DetachWallArtwork()
    {
        if (_watchingWallTemplate)
        {
            MusicWall.UnregisterPropertyChangedCallback(ItemsView.ScrollViewProperty, _wallTemplateToken);
            _watchingWallTemplate = false;
        }
        DisconnectWallRepeater();
    }

    private void DisconnectWallRepeater()
    {
        if (_artworkRepeater is not { } repeater) return;
        repeater.ElementPrepared -= OnArtworkPrepared;
        repeater.ElementClearing -= OnArtworkClearing;
        SetArtworkRealized(repeater, false);
        _artworkRepeater = null;
    }

    private static void SetArtworkRealized(DependencyObject root, bool realized, CardItem? expected = null)
    {
        // 在同一次模板遍历中同步图片和专用暗罩。池内元素仍可挂在树上，不能等 Unloaded。
        foreach (var element in ArtworkTree(root))
        {
            if (element is Image image && (expected is null || ReferenceEquals(CardArtwork.GetItem(image), expected)))
                CardArtwork.SetRealized(image, realized);
            else if (element is Border { Name: "TrackHoverShade" or "TileHoverShade" } shade)
            {
                if (!realized) HoverMask.Detach(shade);
                else if (shade.XamlRoot is not null && (expected is null || ReferenceEquals(shade.DataContext, expected)))
                    HoverMask.Attach(shade);
            }
        }
    }

    private static IEnumerable<DependencyObject> ArtworkTree(DependencyObject root)
    {
        yield return root;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            foreach (var child in ArtworkTree(VisualTreeHelper.GetChild(root, index))) yield return child;
    }
}
