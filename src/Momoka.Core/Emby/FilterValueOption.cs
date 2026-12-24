namespace Momoka.Emby;

/// <summary>
/// 动态筛选列表里的一项：接口返回的显示名与写进查询的值。Emby/大多数 Jellyfin 列表两者相同；
/// Jellyfin list 页的类型列表来自 <c>/Items/Filters</c> 的 <c>{ Id, Name }</c>，显示 Name、查询用 Id。
/// </summary>
public sealed record FilterValueOption(string Label, string Value);