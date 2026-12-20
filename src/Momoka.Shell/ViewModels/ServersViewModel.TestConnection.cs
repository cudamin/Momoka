using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Services;
using Momoka.Shell.Localization;

namespace Momoka.Shell.ViewModels;

public sealed partial class ServersViewModel
{
    /// <summary>
    /// Asks the server who it is, without signing in. Doubles as the way a placeholder name gets
    /// replaced with the real one, which is the only reason a successful test rebuilds the rows.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanTest))]
    private async Task TestAsync(ServerRow? row)
    {
        if (!Attached || row is null) return;

        if (!EmbyServerAddress.TryNormalize(row.Profile.Url, out var apiBase, out var complaint))
        {
            Notify(UiText.Translate("连接失败"), complaint, InfoBarSeverity.Error);
            return;
        }

        var token = BeginLoad();

        try
        {
            var info = await _session!.Gateway
                .DetectAsync(row.Profile.Url, token)
                .ConfigureAwait(true);

            if (!IsCurrent(token)) return;

            // A read-only connection test must never rebind saved credentials to a replacement server.
            // Missing identity is not confirmation either: keep the known binding for the restore guard.
            if (row.Profile.Accounts.Count > 0 && !string.IsNullOrWhiteSpace(row.Profile.ServerId)
                && (!string.Equals(row.Profile.ServerId, info.Id, StringComparison.Ordinal)
                    || row.Profile.ServerKind != info.ServerKind))
                throw new EmbyApiException("服务器身份与已保存账号不一致，请重新添加服务器并确认登录；原账号绑定已保留");

            row.Profile.ServerKind = info.ServerKind;
            row.Profile.ServerVersion = info.Version;
            if (!string.IsNullOrWhiteSpace(info.Id)) row.Profile.ServerId = info.Id;
            row.Profile.Url = EmbyServerAddress.ToDisplayString(info.ApiBase!, info.ServerKind);
            _settings!.Save();

            if (info.ServerName is { Length: > 0 } name && row.Profile.HasPlaceholderName)
            {
                row.Profile.Name = name;
                _settings!.Save();
                Refresh();
            }

            var version = string.IsNullOrWhiteSpace(info.Version) ? "" : $" · 版本 {info.Version}";
            Notify(UiText.Translate("连接成功"), $"{info.ServerName ?? apiBase.Host}{version}", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Log.Warn(Category, $"测试服务器连接失败：{EmbyServerAddress.ToDisplayString(apiBase)}", error);
            if (IsCurrent(token)) Report(UiText.Translate("连接失败"), error);
        }
        finally
        {
            EndLoad(token);
        }
    }
}
