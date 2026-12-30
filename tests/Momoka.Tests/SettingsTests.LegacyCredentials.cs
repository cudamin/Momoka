using System.Text;
using System.Text.Json;
using Momoka.Configuration;
using Momoka.Diagnostics;
using Momoka.Infrastructure;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static partial class SettingsTests
{
    private const string LegacyToken = "anonymous-legacy-settings-token-7a5d";

    private static void RegisterLegacyCredentialMigration()
    {
        foreach (var grouped in new[] { false, true })
        {
            var form = grouped ? "服务器列表" : "单服务器";
            Test($"旧设置迁移（{form}）：首写后主备均可恢复受保护的账号", () =>
            {
                using var fixture = new LegacyCredentialFixture(grouped);
                var loaded = fixture.Store.Load();
                fixture.AssertAccount(loaded);
                loaded.DeviceId = "after-edit";
                if (grouped)
                {
                    fixture.Store.RegisterDeferredChange();
                    var snapshot = fixture.Store.CapturePendingSave(loaded)
                        ?? throw new InvalidOperationException("没有延迟保存快照");
                    Assert.True(fixture.Store.TrySaveSnapshot(snapshot));
                }
                else
                {
                    fixture.Store.Save(loaded);
                }

                fixture.AssertProtectedFiles();
                var current = new SettingsStore(fixture.Paths, fixture.Secrets).LoadStrict();
                Assert.Equal("after-edit", current.DeviceId);
                Assert.Equal(loaded.LastServerId, current.LastServerId);
                Assert.Equal(loaded.LastAccountId, current.LastAccountId);
                fixture.AssertAccount(current);
                File.Delete(fixture.Paths.SettingsFile);
                var recovered = new SettingsStore(fixture.Paths, fixture.Secrets).Load();
                Assert.False(recovered.DeviceId == "after-edit", "备份应保留保存前的设置");
                Assert.Equal(loaded.LastServerId, recovered.LastServerId);
                Assert.Equal(loaded.LastAccountId, recovered.LastAccountId);
                fixture.AssertAccount(recovered);
            });

            Test($"旧设置迁移（{form}）：写盘失败保留原件，解锁后可以重试", () =>
            {
                using var fixture = new LegacyCredentialFixture(grouped);
                var loaded = fixture.Store.Load();
                using (new FileStream(fixture.Paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert.Throws<IOException>(() => fixture.Store.Save(loaded));
                    Assert.True(fixture.Store.HasUnsavedChanges);
                    Assert.Equal(fixture.Document, File.ReadAllText(fixture.Paths.SettingsFile));
                    if (File.Exists(fixture.Paths.SettingsBackupFile))
                        Assert.DoesNotContain(LegacyToken, File.ReadAllText(fixture.Paths.SettingsBackupFile));
                }

                fixture.Store.Save(loaded);
                fixture.AssertProtectedFiles();
                fixture.AssertAccount(new SettingsStore(fixture.Paths, fixture.Secrets).Load());
            });

            Test($"旧设置迁移（{form}）：保护器失败保留原件与回退状态", () =>
            {
                using var fixture = new LegacyCredentialFixture(grouped);
                fixture.Secrets.Failure = grouped ? _ => "" : value => throw new IOException(value);
                if (grouped)
                {
                    var backup = SettingsMigration.NewDefaults();
                    backup.DeviceId = "compatible-backup";
                    File.WriteAllText(fixture.Paths.SettingsBackupFile, JsonSerializer.Serialize(backup, SettingsSerializer.WriteOptions));
                }

                var logs = new RingBufferLogSink();
                Log.UseSink(logs);
                try
                {
                    var fallback = fixture.Store.Load();
                    Assert.Equal(SettingsSavePause.LegacyProtection, fixture.Store.SavePause);
                    Assert.Null(fallback.ResolveLastAccount());
                    if (grouped) Assert.Equal("compatible-backup", fallback.DeviceId);
                    var error = Assert.Catch<IOException>(() => fixture.Store.Save(fallback));
                    Assert.DoesNotContain(LegacyToken, error.ToString());
                    foreach (var entry in logs.Snapshot())
                        Assert.DoesNotContain(LegacyToken, entry.ToString());
                }
                finally { Log.UseSink(NullLogSink.Instance); }
                Assert.Equal(fixture.Document, File.ReadAllText(fixture.Paths.SettingsFile));
                Assert.Equal(grouped, File.Exists(fixture.Paths.SettingsBackupFile));

                fixture.Secrets.Failure = null;
                var store = new SettingsStore(fixture.Paths, fixture.Secrets);
                var retry = store.Load();
                Assert.Equal(SettingsSavePause.None, store.SavePause);
                if (!grouped)
                {
                    fixture.AssertAccount(retry);
                    return;
                }

                var existingBackup = File.ReadAllText(fixture.Paths.SettingsBackupFile);
                store.Save(retry);
                Assert.Equal("compatible-backup", store.LoadStrict().DeviceId);
                Assert.Equal(existingBackup, File.ReadAllText(fixture.Paths.SettingsBackupFile));
                Assert.DoesNotContain(LegacyToken, File.ReadAllText(fixture.Paths.SettingsLegacyRecoveryFile));
                File.Delete(fixture.Paths.SettingsFile);
                File.Delete(fixture.Paths.SettingsBackupFile);
                var recovery = new SettingsStore(fixture.Paths, fixture.Secrets);
                Assert.Equal(fixture.Paths.Root, AppPaths.ResolveProfile([fixture.Paths.Root, Path.GetTempPath()]).Root);
                fixture.AssertAccount(recovery.Load());
            });
        }

        Test("旧设置迁移：只剩旧恢复备份时保留账号并加密备份", () =>
        {
            using var fixture = new LegacyCredentialFixture(grouped: true);
            File.Move(fixture.Paths.SettingsFile, fixture.Paths.SettingsBackupFile);
            fixture.Secrets.Failure = _ => throw new IOException("匿名保护故障");
            Assert.Null(fixture.Store.Load().ResolveLastAccount());
            Assert.Null(fixture.Store.PrepareStartupData([fixture.Paths.Root]));
            Assert.Equal(fixture.Document, File.ReadAllText(fixture.Paths.SettingsBackupFile));
            Assert.False(File.Exists(fixture.Paths.SettingsFile));

            fixture.Secrets.Failure = null;
            var store = new SettingsStore(fixture.Paths, fixture.Secrets);
            var loaded = store.Load();
            fixture.AssertAccount(loaded);
            store.Save(loaded);
            fixture.AssertProtectedFiles();
            File.Delete(fixture.Paths.SettingsFile);
            fixture.AssertAccount(new SettingsStore(fixture.Paths, fixture.Secrets).Load());
        });

        Test("旧设置迁移：主备均为旧格式时加密并分别保留账号", () =>
        {
            using var fixture = new LegacyCredentialFixture(grouped: true);
            File.WriteAllText(fixture.Paths.SettingsBackupFile, fixture.Document.Replace(
                "legacy-account", "backup-account", StringComparison.Ordinal));
            var loaded = fixture.Store.Load();
            using (new FileStream(fixture.Paths.SettingsFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Throws<IOException>(() => fixture.Store.Save(loaded));
            Assert.Equal(fixture.Document, File.ReadAllText(fixture.Paths.SettingsFile));
            Assert.Equal("legacy-account", new SettingsStore(fixture.Paths, fixture.Secrets).Load().LastAccountId);
            fixture.Store.Save(loaded);
            fixture.AssertProtectedFiles();
            Assert.Equal("legacy-account", fixture.Store.LoadStrict().LastAccountId);
            File.Delete(fixture.Paths.SettingsFile);
            Assert.Equal("legacy-account", fixture.Store.Load().LastAccountId);
            File.Delete(fixture.Paths.SettingsBackupFile);
            Assert.Equal("backup-account", fixture.Store.Load().LastAccountId);
        });

        Test("严格读取：版本字段大小写兼容且不经过旧凭据保护器", () =>
        {
            using var fixture = new LegacyCredentialFixture(grouped: true);
            fixture.Secrets.Failure = _ => throw new InvalidOperationException("当前格式不应重新加密");
            var json = $$"""
                {"schemaVersion":{{AppSettings.CurrentSchemaVersion}},"DeviceId":"strict-fixture","Ui":{"CarouselSeconds":9} }
                """;
            File.WriteAllText(fixture.Paths.SettingsFile, json);
            Assert.Equal("strict-fixture", fixture.Store.LoadStrict().DeviceId);
            Assert.Equal("strict-fixture", fixture.Store.ReadBackup(fixture.Paths.SettingsFile).DeviceId);
            File.WriteAllText(fixture.Paths.SettingsFile, """{"schemaVersion":1,"SchemaVersion":28,"Ui":{"CarouselSeconds":9}}""");
            Assert.Throws<InvalidDataException>(() => fixture.Store.LoadStrict());
            Assert.Throws<InvalidDataException>(() => fixture.Store.ReadBackup(fixture.Paths.SettingsFile));
            File.WriteAllText(fixture.Paths.SettingsFile, fixture.Document);
            Assert.Throws<InvalidDataException>(() => fixture.Store.LoadStrict());
            Assert.Throws<InvalidDataException>(() => fixture.Store.ReadBackup(fixture.Paths.SettingsFile));
        });
    }

    private sealed class LegacyCredentialFixture : IDisposable
    {
        private readonly FixtureDirectory _temp = new();

        internal LegacyCredentialFixture(bool grouped)
        {
            Paths = new AppPaths(_temp.FullName);
            Store = new SettingsStore(Paths, Secrets);
            Document = grouped
                ? $$"""{"SchemaVersion":1,"Servers":[{"Id":"legacy-server","Url":"http://localhost:8096","Accounts":[{"Id":"legacy-account","Username":"fixture","AccessToken":"{{LegacyToken}}"}]}]}"""
                : $$"""{"ServerUrl":"http://localhost:8096","Username":"fixture","AccessToken":"{{LegacyToken}}"}""";
            File.WriteAllText(Paths.SettingsFile, Document);
        }

        internal AppPaths Paths { get; }
        internal SettingsStore Store { get; }
        internal LegacyCredentialProtector Secrets { get; } = new();
        internal string Document { get; }

        internal void AssertAccount(AppSettings settings)
        {
            var account = settings.ResolveLastAccount() ?? throw new InvalidOperationException("缺少迁移账号");
            Assert.Equal("fixture", account.Username);
            Assert.Equal(LegacyToken, new CredentialVault(Secrets).GetAccessToken(account));
        }

        internal void AssertProtectedFiles()
        {
            foreach (var file in new[] { Paths.SettingsFile, Paths.SettingsBackupFile })
                Assert.DoesNotContain(LegacyToken, File.ReadAllText(file), Path.GetFileName(file));
        }

        public void Dispose() => _temp.Dispose();
    }

    private sealed class LegacyCredentialProtector : ISecretProtector
    {
        internal Func<string, string>? Failure { get; set; }
        public string Protect(string plainText) =>
            Failure?.Invoke(plainText) ?? Convert.ToBase64String(Encoding.UTF8.GetBytes(plainText));
        public string Unprotect(string cipherText) => Encoding.UTF8.GetString(Convert.FromBase64String(cipherText));
    }
}
