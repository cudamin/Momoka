using System.Text.Json;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Infrastructure;
using Momoka.Services;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>主线保存共用设置时保住常驻开发树的旧段，但不解释、激活或导出它。</summary>
internal static class LegacyLocalMediaArchiveTests
{
    private const string ProtectedMarker = "anonymous-opaque-ciphertext-7D42+/=";
    private const string FutureMarker = "anonymous-future-local-field";

    internal static void Register()
    {
        Test("旧本机配置存档：普通保存重读保留全部未知字段与加密字符串，不创建媒体目录或读取凭据", () =>
        {
            using var fixture = new Fixture();
            var expected = fixture.WriteLegacy();
            fixture.Paths.EnsureCreated();
            var settings = fixture.Store.LoadStrict();
            settings.Network.ProxyServer = "http://127.0.0.1:8686";
            fixture.Store.Save(settings);
            fixture.AssertArchive(expected);
            var reopened = fixture.Store.LoadStrict();
            Assert.Equal("http://127.0.0.1:8686", reopened.Network.ProxyServer);
            fixture.Store.Save(reopened);
            fixture.AssertArchive(expected);
            fixture.AssertPassive();
        });

        Test("旧本机配置存档：延迟保存与退出排空同样保留原段", () =>
        {
            using var queue = new UiQueue();
            queue.Run(async () =>
            {
                using var fixture = new Fixture();
                var expected = fixture.WriteLegacy();
                var settings = fixture.Store.LoadStrict();
                using var service = new SettingsService(fixture.Store, settings);
                service.ConfigureDeferredSave(work => { queue.Enqueue(work); return true; });
                settings.Playback.SubtitleScalePercent = 125;
                service.SaveDeferred();
                Assert.True(await service.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10)));
                fixture.AssertArchive(expected);
                Assert.Equal(125, fixture.Store.LoadStrict().Playback.SubtitleScalePercent);
                fixture.AssertPassive();
            });
        });

        Test("旧本机配置存档：偏好导出不带目录、令牌或旧段，导入与恢复默认保住当前存档", () =>
        {
            using var fixture = new Fixture();
            var expected = fixture.WriteLegacy();
            var settings = fixture.Store.LoadStrict();
            var backupPath = Path.Combine(fixture.Root, "preferences.json");
            fixture.Store.SaveBackup(backupPath, settings);
            var exported = File.ReadAllText(backupPath);
            using (var document = JsonDocument.Parse(exported))
                Assert.False(document.RootElement.TryGetProperty("LocalMedia", out _));
            Assert.False(exported.Contains(ProtectedMarker, StringComparison.Ordinal));
            Assert.False(exported.Contains(FutureMarker, StringComparison.Ordinal));
            Assert.False(exported.Contains(fixture.SourceDirectory, StringComparison.Ordinal));

            // 用户导入的旧备份即便带了另一份本机段，也只能改变可分享的偏好。
            File.WriteAllText(backupPath, JsonSerializer.Serialize(new
            {
                SchemaVersion = AppSettings.CurrentSchemaVersion,
                LocalMedia = new { ProtectedTmdbToken = "anonymous-other-ciphertext", Libraries = new[] { "other" } },
                Network = new { ProxyServer = "http://127.0.0.1:8787" }
            }));
            SettingsPreferences.Apply(settings, fixture.Store.ReadBackup(backupPath));
            fixture.Store.Save(settings);
            fixture.AssertArchive(expected);
            Assert.Equal("http://127.0.0.1:8787", fixture.Store.LoadStrict().Network.ProxyServer);
            SettingsReset.Restore(settings);
            fixture.Store.Save(settings);
            fixture.AssertArchive(expected);
            Assert.Equal("", fixture.Store.LoadStrict().Network.ProxyServer);
            fixture.AssertPassive();
        });

        Test("旧本机配置存档：新安装保存不生成本机段或元数据目录", () =>
        {
            using var fixture = new Fixture();
            fixture.Paths.EnsureCreated();
            fixture.Store.Save(SettingsMigration.NewDefaults());
            using var saved = JsonDocument.Parse(File.ReadAllText(fixture.Paths.SettingsFile));
            Assert.False(saved.RootElement.TryGetProperty("LocalMedia", out _));
            fixture.AssertPassive();
        });

        Test("旧本机配置存档：无法识别的历史段只往返保存，不解释为功能配置", () =>
        {
            using var fixture = new Fixture();
            foreach (var archived in new[] { "[]", "42", "\"anonymous-old-shape\"", "{\"Libraries\":false,\"Provider\":[]}" })
            {
                using var expected = JsonDocument.Parse(archived);
                File.WriteAllText(fixture.Paths.SettingsFile,
                    "{\"SchemaVersion\":" + AppSettings.CurrentSchemaVersion + ",\"LocalMedia\":" + archived + "}");
                fixture.Store.Save(fixture.Store.LoadStrict());
                fixture.AssertArchive(expected.RootElement);
            }
            fixture.AssertPassive();
        });
    }

    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("momoka-local-archive-").FullName;
        internal string SourceDirectory => Path.Combine(Root, "anonymous-source-media");
        internal AppPaths Paths { get; }
        internal SettingsStore Store { get; }
        private readonly DenySecrets _protector = new();
        private readonly RingBufferLogSink _log = new();

        internal Fixture()
        {
            Paths = new(Root);
            Store = new(Paths, _protector);
            Log.UseSink(_log);
        }

        internal JsonElement WriteLegacy()
        {
            var archive = JsonSerializer.SerializeToElement(new
            {
                Provider = "momoka",
                ProtectedTmdbToken = ProtectedMarker,
                SourceDirectory,
                MetadataDirectory = Path.Combine(Root, "anonymous-metadata"),
                Libraries = new[] { new { Id = "anonymous-library", Name = "匿名开发库", SourceDirectory, MonitorEnabled = true, ContentType = 2 } },
                FutureFields = new { Label = FutureMarker, Values = new object[] { 7, true, "unknown" } }
            });
            File.WriteAllText(Paths.SettingsFile, JsonSerializer.Serialize(new
            {
                SchemaVersion = AppSettings.CurrentSchemaVersion,
                DeviceId = "anonymous-device",
                LocalMedia = archive
            }));
            return archive;
        }

        internal void AssertArchive(JsonElement expected)
        {
            using var saved = JsonDocument.Parse(File.ReadAllText(Paths.SettingsFile));
            Assert.True(saved.RootElement.TryGetProperty("LocalMedia", out var actual), "保存丢失了常驻开发树的旧本机段");
            Assert.True(JsonElement.DeepEquals(expected, actual), "旧本机段结构或字段值变化");
        }

        internal void AssertPassive()
        {
            Assert.Equal(0, _protector.Calls, "存档不应调用凭据保护器");
            Assert.False(Directory.Exists(SourceDirectory));
            Assert.False(Directory.Exists(Path.Combine(Root, "metadata")));
            Assert.False(Directory.Exists(Path.Combine(Root, "anonymous-metadata")));
            var logs = string.Join('\n', _log.Snapshot().Select(entry => entry.ToString()));
            Assert.False(logs.Contains(ProtectedMarker, StringComparison.Ordinal), "日志包含存档加密字符串");
            Assert.False(logs.Contains(FutureMarker, StringComparison.Ordinal), "日志包含存档内容");
        }

        public void Dispose()
        {
            Log.UseSink(NullLogSink.Instance);
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class DenySecrets : ISecretProtector
    {
        internal int Calls { get; private set; }
        public string Protect(string plainText) { Calls++; throw new InvalidOperationException("存档不允许加密"); }
        public string Unprotect(string cipherText) { Calls++; throw new InvalidOperationException("存档不允许解密"); }
    }
}
