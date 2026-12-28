using Microsoft.UI.Xaml;
using Momoka.Tests;

namespace Microsoft.UI.Xaml.Controls;

public enum InfoBarSeverity { Informational, Warning, Error }
public enum ContentDialogResult { None }
public class Button : FrameworkElement;
public sealed class Frame
{
    public object? Content { get; set; } = new object();
}
public sealed class TextBlock : FrameworkElement
{
    public string Text { get; set; } = "";
    internal bool IsLoaded { get; set; } = true;
    internal List<(string Text, int Duration, double Distance)> Entrances { get; } = [];
    internal int Stops { get; set; }
}
public sealed class ListView : FrameworkElement
{
    public object? ItemsSource { get; set; }
}
public sealed class ToggleSwitch : FrameworkElement
{
    private bool _isOn;
    public event Action<object, RoutedEventArgs>? Toggled;
    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (_isOn == value) return;
            _isOn = value;
            Toggled?.Invoke(this, new RoutedEventArgs());
        }
    }
}
public class ContentDialog : FrameworkElement
{
    private readonly TaskCompletionSource<ContentDialogResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ElementTheme RequestedTheme { get; set; }
    public object? Title { get; set; }
    public bool IsOpen { get; private set; }
    public int HideCount { get; private set; }
    public Task<ContentDialogResult> ShowAsync()
    {
        IsOpen = true;
        DialogPlan.Current.Shown(this);
        return _completion.Task;
    }
    public event Action<ContentDialog, object>? Closed;
    internal void DeliverClosed()
    {
        if (_completion.TrySetResult(ContentDialogResult.None)) Closed?.Invoke(this, EventArgs.Empty);
    }
    public void Hide()
    {
        HideCount++;
        IsOpen = false;
        if (!DialogPlan.Current.DeferCloseCompletion) DeliverClosed();
    }
}
