using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

public sealed class MoviePilotSearchDiagnosticsViewModel : ObservableObject
{
    private MoviePilotService? _service;
    private string _connection = "";
    private bool _suspended;
    internal MoviePilotSearchDiagnostics? Snapshot { get; private set; }

    public Visibility Visibility => _suspended || Snapshot is null ? Visibility.Collapsed : Visibility.Visible;
    public bool HasRuleError => Snapshot?.Warnings.Any(warning =>
        warning.Code is "rule_id_invalid" or "rule_id_missing" or "rule_syntax_invalid") == true;
    public string ActionText => UiText.Translate(HasRuleError ? "搜索诊断 · 规则配置异常" : "搜索诊断");

    internal void Set(MoviePilotSearchDiagnostics? snapshot, MoviePilotService? service, string stamp)
    {
        _service = snapshot is null ? null : service;
        _connection = stamp;
        Snapshot = _service?.IsCurrentConnection(stamp) == true ? snapshot : null;
        OnPropertyChanged(nameof(Visibility));
        OnPropertyChanged(nameof(ActionText));
    }

    internal void Clear() => Set(null, null, "");

    internal void Suspend()
    {
        if (_suspended) return;
        _suspended = true;
        OnPropertyChanged(nameof(Visibility));
    }

    internal void Resume()
    {
        if (!_suspended) return;
        _suspended = false;
        Set(Snapshot, _service, _connection);
    }

    internal bool TryGet(out MoviePilotSearchDiagnostics snapshot, out MoviePilotService service)
    {
        snapshot = Snapshot!;
        service = _service!;
        return !_suspended && snapshot is not null && service is { Available: true } && service.IsCurrentConnection(_connection);
    }
}
