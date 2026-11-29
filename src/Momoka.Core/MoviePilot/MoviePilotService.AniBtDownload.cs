using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Momoka.Configuration;

namespace Momoka.MoviePilot;

/// <summary>经过当前服务器选项核对后的 AniBT 下载预选值；空串表示沿用 MoviePilot 自己的配置。</summary>
public sealed record MoviePilotAniBtDownloadSelection(string Downloader, string SavePath);

/// <summary>把保存的默认值收窄到 MoviePilot 这次真的提供的下载器与路径。</summary>
public static class MoviePilotAniBtDownloadDefaults
{
    /// <summary>
    /// 只接受仍出现在当前下载器列表里的名字；服务器删掉或停用了那个客户端时退回「默认下载器」，
    /// 但保存值本身不动 —— 客户端重新启用后还会照旧生效。保存目录是自由文本，原样保留。
    /// </summary>
    public static MoviePilotAniBtDownloadSelection Choose(MoviePilotDownloadChoices choices,
        MoviePilotAniBtDownloadPreference preference)
    {
        var downloader = (preference.Downloader ?? "").Trim();
        if (downloader.Length > 0 && !choices.Downloaders.Contains(downloader, StringComparer.Ordinal))
            downloader = "";
        return new(downloader, (preference.SavePath ?? "").Trim());
    }
}

public sealed partial class MoviePilotService
{
    /// <summary>当前连接保存的 AniBT 下载默认值；没存过返回空串，调用方按 MoviePilot 默认处理。</summary>
    public MoviePilotAniBtDownloadPreference AniBtDownloadPreference()
    {
        var preferences = _settings.MoviePilot.AniBtDownloadPreferences;
        var key = AniBtDownloadPreferenceKey();
        return key is not null && preferences?.GetValueOrDefault(key) is { } saved
            ? new() { Downloader = saved.Downloader ?? "", SavePath = saved.SavePath ?? "" }
            : new();
    }

    /// <summary>
    /// 设置页写一份 AniBT 下载默认值。null 表示这一项不变，空串表示恢复 MoviePilot 默认；
    /// 只改内存，落盘由设置页那一趟统一的 Save/TrySave 负责，和连接卡其它字段一致。
    /// </summary>
    public void SetAniBtDownloadPreference(string? downloader = null, string? savePath = null)
    {
        var key = AniBtDownloadPreferenceKey();
        if (key is null) return;
        _settings.MoviePilot.AniBtDownloadPreferences ??= new(StringComparer.Ordinal);
        var preferences = _settings.MoviePilot.AniBtDownloadPreferences;
        var current = preferences.GetValueOrDefault(key);
        preferences[key] = new MoviePilotAniBtDownloadPreference
        {
            Downloader = (downloader ?? current?.Downloader ?? "").Trim(),
            SavePath = (savePath ?? current?.SavePath ?? "").Trim()
        };
    }

    private string? AniBtDownloadPreferenceKey()
    {
        if (!MoviePilotAddress.TryNormalize(_settings.MoviePilot.Url, out var address, out _) || address is null) return null;
        // 下载器名字和保存目录都属于那台服务器的配置；换服务器或换账号不能让旧名字顶上来。
        var identity = JsonSerializer.Serialize(new[]
        {
            address.AbsoluteUri,
            _settings.MoviePilot.Username?.Trim() ?? "",
            "anibt-download"
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }
}
