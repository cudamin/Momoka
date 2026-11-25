using System.Text.Json;
using Momoka.Configuration;
using Momoka.LocalMedia;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class LocalMediaSettingsTests
{
    internal static void Register()
    {
        Test("本地库类型：三种内容类型复制和保存重读", () =>
        {
            foreach (var type in Enum.GetValues<LocalMediaLibraryType>())
            {
                var library = new LocalMediaLibrarySettings { ContentType = type };
                Assert.Equal(type, library.Copy().ContentType);
                var settings = new AppSettings();
                settings.LocalMedia.Libraries.Add(library);
                var restored = SettingsMigration.FromJson(JsonSerializer.Serialize(settings), PassthroughSecretProtector.Instance);
                Assert.Equal(type, restored.LocalMedia.Libraries.Single().ContentType);
            }
        });
        Test("本地库类型：旧库缺字段与旧单目录继续混合内容", () =>
        {
            var old = JsonSerializer.Deserialize<LocalMediaLibrarySettings>("{}")!;
            Assert.Equal(LocalMediaLibraryType.Mixed, old.ContentType);
            var settings = new LocalMediaSettings { SourceDirectory = @"C:\fixture\movies" };
            LocalLibrarySettingsMigration.Normalize(settings);
            Assert.Equal(LocalMediaLibraryType.Mixed, settings.Libraries.Single().ContentType);
        });
        Test("本地库类型：固定类型拒绝相反结果，混合接受两种", () =>
        {
            foreach (var media in Enum.GetValues<LocalMediaType>()) LocalLibraryContent.EnsureMatches(LocalMediaLibraryType.Mixed, media);
            LocalLibraryContent.EnsureMatches(LocalMediaLibraryType.Movies, LocalMediaType.Movie);
            LocalLibraryContent.EnsureMatches(LocalMediaLibraryType.Series, LocalMediaType.Episode);
            Assert.Throws<InvalidOperationException>(() => LocalLibraryContent.EnsureMatches(LocalMediaLibraryType.Movies, LocalMediaType.Episode));
            Assert.Throws<InvalidOperationException>(() => LocalLibraryContent.EnsureMatches(LocalMediaLibraryType.Series, LocalMediaType.Movie));
            Assert.Throws<InvalidOperationException>(() => LocalLibraryContent.Validate((LocalMediaLibraryType)99));
        });
        Test("本地库类型：按库解析，电视剧缺季集不猜默认值", () =>
        {
            var movie = LocalLibraryContent.Parse("Example.2026.mkv", LocalMediaLibraryType.Movies);
            Assert.False(movie.IsSeries);
            Assert.Equal("", movie.Problem);
            var series = LocalLibraryContent.Parse("Example.S02E03.mkv", LocalMediaLibraryType.Series);
            Assert.True(series.IsSeries);
            Assert.Equal("", series.Problem);
            var missing = LocalLibraryContent.Parse("Example.2026.mkv", LocalMediaLibraryType.Series);
            Assert.True(missing.IsSeries);
            Assert.Null(missing.Season);
            Assert.Null(missing.Episode);
            Assert.Contains("缺少", missing.Problem);
            Assert.Contains("季集标记", LocalLibraryContent.Parse("Example.S02E03.mkv", LocalMediaLibraryType.Movies).Problem);
            Assert.Contains("多集", LocalLibraryContent.Parse("Example.S01E01-E02.mkv", LocalMediaLibraryType.Series).Problem);
            Assert.True(LocalLibraryContent.Parse("Example.S02E03.mkv", LocalMediaLibraryType.Mixed).IsSeries);
            Assert.False(LocalLibraryContent.Parse("Example.2026.mkv", LocalMediaLibraryType.Mixed).IsSeries);
        });
        Test("本地媒体库：旧单目录迁移一次且多个库独立保存", () =>
        {
            var property = typeof(LocalMediaSettings).GetProperty("Libraries");
            Assert.NotNull(property, "缺少多个媒体库配置");
            var settings = new AppSettings();
            settings.LocalMedia.SourceDirectory = @"C:\fixture\movies";
            var normalized = SettingsMigration.Normalize(settings);
            var libraries = ((System.Collections.IList)property!.GetValue(normalized.LocalMedia)!);
            Assert.Equal(1, libraries.Count);
            var item = libraries[0]!;
            Assert.Equal(@"C:\fixture\movies", item.GetType().GetProperty("SourceDirectory")!.GetValue(item));
            Assert.Equal(false, item.GetType().GetProperty("MonitorEnabled")!.GetValue(item), "迁移不能偷偷启用已有目录监控");
            SettingsMigration.Normalize(settings);
            Assert.Equal(1, libraries.Count);
            var restored = SettingsMigration.FromJson(JsonSerializer.Serialize(settings), PassthroughSecretProtector.Instance);
            Assert.Equal(1, ((System.Collections.IList)property.GetValue(restored.LocalMedia)!).Count);
            Assert.Equal(0, ((System.Collections.IList)property.GetValue(SettingsPreferences.ToBackupDocument(settings).LocalMedia)!).Count);
        });
        Test("本机整理：目录、识别方式与元数据目录持久化，不进入可分享配置", () =>
        {
            var settings = new AppSettings();
            var property = typeof(AppSettings).GetProperty("LocalMedia");
            Assert.NotNull(property, "缺少独立本机整理设置");
            var local = property!.GetValue(settings)!;
            var type = local.GetType();
            foreach (var name in new[] { "Provider", "Recursive", "MetadataDirectory", "ProtectedTmdbToken", "Libraries" })
                Assert.NotNull(type.GetProperty(name), "缺少本机整理设置：" + name);
            type.GetProperty("Provider")!.SetValue(local, "moviepilot");
            type.GetProperty("Recursive")!.SetValue(local, false);
            type.GetProperty("MetadataDirectory")!.SetValue(local, @"D:\fixture\metadata");
            type.GetProperty("ProtectedTmdbToken")!.SetValue(local, "encrypted-fixture");
            var restored = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
            var reread = property.GetValue(restored)!;
            Assert.Equal("moviepilot", type.GetProperty("Provider")!.GetValue(reread));
            Assert.Equal(false, type.GetProperty("Recursive")!.GetValue(reread));
            Assert.Equal(@"D:\fixture\metadata", type.GetProperty("MetadataDirectory")!.GetValue(reread));
            var backup = property.GetValue(SettingsPreferences.ToBackupDocument(settings))!;
            Assert.Equal("", type.GetProperty("MetadataDirectory")!.GetValue(backup));
            Assert.Equal("", type.GetProperty("ProtectedTmdbToken")!.GetValue(backup));
            SettingsPreferences.Apply(settings, new());
            Assert.Equal(@"D:\fixture\metadata", type.GetProperty("MetadataDirectory")!.GetValue(local));
        });
        Test("本机整理：旧链接与目标字段不再出现在媒体库模型", () =>
        {
            Assert.Null(typeof(LocalMediaLibrarySettings).GetProperty("TargetDirectory"));
            Assert.Null(typeof(LocalMediaLibrarySettings).GetProperty("Method"));
            Assert.Null(typeof(LocalMediaLibrarySettings).GetProperty("Provider"));
        });
    }
}
