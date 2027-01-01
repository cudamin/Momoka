using Microsoft.Extensions.DependencyInjection;
using Momoka.Emby;
using Momoka.Services;
using Momoka.Shell.ViewModels;

namespace Momoka.Shell.Views;

public sealed partial class FnNasPasswordPage : FnNasSessionPage
{
    internal override FnNasPasswordViewModel ViewModel { get; } = new();

    public FnNasPasswordPage() => InitializeComponent();

    internal override void Attach(FnNasPageRequest request) =>
        ViewModel.Attach(request.Services.GetRequiredService<EmbySession>(),
            request.Services.GetRequiredService<ISettingsService>(),
            action => DispatcherQueue.TryEnqueue(() => action()), request.SourceKey);
}
