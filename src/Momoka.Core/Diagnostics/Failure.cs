namespace Momoka.Diagnostics;

/// <summary>
/// An exception that knows the fixed sentence a person should read instead of its raw message.
/// <para>
/// Declared here rather than in the exception's own namespace so <see cref="Failure"/> stays a leaf:
/// the wording layer decides how to present an error without depending on any protocol or business
/// namespace, and each exception names its own sentence where it is thrown.
/// </para>
/// </summary>
public interface IUserFacingException
{
    string UserMessage { get; }
}

/// <summary>
/// 把一个异常变成一句能摆在用户面前的话。
/// <para>
/// 在 Core 而不是在外壳里，是为了能被钉住 —— 这一句是用户在出错时唯一看得见的东西，而它出错的样子恰恰是「屏上有
/// 一句话，只是那句话不对」：一次请求超时说成「操作已取消」，用户会以为是自己点了别处；一个过期的令牌说成
/// 「无法连接到服务器」，用户会去查网线，而该做的是重新登录一次。截图看不出对错，日志里那一行是英文原文。
/// </para>
/// <para>
/// 从前它在外壳里，理由写着「措辞是界面的决定，WinForms 那个外壳说的话不一样，所以两处各留一份」。那个理由已经
/// 不成立：WinForms 外壳早就没了（2026-09-02 连 `legacy/v1/` 一起从工作树里删掉），现在只有一个外壳，也就只该有
/// 一份措辞。
/// </para>
/// </summary>
public static class Failure
{
    /// <summary>
    /// 一句话。次序是要紧的：带固定用户措辞的异常先答自己的句子，其余才按 .NET 异常类型归并 ——
    /// 一次超时说成「操作已取消」，用户会以为是自己点了别处；一个过期的令牌说成
    /// 「无法连接到服务器」，用户会去查网线，而该做的是重新登录一次。
    /// </summary>
    public static string Describe(Exception error) => error switch
    {
        IUserFacingException friendly => friendly.UserMessage,
        UnauthorizedAccessException => "没有访问权限",
        IOException io => io.Message,
        OperationCanceledException => "操作已取消",
        _ => error.Message
    };
}
