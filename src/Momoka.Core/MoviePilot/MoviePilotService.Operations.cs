using System.Net;
using System.Security.Cryptography;

namespace Momoka.MoviePilot;

public enum MoviePilotOperationState
{
    Idle,
    Working,
    Submitted,
    Uncertain
}

public sealed partial class MoviePilotService
{
    private readonly WriteGuard _writes;

    public MoviePilotOperationState DownloadState(MoviePilotResource resource) => _writes.State(DownloadKey(resource));
    public MoviePilotOperationState SubscribeState(MoviePilotMedia media) => _writes.SubscriptionState(media, "");

    public string ConnectionStamp => Enabled ? TransferConnectionStamp(CaptureIdentity()) : "";

    public bool IsCurrentConnection(string stamp) => stamp.Length > 0 && Enabled &&
        MoviePilotAddress.TryNormalize(_settings.MoviePilot.Url, out var address, out _) && address is not null &&
        stamp == TransferConnectionStamp(CaptureIdentity());

    private SessionIdentity RequireResultConnection(string stamp)
    {
        var identity = CaptureIdentity();
        CheckIdentity(identity, CancellationToken.None);
        if (stamp.Length == 0 || stamp != TransferConnectionStamp(identity))
            throw new MoviePilotOperationBlockedException("MoviePilot 连接已改变或结果已失效，请重新查询并确认");
        return identity;
    }

    /// <summary>本次运行中的写入防重。锁只保护状态转换，不跨越登录、发送或回读。</summary>
    private sealed class WriteGuard(MoviePilotService service)
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, MoviePilotOperationState> _states = new(StringComparer.Ordinal);
        private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _reviews = new(StringComparer.Ordinal);

        public MoviePilotOperationState State(string key)
        {
            lock (_gate) return _states.GetValueOrDefault(key);
        }

        public bool IsBlocked(IReadOnlyList<string> keys)
        {
            lock (_gate) return keys.Any(_states.ContainsKey);
        }

        // 下载、整理和新增订阅提交后继续防重。批次要么占用所有记录和文件，要么一个也不占用。
        public Task<T> SubmitAsync<T>(SessionIdentity identity, IReadOnlyList<string> keys,
            Func<Uri, string, MoviePilotClient, Task<T>> write, CancellationToken cancellationToken) =>
            WriteAsync(identity, keys, write, cancellationToken, MoviePilotOperationState.Submitted);

        // 可再次执行的命令由调用方解析回执，回调正常返回才放开下一次操作。
        public Task<T> CommandAsync<T>(SessionIdentity identity, string key,
            Func<Uri, string, MoviePilotClient, Task<T>> write, CancellationToken cancellationToken) =>
            WriteAsync(identity, [key], write, cancellationToken, MoviePilotOperationState.Idle);

        private async Task<T> WriteAsync<T>(SessionIdentity identity, IReadOnlyList<string> keys,
            Func<Uri, string, MoviePilotClient, Task<T>> write, CancellationToken cancellationToken,
            MoviePilotOperationState onSuccess)
        {
            service.CheckIdentity(identity, cancellationToken);
            lock (_gate)
            {
                if (keys.Any(_states.ContainsKey))
                    throw new MoviePilotOperationBlockedException("此操作正在处理、已提交或结果待核对，请先在 MoviePilot 核对，不能重复发送");
                foreach (var key in keys) _states[key] = MoviePilotOperationState.Working;
            }

            var sent = false;
            try
            {
                var result = await service.CallAsync(async (address, token, client) =>
                {
                    sent = true;
                    try { return await write(address, token, client).ConfigureAwait(false); }
                    catch (MoviePilotTokenExpiredException) { sent = false; throw; }
                }, cancellationToken, identity).ConfigureAwait(false);
                Finish(keys, onSuccess);
                return result;
            }
            catch (Exception error)
            {
                var rejected = error is MoviePilotDownloadConfirmationRequiredException || error is MoviePilotException
                {
                    Status: HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or
                        HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity
                };
                if (!sent || rejected)
                {
                    Finish(keys, MoviePilotOperationState.Idle);
                    throw;
                }
                Finish(keys, MoviePilotOperationState.Uncertain);
                throw new MoviePilotOperationUncertainException("请求已发出，但没有取得明确结果；请先在 MoviePilot 核对，勿重复提交");
            }
        }

        private void Finish(IReadOnlyList<string> keys, MoviePilotOperationState state)
        {
            lock (_gate)
            {
                foreach (var key in keys)
                    if (state == MoviePilotOperationState.Idle) _states.Remove(key);
                    else _states[key] = state;
            }
        }

        public MoviePilotOperationState SubscriptionState(MoviePilotMedia media, string group)
        {
            var key = SubscribeKey(media, group);
            var scope = SubscriptionReviewKey(media);
            lock (_gate) return SubscriptionState(key, scope);
        }

        private MoviePilotOperationState SubscriptionState(string key, string scope)
        {
            if (_pending.Contains(key)) return MoviePilotOperationState.Working;
            // 同一季不同组可能被合并。只要还有一组待核对，换组也不能再次发送。
            return _reviews.ContainsKey(scope) ? MoviePilotOperationState.Uncertain : _states.GetValueOrDefault(key);
        }

        public void SubscriptionDeleted(MoviePilotSubscription subscription)
        {
            var key = SubscribeKey(subscription.Media, subscription.EpisodeGroup);
            lock (_gate) _states.Remove(key);
        }

        public void ConfirmReviewed(string key, string? scope = null)
        {
            lock (_gate)
            {
                if (_states.GetValueOrDefault(key) == MoviePilotOperationState.Uncertain) _states.Remove(key);
                if (scope is not null && _reviews.TryGetValue(scope, out var keys))
                {
                    keys.Remove(key);
                    if (keys.Count == 0) _reviews.Remove(scope);
                }
            }
        }

        // 正在处理覆盖写前重读和写后核实。已存在同模式订阅时只读返回，保留之前的提交状态。
        public async Task ApplySubscriptionAsync(SessionIdentity identity, MoviePilotSubscribeChange change, CancellationToken cancellationToken)
        {
            var key = SubscribeKey(change.Media, change.EpisodeGroup);
            var scope = SubscriptionReviewKey(change.Media);
            var original = change.Original is { } item ? SubscriptionOperationKey(item) : null;
            lock (_gate)
            {
                if (SubscriptionState(key, scope) is MoviePilotOperationState.Working or MoviePilotOperationState.Uncertain)
                    throw new MoviePilotOperationBlockedException("此订阅正在处理或结果待核对，不能重复发送");
                _pending.Add(key);
            }

            var acknowledged = false;
            try
            {
                var current = await service.ReadSubscriptionTargetAsync(identity, change, cancellationToken).ConfigureAwait(false);
                if (change.Kind == MoviePilotSubscribeChangeKind.Add && current is not null) return;
                if (current is null && State(key) == MoviePilotOperationState.Submitted)
                    throw new MoviePilotOperationBlockedException("上一次订阅仍待核对，不能再次新增");

                var receipt = await service.SendSubscriptionChangeAsync(identity, change, current, cancellationToken).ConfigureAwait(false);
                acknowledged = true;
                await service.VerifySubscriptionChangeAsync(change, current, receipt, cancellationToken).ConfigureAwait(false);
                lock (_gate) _states.Remove(key);
            }
            catch
            {
                lock (_gate)
                {
                    if (acknowledged || _states.GetValueOrDefault(key) == MoviePilotOperationState.Uncertain
                        || original is not null && _states.GetValueOrDefault(original) == MoviePilotOperationState.Uncertain)
                    {
                        _states[key] = MoviePilotOperationState.Uncertain;
                        if (!_reviews.TryGetValue(scope, out var keys)) _reviews[scope] = keys = new(StringComparer.Ordinal);
                        keys.Add(key);
                        if (original is not null) _states[original] = MoviePilotOperationState.Uncertain;
                    }
                }
                throw;
            }
            finally
            {
                lock (_gate) _pending.Remove(key);
            }
        }
    }

    private static string SubscribeKey(MoviePilotMedia media, string group = "") => OperationKey(
        media.ConnectionStamp, "subscribe", (media.MediaSource ?? "").ToLowerInvariant(), media.MediaId ?? "", media.Type ?? "",
        media.Season?.ToString(CultureInfo.InvariantCulture) ?? "", group);

    private static string SubscriptionReviewKey(MoviePilotMedia media) => OperationKey(
        media.ConnectionStamp, "subscribe-review", (media.MediaSource ?? "").ToLowerInvariant(), media.MediaId ?? "", media.Type ?? "",
        media.Season?.ToString(CultureInfo.InvariantCulture) ?? "");

    private static string DownloadKey(MoviePilotResource resource)
    {
        var page = MoviePilotTransfer.Text(resource.TorrentInfo, "page_url");
        var enclosure = MoviePilotTransfer.Text(resource.TorrentInfo, "enclosure");
        var site = MoviePilotTransferHistory.Scalar(resource.TorrentInfo, "site");
        return OperationKey(resource.ConnectionStamp, "download", site.Length > 0 ? site : resource.SiteName ?? "",
            page.Length > 0 ? page : enclosure.Length > 0 ? enclosure : resource.Title,
            page.Length > 0 || enclosure.Length > 0 ? "" : resource.Size.ToString(CultureInfo.InvariantCulture));
    }

    private static IReadOnlyList<string> TransferKeys(MoviePilotTransferPreview preview) =>
        preview.Request.Histories.Select(history => OperationKey(preview.ConnectionStamp, "transfer-history",
                history.Id.ToString(CultureInfo.InvariantCulture)))
            .Concat(preview.Files.Select(file => OperationKey(preview.ConnectionStamp, "transfer-file",
                MoviePilotTransfer.Text(file, "path"))))
            .Distinct(StringComparer.Ordinal).ToArray();

    private static string OperationKey(params string[] parts) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(parts))));
}
