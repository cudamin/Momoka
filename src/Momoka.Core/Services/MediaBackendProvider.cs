using System.Runtime.CompilerServices;
using Momoka.Emby;
using Momoka.FnMusic;
using Momoka.FnNas;
using Momoka.Plex;

namespace Momoka.Services;

/// <summary>
/// 组合根：把飞牛影视、飞牛音乐与 Plex 的后端适配器注册到 Emby 命名空间的端口上。
/// Emby 命名空间只引用端口，不引用任何后端命名空间；这里是唯一的装配处。
/// </summary>
public sealed class DefaultMediaBackendProvider : IMediaBackendProvider
{
    public IMediaBackendAuthentication? Authentication(MediaServerKind kind, EmbyHttp http, DeviceIdentity device) => kind switch
    {
        MediaServerKind.FnNas => new FnNasBackendAuthentication(http),
        MediaServerKind.FnMusic => new FnMusicBackendAuthentication(http),
        MediaServerKind.Plex => new PlexBackendAuthentication(http, device),
        _ => null
    };

    public IMediaBackendSession? Session(MediaServerKind kind, EmbyHttp http, EmbyConnection connection) => kind switch
    {
        MediaServerKind.FnNas => new FnNasBackendSession(http.FnNasClient(), connection),
        MediaServerKind.FnMusic => new FnMusicBackendSession(http.FnMusicClient(), connection),
        MediaServerKind.Plex => new PlexBackendSession(http.PlexClient(), connection),
        _ => null
    };
}

// 组合根在库程序集加载时完成端口注册；Momoka.Core 是唯一 Core 程序集，任何 Emby 端口调用前必然已注册。
#pragma warning disable CA2255
internal static class MediaBackendRegistration
{
    [ModuleInitializer]
    internal static void Register() => MediaBackends.Register(new DefaultMediaBackendProvider());
}
#pragma warning restore CA2255
