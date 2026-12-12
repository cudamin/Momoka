using System.IO;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Infrastructure;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ScrobblingSettingsTests
{
    internal static void Register()
    {
        Test("打格子设置：播放匹配不暴露手动添加关联入口", () =>
        {
            var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Momoka.Shell", "ViewModels", "SettingsViewModel.Scrobbling.cs"));
            Assert.DoesNotContain("添加作品关联", source);
            Assert.DoesNotContain("移除关联", source);
            Assert.DoesNotContain("ScrobblingMappingDialog", source);
        });

        Test("打格子弹窗：预取消不打开，显示期间取消才关闭且结束后退订", () =>
        {
            var shown = false;
            Assert.Throws<OperationCanceledException>(() => Momoka.Shell.Platform.CancelableDialog.ShowAsync(
                () => { shown = true; return Task.FromResult(1); }, () => { }, action => action(), new CancellationToken(true))
                .GetAwaiter().GetResult());
            Assert.False(shown);
            using var cancellation = new CancellationTokenSource();
            var closed = 0;
            var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.Throws<OperationCanceledException>(() => Momoka.Shell.Platform.CancelableDialog.ShowAsync(() =>
            {
                shown = true;
                cancellation.Cancel();
                return completion.Task;
            }, () =>
            {
                Assert.True(shown);
                closed++;
                completion.TrySetResult(0);
            }, action => action(), cancellation.Token).GetAwaiter().GetResult());
            Assert.Equal(1, closed);
            using var after = new CancellationTokenSource();
            Assert.Equal(3, Momoka.Shell.Platform.CancelableDialog.ShowAsync(() => Task.FromResult(3),
                () => closed++, action => action(), after.Token).GetAwaiter().GetResult());
            after.Cancel();
            Assert.Equal(1, closed);
        });
        Test("打格子配置：缺键和空分区均默认关闭", () =>
        {
            foreach (var json in new[] { "{\"SchemaVersion\":29}", "{\"SchemaVersion\":29,\"Scrobbling\":null}",
                "{\"SchemaVersion\":29,\"Scrobbling\":{\"Bangumi\":null}}" })
            {
                var settings = SettingsMigration.FromJson(json, PassthroughSecretProtector.Instance);
                Assert.False(settings.Scrobbling.Bangumi.Enabled);
                Assert.False(settings.Scrobbling.NotifyOnFailure);
                Assert.DoesNotContain("Mappings", JsonSerializer.Serialize(settings.Scrobbling));
            }
        });
        Test("打格子配置：旧配置里的豆瓣分区读入后丢弃，保存不再写出", () =>
        {
            var settings = SettingsMigration.FromJson(
                "{\"SchemaVersion\":29,\"Scrobbling\":{\"Bangumi\":{\"Enabled\":true,\"ProtectedAccessToken\":\"synthetic-placeholder\"},\"Douban\":{\"Enabled\":true}}}",
                PassthroughSecretProtector.Instance);
            Assert.True(settings.Scrobbling.Bangumi.Enabled);
            Assert.Equal("synthetic-placeholder", settings.Scrobbling.Bangumi.ProtectedAccessToken);
            var written = JsonSerializer.Serialize(settings.Scrobbling);
            Assert.DoesNotContain("Douban", written);
            Assert.DoesNotContain("豆瓣", written);
        });
        Test("打格子配置：显式空密文按损坏配置拒绝", () =>
            Assert.Throws<InvalidDataException>(() => SettingsMigration.FromJson(
                "{\"SchemaVersion\":29,\"Scrobbling\":{\"Bangumi\":{\"ProtectedAccessToken\":null}}}", PassthroughSecretProtector.Instance)));
        Test("打格子配置：旧媒体用户名忽略且不回写，密钥保留", () =>
        {
            var settings = SettingsMigration.FromJson(
                "{\"SchemaVersion\":29,\"Scrobbling\":{\"Bangumi\":{\"Enabled\":true,\"MediaServerUsername\":\"old-user\",\"ProtectedAccessToken\":\"synthetic-placeholder\"}}}",
                PassthroughSecretProtector.Instance);
            Assert.True(settings.Scrobbling.Bangumi.Enabled);
            Assert.Equal("synthetic-placeholder", settings.Scrobbling.Bangumi.ProtectedAccessToken);
            Assert.DoesNotContain("MediaServerUsername", JsonSerializer.Serialize(settings.Scrobbling));
        });
        Test("打格子配置：偏好备份和恢复不迁移本机连接", () =>
        {
            var settings = new AppSettings();
            settings.Scrobbling.Bangumi.Enabled = true;
            settings.Scrobbling.Bangumi.ProtectedAccessToken = "synthetic-protected-token";
            settings.Scrobbling.NotifyOnFailure = true;
            var json = JsonSerializer.Serialize(SettingsPreferences.ToBackupDocument(settings));
            Assert.DoesNotContain("synthetic-protected-token", json);
            var backup = SettingsMigration.FromJson(json, PassthroughSecretProtector.Instance);
            Assert.False(backup.Scrobbling.Bangumi.Enabled);
            Assert.True(backup.Scrobbling.NotifyOnFailure);
            SettingsPreferences.Apply(settings, new AppSettings());
            Assert.False(settings.Scrobbling.NotifyOnFailure);
            SettingsPreferences.Apply(settings, backup);
            Assert.True(settings.Scrobbling.NotifyOnFailure);
            Assert.True(settings.Scrobbling.Bangumi.Enabled);
            Assert.Equal("synthetic-protected-token", settings.Scrobbling.Bangumi.ProtectedAccessToken);
        });
        Test("打格子设置：Windows 通知开关保存重读，拒绝无效值", () =>
        {
            var directory = Directory.CreateTempSubdirectory("momoka-scrobbling-notification");
            try
            {
                var paths = new AppPaths(directory.FullName);
                var store = new SettingsStore(paths, PassthroughSecretProtector.Instance);
                var settings = store.Load();
                Assert.False(settings.Scrobbling.NotifyOnFailure);
                settings.Scrobbling.NotifyOnFailure = true;
                store.Save(settings);
                Assert.True(new SettingsStore(paths, PassthroughSecretProtector.Instance).Load().Scrobbling.NotifyOnFailure);
                Assert.Throws<JsonException>(() => SettingsMigration.FromJson(
                    "{\"SchemaVersion\":29,\"Scrobbling\":{\"NotifyOnFailure\":\"invalid\"}}", PassthroughSecretProtector.Instance));
            }
            finally { directory.Delete(recursive: true); }
        });
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new InvalidOperationException("本树源码缺失");
    }
}
