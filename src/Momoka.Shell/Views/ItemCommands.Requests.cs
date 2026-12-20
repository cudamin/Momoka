using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Presentation;

namespace Momoka.Shell.Views;

/// <summary>
/// 「更多」菜单里会碰服务器的那几条共用的请求外壳。拆成单独一个分部，离线夹具可以直接编译这段
/// 真实控制流，不必再从 <c>ItemCommands.Server.cs</c> 按文本截取。
/// </summary>
internal static partial class ItemCommands
{
    private const string RequestCategory = "ui";

    /// <summary>
    /// 这几条命令共用的外壳：出错写日志加一句提示，取消和「窗口已经没了」两种照旧不出声。
    /// <para>
    /// 一处而不是八处 —— 八份一模一样的 try/catch 里，迟早有一份漏掉最后那句 <see cref="IShellActions.Notify"/>，
    /// 而那种漏法的症状是「点了没反应」，最难查。
    /// </para>
    /// </summary>
    private static async Task GuardAsync(IShellActions shell, string failure, Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception error)
        {
            Log.Warn(RequestCategory, failure, error);
            shell.Notify($"{failure}：{Failure.Describe(error)}", InfoBarSeverity.Error);
        }
    }

    /// <summary>
    /// 一次请求。每一条命令都是「问服务器一次」，取消令牌一律给 <see cref="CancellationToken.None"/>：菜单点下去
    /// 之后翻到别的页，这一趟照样该走完 —— 用户要的是那件事做成，不是那一页还在。
    /// </summary>
    private static async Task<T> AskAsync<T>(EmbySessionScope session, Func<EmbyClient, CancellationToken, Task<T>> work)
    {
        session.ThrowIfUnavailable();
        var result = await session.ExecuteAsync(work, CancellationToken.None).ConfigureAwait(false);
        session.ThrowIfUnavailable();
        return result;
    }

    /// <inheritdoc cref="AskAsync{T}"/>
    private static async Task TellAsync(EmbySessionScope session, Func<EmbyClient, CancellationToken, Task> work,
        IShellActions? shell = null, ItemCommand? command = null)
    {
        session.ThrowIfUnavailable();
        if (shell is not null && command is { } action && !ItemMenu.Allows(action, shell.MenuPermissionsFor(session), session.Connection.Capabilities))
            throw new InvalidOperationException("当前账号已不允许此操作，请重新打开菜单核对权限");
        await session.ExecuteAsync(work, CancellationToken.None).ConfigureAwait(false);
        session.ThrowIfUnavailable();
    }

    private static void RequirePermission(IShellActions shell, EmbySessionScope session, ItemCommand command)
    {
        if (!ItemMenu.Allows(command, shell.MenuPermissionsFor(session), session.Connection.Capabilities))
            throw new InvalidOperationException("当前账号已不允许此操作，请重新打开菜单核对权限");
    }

}
