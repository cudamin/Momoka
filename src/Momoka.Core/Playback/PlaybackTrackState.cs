using Momoka.Configuration;
using Momoka.Emby;
using Momoka.Mpv;

namespace Momoka.Playback;

/// <summary>Only the primary selections belong in Emby reports; local sidecars and unknown mappings have no server index.</summary>
internal sealed class PlaybackTrackState
{
    private readonly IReadOnlyList<(int Index, int? FileIndex, bool Audio)> _internal;
    private readonly IReadOnlyList<(int Index, Uri File)> _external;
    private readonly object _gate = new();
    private (int? Audio, int? Subtitle) _selection;
    private long _revision;
    private readonly MediaSource _source;
    private readonly PlaybackRequest _request;
    private IReadOnlyList<MpvTrack> _latest = [];
    private bool _requested;
    private bool _finished;

    internal PlaybackTrackState(MediaSource source, PlaybackRequest request)
    {
        _source = source;
        _request = request;
        _internal = [.. source.MediaStreams.Where(stream => !stream.IsExternal && (stream.IsAudio || stream.IsSubtitle))
            .Select(stream => (stream.Index, source.PlexMediaIndex.HasValue ? stream.PlexFileIndex : stream.Index, stream.IsAudio))];
        _external = [.. MpvTrackMap.Build(source).ExternalSubtitleIndexes.Zip(request.ExternalSubtitles,
            (index, file) => (index, file))];
        // 飞牛外挂须等 mpv 确认实际主轨，预选的文件可能已经被删除。
        _selection = (request.AudioStreamIndex, request.SubtitlesDisabled || request.SubtitleLoad is not null ? -1 : request.SubtitleStreamIndex);
    }

    internal (int? Audio, int? Subtitle) Selection
    {
        get
        {
            lock (_gate)
            {
                // 切换被拒绝或尚未确认时，最后一次快照仍可能指向已失效的文件。
                if (_request.SubtitleLoad is { IsUnavailable: true } && _selection.Subtitle == _request.SubtitleStreamIndex)
                    return (_selection.Audio, -1);
                return _selection;
            }
        }
    }

    internal long Revision
    {
        get { lock (_gate) return _revision; }
    }

    internal void Observe(IReadOnlyList<MpvTrack> tracks)
    {
        lock (_gate)
        {
            _revision++;
            Update(tracks);
        }
    }

    internal void ObserveInitial(IReadOnlyList<MpvTrack> tracks, long revision)
    {
        lock (_gate)
        {
            if (_revision != revision) return;
            _revision++;
            Update(tracks);
        }
    }

    private void Update(IReadOnlyList<MpvTrack> tracks)
    {
        _latest = tracks;
        if (tracks.Count == 0) return;
        var subtitle = Resolve(tracks.Where(track => track.IsSubtitle).ToArray(), audio: false);
        // 独占窗口可直接关字幕。原轨仍在却从主轨变成未选中，不能被迟到的下载结果重新打开。
        if (_request.SubtitleLoad is not null && _selection.Subtitle == _request.SubtitleStreamIndex
            && subtitle == -1 && tracks.Any(track => track.IsSubtitle && IsTarget(track))) _finished = true;
        if (_request.Transcode is { } media)
        {
            _selection = (_request.AudioStreamIndex, media.EmbeddedSubtitle && subtitle is null or -1
                ? _request.SubtitleStreamIndex : subtitle);
        }
        else _selection = (Resolve(tracks.Where(track => track.IsAudio).ToArray(), audio: true), subtitle);
    }

    internal void FinishSubtitleSelection()
    {
        lock (_gate) _finished = true;
    }

    // 初始快照、后续轨道通知和下载结果共用同一份选轨权，只在锁内决定要发哪条命令。
    internal int? TakeInitialSubtitle(PlaybackSettings settings)
    {
        lock (_gate)
        {
            if (_finished || _request.SelectedExternalSubtitle is null) return null;
            var subtitles = _latest.Where(track => track.IsSubtitle).ToArray();
            var matches = subtitles.Where(IsTarget).ToArray();
            if (subtitles.Any(track => track.Selected && track.MainSelection is null or 0
                && !(_request.SubtitleLoad is not null && matches.Length == 1 && IsTarget(track))))
            {
                _finished = true;
                return null;
            }
            var unavailable = _request.SubtitleLoad is { IsUnavailable: true };
            int? id;
            if (unavailable) id = ReplacementSubtitleId(subtitles, settings);
            else
            {
                if (_requested || matches is not [{ Selected: false } match]) return null;
                id = match.Id;
            }
            if (id is null || subtitles.Count(track => track.Id == id) != 1) return null;
            _requested = true;
            _finished = unavailable || _request.SubtitleLoad is null;
            return id;
        }
    }

    private bool IsTarget(MpvTrack track) => track.External && track.Id > 0
        && Uri.TryCreate(track.ExternalFilename, UriKind.Absolute, out var file)
        && Uri.Compare(_request.SelectedExternalSubtitle, file, UriComponents.AbsoluteUri, UriFormat.UriEscaped, StringComparison.Ordinal) == 0;

    private int? ReplacementSubtitleId(IReadOnlyList<MpvTrack> tracks, PlaybackSettings settings)
    {
        // 使用和上报相同的身份核对，不能按 mpv 的 sid 猜测哪条外挂加载成功。
        var mounted = tracks.Where(track => track.Id > 0)
            .Select(track => (Index: StreamIndex(track, audio: false), track.Id, track.Selected))
            .Where(entry => entry.Index.HasValue && entry.Index != _request.SubtitleStreamIndex)
            .GroupBy(entry => entry.Index!.Value).Where(group => group.Count() == 1 && !group.Single().Selected)
            .ToDictionary(group => group.Key, group => group.Single().Id);
        var available = new MediaSource
        {
            DefaultSubtitleStreamIndex = _source.DefaultSubtitleStreamIndex,
            MediaStreams = _source.SubtitleStreams.Where(stream => mounted.ContainsKey(stream.Index)).ToList()
        };
        if (available.MediaStreams.Count == 0) return null;
        var audio = _source.AudioStreams.FirstOrDefault(stream => stream.Index == _request.AudioStreamIndex);
        var choice = TrackSelection.ChooseSubtitle(settings, available, audio);
        return choice.Stream is { } selected ? mounted[selected.Index] : null;
    }

    private int? Resolve(IReadOnlyList<MpvTrack> tracks, bool audio)
    {
        var selected = tracks.Where(track => track.Selected).ToArray();
        if (selected.Length == 0) return -1;
        var primary = selected.Where(track => track.MainSelection == 0 || audio && track.MainSelection is null).ToArray();
        if (primary.Length != 1)
            return selected.All(track => track.MainSelection is > 0) ? -1 : null;
        return StreamIndex(primary[0], audio);
    }

    private int? StreamIndex(MpvTrack chosen, bool audio)
    {
        if (chosen.External)
        {
            if (audio || !Uri.TryCreate(chosen.ExternalFilename, UriKind.Absolute, out var file)) return null;
            var matches = _external.Where(entry => Uri.Compare(entry.File, file, UriComponents.AbsoluteUri,
                UriFormat.UriEscaped, StringComparison.Ordinal) == 0).ToArray();
            return matches.Length == 1 ? matches[0].Index : null;
        }
        if (chosen.FfmpegIndex is not { } index) return null;
        int? match = null;
        foreach (var entry in _internal)
        {
            if (entry.Audio != audio || entry.FileIndex != index) continue;
            if (match.HasValue) return null;
            match = entry.Index;
        }
        return match;
    }
}
