using System.Text.Json.Nodes;
using Momoka.Emby;
using Momoka.Media;

namespace Momoka.Plex;

public enum PlexContainerKind { Playlist, Collection }

/// <summary>Only local library-provider features are used; unknown account requirements stay unavailable.</summary>
public sealed record PlexListCapabilities(bool CanCreatePlaylists, bool CanManageCollections, string? VerificationError = null)
{
    public static PlexListCapabilities Parse(JsonObject root, bool authenticatedAccount = false, string? verificationError = null)
    {
        var menu = PlexListCapabilities.ParseMenu(root, authenticatedAccount, verificationError);
        return new(menu.Playlist, menu.CanManageCollections, verificationError);
    }

    public static PlexMenuCapabilities ParseMenu(JsonObject root, bool authenticatedAccount = false,
        string? verificationError = null)
    {
        var provider = LibraryProvider(root);
        if (provider is null) return PlexMenuCapabilities.None with { VerificationError = verificationError };
        var features = PlexMediaAdapter.Elements(provider, "Feature").ToArray();
        bool Requirement(JsonObject item) => PlexMediaAdapter.Text(item, "requires") is ""
            || PlexMediaAdapter.Text(item, "requires") == "nonAnonymousAccount" && authenticatedAccount;
        bool Feature(string type, string? path = null) => features.Any(item =>
            PlexMediaAdapter.Text(item, "type") == type && Requirement(item)
            && (path is null || PlexMediaAdapter.Text(item, "key").TrimEnd('/') == path));
        bool Playlist = Feature("playlist", "/playlists");
        bool Collection = Feature("collection", "/library/collections");
        bool Manage = Feature("manage");
        bool PlayQueue = Feature("playqueue");
        bool Stream = Protocols(provider).Contains("stream");
        var (scrobbleKey, unscrobbleKey) = ScrobbleActions(features, Requirement);
        return new PlexMenuCapabilities(
            LibraryProvider: true,
            Stream: Stream,
            PlayQueue: PlayQueue,
            Playlist: Playlist,
            Collection: Collection,
            Manage: Manage,
            Scrobble: scrobbleKey.Length > 0,
            Unscrobble: unscrobbleKey.Length > 0,
            verificationError);
    }

    internal static JsonObject? LibraryProvider(JsonObject root) => PlexMediaAdapter.Elements(root, "MediaProvider")
        .FirstOrDefault(item => PlexMediaAdapter.Text(item, "identifier") == PlexClient.LibraryIdentifier);

    internal static bool NeedsAccountProfile(JsonObject root) => LibraryProvider(root) is { } provider
        && PlexMediaAdapter.Elements(provider, "Feature")
            .Any(item => PlexMediaAdapter.Text(item, "requires") == "nonAnonymousAccount");

    private static HashSet<string> Protocols(JsonObject provider)
    {
        var values = new HashSet<string>(StringComparer.Ordinal);
        if (provider["protocols"] is JsonArray array)
        {
            foreach (var item in array)
                foreach (var part in Split(item?.ToString()))
                    values.Add(part);
        }
        else
        {
            foreach (var part in Split(PlexMediaAdapter.Text(provider, "protocols")))
                values.Add(part);
        }
        return values;

        static IEnumerable<string> Split(string? raw) => (raw ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static (string Key, string ReverseKey) ScrobbleActions(IEnumerable<JsonObject> features,
        Func<JsonObject, bool> requirement)
    {
        var key = "";
        var reverse = "";
        foreach (var feature in features)
        {
            if (!requirement(feature)) continue;
            var type = PlexMediaAdapter.Text(feature, "type");
            if (type == "timeline")
            {
                key = PlexMediaAdapter.Text(feature, "scrobbleKey");
                reverse = PlexMediaAdapter.Text(feature, "unscrobbleKey");
                continue;
            }
            if (type == "action" && PlexMediaAdapter.Text(feature, "id") == "scrobble")
            {
                key = PlexMediaAdapter.Text(feature, "key");
                reverse = PlexMediaAdapter.Text(feature, "reverseKey");
                continue;
            }
            if (type != "actions") continue;
            foreach (var action in PlexMediaAdapter.Elements(feature, "Action")
                         .Concat(PlexMediaAdapter.Elements(feature, "actions")))
            {
                if (PlexMediaAdapter.Text(action, "id") != "scrobble") continue;
                key = PlexMediaAdapter.Text(action, "key");
                reverse = PlexMediaAdapter.Text(action, "reverseKey");
            }
        }
        return (key.Trim(), reverse.Trim());
    }
}

public sealed record PlexContainer(EmbyItem Item, PlexContainerKind Kind, string? SectionId, string? ItemType,
    bool CanEdit, bool CanOrder)
{
    public string Id => Item.Id;
}

/// <summary>Consumed counts raw server entries, including omitted smart or unsupported containers.</summary>
public sealed record PlexContainerPage(IReadOnlyList<PlexContainer> Items, int TotalRecordCount, int Consumed, bool HasMore)
{
    public int? DeclaredTotal { get; init; }
    public string PageIdentity { get; init; } = "";
}
public sealed record PlexContainerMember(EmbyItem Item, string? EntryId);
public sealed record PlexContainerMembers(IReadOnlyList<PlexContainerMember> Items, int TotalRecordCount, bool HasMore)
{
    public int? DeclaredTotal { get; init; }
}

/// <summary>Accepted with no container means the write succeeded but its optional identity could not be read.</summary>
public sealed record PlexContainerCreationResult(PlexContainer? Container);

/// <summary>A request was sent without a definitive HTTP result; do not replay it automatically.</summary>
public sealed class PlexWriteUncertainException(string message) : Exception(message);

internal static class PlexContainerIdentity
{
    internal static string Id(string value)
    {
        if (string.IsNullOrEmpty(value) || !value.All(char.IsAsciiDigit) || value.All(c => c == '0'))
            throw new ArgumentException("Plex 清单或成员标识无效", nameof(value));
        return value;
    }

    internal static bool IsId(string? value) => value is { Length: > 0 }
        && value.All(char.IsAsciiDigit) && value.Any(c => c != '0');

    internal static int MediaType(string? value) => value switch
    {
        EmbyItemType.Movie or "movie" => 1,
        EmbyItemType.Series or "show" => 2,
        _ => throw new NotSupportedException("Plex 合集首轮支持电影或电视剧")
    };

    internal static bool? Boolean(JsonObject value, string key) => PlexMediaAdapter.Text(value, key) switch
    { "1" or "true" => true, "0" or "false" => false, _ => null };

    internal static int? Count(JsonObject value, string key) => int.TryParse(PlexMediaAdapter.Text(value, key),
        NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : null;

    internal static PlexContainer Map(JsonObject value, PlexContainerKind kind, PlexListCapabilities permissions,
        string? sectionId = null, string? itemType = null)
    {
        var item = PlexMediaAdapter.Item(value);
        Id(item.Id);
        var expected = kind == PlexContainerKind.Playlist ? EmbyItemType.Playlist : EmbyItemType.BoxSet;
        if (item.Type != expected) throw new InvalidDataException("Plex 返回的清单类型与请求不一致");
        var smart = Boolean(value, "smart");
        var section = PlexMediaAdapter.Text(value, "librarySectionID");
        if (section.Length == 0) section = sectionId ?? "";
        var subtype = PlexMediaAdapter.Text(value, "subtype");
        var type = subtype switch { "movie" => EmbyItemType.Movie, "show" => EmbyItemType.Series, _ => itemType };
        if (kind == PlexContainerKind.Collection && (sectionId is not null && section != sectionId
            || itemType is not null && type != itemType))
            throw new InvalidDataException("Plex 合集与请求的媒体库或类型不一致");
        var ordinary = smart == false;
        item.PlexSectionId = section.Length == 0 ? null : section;
        item.PlexReadOnly = Boolean(value, "readOnly");
        item.PlexSmart = smart;
        var readOnly = Boolean(value, "readOnly");
        var collectionWritable = PlexMediaAdapter.Text(value, "readOnly").Length == 0 || readOnly == false;
        var editable = ordinary && (kind == PlexContainerKind.Playlist
            ? permissions.CanCreatePlaylists && item.PlexPlaylistType == "video" && readOnly == false
            : permissions.CanManageCollections && IsId(section) && type is EmbyItemType.Movie or EmbyItemType.Series
                && collectionWritable);
        return new(item, kind, section.Length == 0 ? null : section, type, editable,
            editable && kind == PlexContainerKind.Playlist);
    }
}
