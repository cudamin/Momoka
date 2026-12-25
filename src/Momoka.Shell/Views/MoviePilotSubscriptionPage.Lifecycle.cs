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
using Momoka.Shell.Localization;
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

    // 新增电影的回执丢失时还没有订阅编号，仍须按与 ApplyMovieSubscriptionAsync 相同的媒体身份核对。
    internal bool MovieNeedsReview => _request is { } request && request.Service.Available
        && MediaViewModel.Detail?.Media is { Type: "电影", CanSubscribe: true } media
        && request.Service.IsCurrentConnection(media.ConnectionStamp)
        && request.Service.SeasonSubscribeState(media with { Season = null }) == MoviePilotOperationState.Uncertain;

    internal async Task ReviewMovieAsync()
    {
        if (_choosingSeasons || !MovieNeedsReview || !MediaViewModel.CanInteract || _request is not { } request
            || _pageLifetime is not { IsCancellationRequested: false } lifetime || MediaViewModel.Detail is not { } detail) return;
        var token = lifetime.Token;
        var media = detail.Media with { Season = null };
        // 连接戳是稳定的防重键。即使中途切回同一账号，这次对话框和预读也已经过期。
        var revoked = false;
        void OnAvailabilityChanged(object? sender, EventArgs args) => Volatile.Write(ref revoked, true);
        bool IsCurrent() => !token.IsCancellationRequested && !Volatile.Read(ref revoked) && ReferenceEquals(_request, request)
            && ReferenceEquals(MediaViewModel.Detail, detail) && MediaViewModel.CanInteract && MovieNeedsReview;
        _choosingSeasons = true;
        request.Service.AvailabilityChanged += OnAvailabilityChanged;
        try
        {
            var original = MediaViewModel.MovieSubscription;
            if (!await ConfirmMovieReviewAsync(UiText.Translate("核对订阅操作"),
                media.Title + "\n\n" + UiText.Translate("请先在 MoviePilot 核对订阅状态和下载任务，确认不会重复操作。"),
                UiText.Translate("已核对，允许继续")) || !IsCurrent()) return;

            var subscriptions = await request.Service.SubscriptionsAsync(token);
            if (!IsCurrent()) return;
            var current = MoviePilotSubscriptionPlan.Find(media, "", subscriptions);
            if (current is not null)
            {
                if (!request.Service.IsCurrentConnection(current.ConnectionStamp)) return;
                // 同片重建或模式已变化，旧确认不能解除另一条记录的限制。
                if (original is not null && !SameMovieSubscription(original, current))
                {
                    await RefreshSubscriptionStateAsync();
                    return;
                }
                // 确认时还没有编号的电影只解除媒体级保护，预读新发现的编号仍须单独核对管理操作。
                if (original is not null) request.Service.ConfirmSubscriptionReviewed(current);
            }
            request.Service.ConfirmSeasonSubscriptionReviewed(media);
            await RefreshSubscriptionStateAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (IsCurrent()) MediaViewModel.OperationFailed(error); }
        finally
        {
            request.Service.AvailabilityChanged -= OnAvailabilityChanged;
            _choosingSeasons = false;
        }
    }

    private static bool SameMovieSubscription(MoviePilotSubscription? original, MoviePilotSubscription? current) =>
        original is null ? current is null : current is not null && original.Id == current.Id
            && MoviePilotSubscriptionPlan.Mode(original) == MoviePilotSubscriptionPlan.Mode(current);

    private async Task ChooseSeasonsAsync(int? season)
    {
        if (_choosingSeasons || _request is not { } request || !MediaViewModel.CanInteract || MediaViewModel.Detail is not { } detail) return;
        if (MovieNeedsReview) { await ReviewMovieAsync(); return; }
        if (_pageLifetime is not { } lifetime) return;
        var token = lifetime.Token;
        bool IsCurrentRequest() => !token.IsCancellationRequested && ReferenceEquals(_request, request)
            && request.Service.Available && request.Service.IsCurrentConnection(detail.Media.ConnectionStamp);
        _choosingSeasons = true;
        try
        {
            var subscribed = false;
            if (detail.Media.Type == "电影")
            {
                // 点击后即使读到同片的新订阅，也不能改为取消另一条记录或反向新增。
                var original = MediaViewModel.MovieSubscription;
                IReadOnlyList<MoviePilotSubscription> subscriptions;
                try { subscriptions = await request.Service.SubscriptionsAsync(token); }
                // 只丢弃过期的预读失败。写入一旦发出，同页刷新也不能吞掉结果不明的提示。
                catch (Exception) when (!IsCurrentRequest() || !ReferenceEquals(MediaViewModel.Detail, detail)) { return; }
                if (!IsCurrentRequest() || !ReferenceEquals(MediaViewModel.Detail, detail) || !MediaViewModel.CanInteract || MovieNeedsReview) return;
                var current = MoviePilotSubscriptionPlan.Find(detail.Media with { Season = null }, "", subscriptions);
                if (!SameMovieSubscription(original, current))
                {
                    await RefreshSubscriptionStateAsync();
                    return;
                }
                await request.Service.ApplyMovieSubscriptionAsync(detail.Media, original, token);
                subscribed = original is null;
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
            if (!IsCurrentRequest()) return;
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
