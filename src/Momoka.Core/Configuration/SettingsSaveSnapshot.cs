namespace Momoka.Configuration;

/// <summary>本次加载仍需保护的原件。只有重新加载才能解除，区别于可重试的普通写入失败。</summary>
public enum SettingsSavePause { None, OriginalUnavailable, LegacyProtection }

/// <summary>UI 线程捕获的不可变 JSON 与其编辑代次，不保留活设置的引用。</summary>
internal sealed record SettingsSaveSnapshot(long Version, JsonElement Document);
