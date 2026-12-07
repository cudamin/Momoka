using Momoka.MoviePilot;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// 下载确认的结局：<see cref="Options"/> 为 null 表示用户取消或连接失效；提交过时 <see cref="Error"/>
/// 记录失败原因（成功为 null）。提交在弹窗里完成，「正在添加下载」的转圈就是等它回话的这段时间。
/// </summary>
internal sealed record MoviePilotDownloadSubmission(MoviePilotDownloadOptions? Options, Exception? Error);
