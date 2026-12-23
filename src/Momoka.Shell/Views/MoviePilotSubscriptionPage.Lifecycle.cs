using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Momoka.AniBt;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Services;
using Momoka.Shell.Media;
using Momoka.Shell.Platform;
using Momoka.Shell.Presentation;
using Momoka.Shell.ViewModels;
using Momoka.Theming;
using Windows.UI;

namespace Momoka.Shell.Views;

public sealed partial class MoviePilotSubscriptionPage
{
    private bool _choosingSeasons;
    private async Task ChooseSeasonsAsync(int? season)
    {
        if (_choosingSeasons || _request is not { } request || !MediaViewModel.CanInteract || MediaViewModel.Detail is not { } detail) return;
        if (_pageLifetime is not { } lifetime) return;
        var token = lifetime.Token;
        _choosingSeasons = true;
        try
        {
            var subscribed = false;
            if (detail.Media.Type == "电影")
            {
                var subscriptions = await request.Service.SubscriptionsAsync(token);
                if (!ReferenceEquals(_request, request) || token.IsCancellationRequested || !MediaViewModel.CanInteract) return;
                var current = MoviePilotSubscriptionPlan.Find(detail.Media with { Season = null }, "", subscriptions);
                await request.Service.ApplyMovieSubscriptionAsync(detail.Media, current, token);
                subscribed = current is null;
            }
            else
            {
                var before = MediaViewModel.Seasons.Where(row => row.CurrentSubscription is not null)
                    .Select(row => row.CurrentSubscription!.Id).ToHashSet();
                var report = await MoviePilotSeasonPicker.ShowAsync(this, request.Service, detail.Media, MediaViewModel.GroupId, season, token);
                if (!ReferenceEquals(_request, request) || token.IsCancellationRequested) return;
                // 关闭选季没有提交。重读会清空播放目标，并在读取期间锁住整排操作。
                if (report.Kind == MoviePilotSubscribeReportKind.Cancelled) return;
                // 弹窗一点提交就收起来了，成败由它带回来（2026-11-13 用户令）；先把这句话放到本页提示条上。
                if (report.NoticeMessage.Length > 0) MediaViewModel.Announce(report);
                // 失败再弹一条系统通知：用户切走或者收起窗口以后也看得见结果（2026-11-13 用户令）。
                if (report.Kind == MoviePilotSubscribeReportKind.Failed) SystemNotification.Show(report.NoticeTitle ?? "订阅未完成", report.NoticeMessage);
                if (report.Succeeded && request.Subscribed is not null)
                {
                    var after = await request.Service.SubscriptionsAsync(token);
                    subscribed = after.Any(item => MoviePilotSubscriptionPlan.SameMedia(item.Media, detail.Media) && !before.Contains(item.Id));
                }
            }
            if (!ReferenceEquals(_request, request) || token.IsCancellationRequested
                || !request.Service.Available || !request.Service.IsCurrentConnection(detail.Media.ConnectionStamp)) return;
            if (subscribed && request.Subscribed is { } openSubscriptions)
            {
                openSubscriptions(detail.Media);
                return;
            }
            await RefreshSubscriptionStateAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!ReferenceEquals(_request, request)) return;
            if (request.Service.Available)
            {
                try { await RefreshSubscriptionStateAsync(); }
                catch (OperationCanceledException) { }
                catch (Exception) { /* 保留原失败；未取得新状态时不冒充成功。 */ }
            }
            if (ReferenceEquals(_request, request))
            {
                MediaViewModel.OperationFailed(error);
                // 电影这条没有季弹窗，失败也只在这里；系统通知跟页面提示一起发出去（2026-11-13 用户令）。
                SystemNotification.Show("订阅操作未完成", Failure.Describe(error));
            }
        }
        finally { _choosingSeasons = false; }
    }
}
