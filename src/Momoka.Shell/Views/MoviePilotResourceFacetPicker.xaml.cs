using System.ComponentModel;
using CommunityToolkit.WinUI;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotResourceFacetPicker : UserControl
{
    public static readonly DependencyProperty FacetProperty = DependencyProperty.Register(
        nameof(Facet), typeof(MoviePilotResourceFacet), typeof(MoviePilotResourceFacetPicker),
        new PropertyMetadata(null, OnFacetChanged));

    public MoviePilotResourceFacet Facet
    {
        get => (MoviePilotResourceFacet)GetValue(FacetProperty);
        set => SetValue(FacetProperty, value);
    }

    public MoviePilotResourceFacetPicker()
    {
        Facet = new MoviePilotResourceFacet("", "", "", () => { });
        InitializeComponent();
        FacetChoices.Loaded += OnChoicesLoaded;
    }

    private static void OnChoicesLoaded(object sender, RoutedEventArgs args)
    {
        // 弹层卸载会还原基础字号。重开复用的模板时，逐项补齐没有重新登记的文字，避免同一列混用两种字号。
        if (sender is not ItemsControl { ItemsPanelRoot: { } panel }) return;
        foreach (var container in panel.Children)
            if (container.FindDescendantOrSelf<ToggleButton>()?.Content is Grid content
                && content.Children.OfType<TextBlock>().FirstOrDefault() is { } label)
                InterfaceTypography.PrepareForMeasurement(label);
    }

    private bool _compact;

    internal (double Width, double Height) MeasureShortcut(Windows.Foundation.Size space, TextBlock measure)
    {
        // 隐藏的是外层选择器。保留按钮模板、图标和箭头的实测宽度，只替换计数字样。
        OpenFacet.Measure(space);
        measure.Text = Facet.WidestSummary;
        measure.Measure(space);
        return (OpenFacet.DesiredSize.Width + Math.Max(0, measure.DesiredSize.Width - FacetSummary.DesiredSize.Width), OpenFacet.DesiredSize.Height);
    }

    internal bool SetCompact(bool compact)
    {
        if (_compact == compact) return false;
        var focused = OpenFacet.FocusState != FocusState.Unfocused || ChoicesFlyout.IsOpen;
        _compact = compact;
        if (compact) ClosePopup();
        RefreshVisibility();
        return compact && focused;
    }

    private void RefreshVisibility() => Visibility = _compact ? Visibility.Collapsed : Facet.Visibility;

    private static void OnFacetChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var picker = (MoviePilotResourceFacetPicker)sender;
        if (args.OldValue is MoviePilotResourceFacet old) old.PropertyChanged -= picker.OnFacetPropertyChanged;
        if (args.NewValue is MoviePilotResourceFacet current) current.PropertyChanged += picker.OnFacetPropertyChanged;
        picker.RefreshVisibility();
        picker.Bindings?.Update();
    }

    private void OnFacetPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MoviePilotResourceFacet.Visibility)) RefreshVisibility();
    }

    internal void ClosePopup() => ChoicesFlyout.Hide();
}
