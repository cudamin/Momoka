using Momoka.MoviePilot;

namespace Momoka.Shell.ViewModels;

/// <summary>封面菜单弹窗的访问期；所有网络调用仍经同一 MoviePilot 服务与订阅身份守卫。</summary>
public sealed partial class MoviePilotSubscriptionActionsViewModel : PageViewModel
{
    private MoviePilotService? _service;
    private MoviePilotSubscription? _subscription;
    private Func<bool>? _owns;
    private CancellationTokenSource? _lifetime;
    private bool Live => _lifetime is { IsCancellationRequested: false } && _service is { Available: true }
        && _subscription is { } subscription && _service.IsCurrentSubscription(subscription) && _owns?.Invoke() == true;

    public override async Task ReloadAsync() => await LoadFilesAsync();

    internal void Attach(MoviePilotService service, MoviePilotSubscription subscription, Func<bool> owns)
    {
        Cancel();
        _service = service;
        _subscription = subscription;
        _owns = owns;
        _lifetime = new();
        IsReady = false;
    }

    internal async Task<bool> ShareAsync(string comment, string user)
    {
        if (!Live || Busy) return false;
        var token = _lifetime!.Token;
        Busy = true;
        ClearNotice();
        try
        {
            await _service!.ShareSubscriptionAsync(_subscription!, comment, user, token);
            return Live && !token.IsCancellationRequested;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error) { if (Live && !token.IsCancellationRequested) Report("分享失败", error); return false; }
        finally { if (!token.IsCancellationRequested) Busy = false; }
    }

    internal async Task<MoviePilotSubscriptionFiles?> LoadFilesAsync()
    {
        if (!Live || Busy) return null;
        var token = _lifetime!.Token;
        Busy = true;
        ClearNotice();
        try
        {
            var files = await _service!.SubscriptionFilesAsync(_subscription!, token);
            return Live && !token.IsCancellationRequested ? files : null;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception error) { if (Live && !token.IsCancellationRequested) Report("读取文件统计失败", error); return null; }
        finally { if (!token.IsCancellationRequested) Busy = false; }
    }

    public override void Cancel()
    {
        _lifetime?.Cancel();
        _lifetime?.Dispose();
        _lifetime = null;
        _owns = null;
        Busy = false;
        base.Cancel();
    }

    public override void Dispose()
    {
        Cancel();
        base.Dispose();
    }
}
