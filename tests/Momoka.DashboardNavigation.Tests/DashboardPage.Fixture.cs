using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Momoka.Emby;
using Momoka.Shell.Platform;

namespace Momoka.Shell.Views;

public sealed partial class DashboardPage
{
    // Value and owner boundaries only. Attach/Start/login/credential seeding are deliberately not run.
    private readonly WebView2 Web;
    private readonly CoreWebView2 _fixtureCore;
    private readonly VisualValue NoticePanel = new() { Visibility = Visibility.Collapsed };
    private readonly VisualValue Notice = new();
    private readonly VisualValue Readout = new();
    private readonly VisualValue LoadingOverlay = new() { Visibility = Visibility.Collapsed };
    private readonly VisualValue LoadingRing = new();

    internal DashboardPage(CoreWebView2 core, EmbySessionScope scope, string? sourceKey)
    {
        Web = new(core);
        _fixtureCore = core;
        _scope = scope;
        _session = null;
        _sourceKey = sourceKey;
        _launcher = new ForbiddenLauncher();
        _request = new object();
        _loadContent = true;
        _immersive = false;
        _core = true;
        _seeded = false;
        FixtureWire(core); // The exact production StartAsync subscription statements.
    }

    internal Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; } = new();
    internal WebView2 FixtureWeb => Web;
    internal string FixtureNotice => Notice.Text;
    internal Visibility FixtureNoticeVisibility => NoticePanel.Visibility;
    internal string FixtureReadout => Readout.Text;
    internal Visibility FixtureLoadingVisibility => LoadingOverlay.Visibility;
    internal bool FixtureLoadingActive => LoadingRing.IsActive;
    internal int FixtureGeneration => _generation;
    internal void FixtureBeginLoad() => BeginLoad();
    internal void FixtureRefresh() => OnRefresh(Web, new());
    internal void FixtureSeed(string token) { FixtureCore.DocumentSeeds.Add("initial", "seed " + token); _signInScript = "initial"; }
    internal CoreWebView2 FixtureCore => _fixtureCore;
    internal Task FixtureSample() => SampleAsync(_generation);
    internal Task FixtureWatchdog(int generation) => GiveUpAsync(generation);
    internal Task FixtureRevealWait() => RevealWhenReadyAsync(_generation);
    internal void FixtureShowOldNotice()
    {
        _error = "old fixture error"; // Arrange a preexisting overlay using the real Show method.
        Show("old fixture notice");
    }
    internal bool FixtureContentEnabled => _loadContent && !_immersive;
}

internal sealed class VisualValue
{
    internal string Text { get; set; } = "";
    internal Visibility Visibility { get; set; } = Visibility.Visible;
    internal bool IsActive { get; set; }
}
