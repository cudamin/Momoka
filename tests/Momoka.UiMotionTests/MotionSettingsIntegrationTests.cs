using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
using Momoka.Configuration;
using Momoka.Infrastructure;
using Momoka.Services;
using Momoka.Shell;
using Momoka.Shell.Views;
using Windows.UI.ViewManagement;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class MotionSettingsIntegrationTests
{
    internal static void Register()
    {
        foreach (var level in Enum.GetValues<UiAnimationLevel>())
            foreach (var gpu in new[] { false, true })
                Test($"系统关动画下启动、导出、恢复默认、导入和重启，系统恢复时只允许下一次主动入场 {level} GPU {gpu}", () =>
                    Verify(level, gpu));
    }

    private static void Verify(UiAnimationLevel level, bool gpu)
    {
        Storyboard.Reset();
        UISettings.Reset();
        HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
        using var temp = new FixtureDirectory();
        var paths = new AppPaths(temp.FullName);
        var store = new SettingsStore(paths, PassthroughSecretProtector.Instance);
        var original = store.Load();
        original.Ui.AnimationLevel = level;
        original.Ui.GpuAnimationsEnabled = gpu;
        original.Ui.WindowLeft = 277;
        store.Save(original);
        var export = Path.Combine(temp.FullName, "export.json");
        var page = new FrameworkElement();
        var changed = 0;
        var apps = 0;
        void PreferencesChanged() => changed++;
        void ShellChanged(UiSettings settings) => apps++;
        HomeMotion.PreferenceChanged += PreferencesChanged;
        ShellPrefs.Changed += ShellChanged;
        try
        {
            UISettings.SetAnimationsEnabled(false);
            using var service = new SettingsService(store, store.Load());
            var ui = service.Settings.Ui;
            ShellPrefs.ApplyMotion(ui);
            var expectedChanges = level == UiAnimationLevel.Full && !gpu ? 0 : 1;
            Check(level, gpu, enabled: false, expectedChanges, 0);
            HomeMotion.Reveal(page);
            Assert.Equal(1d, page.Opacity);
            Assert.Equal(0, Storyboard.Count);
            service.ExportPreferences(export);
            Assert.Equal(level, service.ReadBackup(export).Ui.AnimationLevel);
            Assert.Equal(gpu, service.ReadBackup(export).Ui.GpuAnimationsEnabled);
            SettingsReset.Restore(service.Settings);
            Assert.True(service.TrySave());
            ShellPrefs.Apply(ui);
            Check(UiAnimationLevel.Full, false, enabled: false, expectedChanges * 2, 1);
            SettingsPreferences.Apply(service.Settings, service.ReadBackup(export));
            Assert.True(service.TrySave());
            ShellPrefs.Apply(ui);
            Check(level, gpu, enabled: false, expectedChanges * 3, 2);
            var before = File.ReadAllBytes(paths.SettingsFile);
            var restart = new SettingsStore(paths, PassthroughSecretProtector.Instance).Load();
            ShellPrefs.ApplyMotion(restart.Ui);
            UISettings.SetAnimationsEnabled(true);
            Check(level, gpu, enabled: true, expectedChanges * 3, 2);
            Assert.True(File.ReadAllBytes(paths.SettingsFile).SequenceEqual(before));
            Assert.True(ReferenceEquals(ui, service.Settings.Ui));
            Assert.Equal(0, Storyboard.Count);
            HomeMotion.Reveal(page);
            Assert.Equal(level == UiAnimationLevel.Off ? 0 : 1, Storyboard.Count);
            if (level != UiAnimationLevel.Off)
                Assert.Equal(level == UiAnimationLevel.Reduced ? 1 : 2, HomeMotion.CurrentBoard(page)!.Children.Count);
        }
        finally
        {
            HomeMotion.PreferenceChanged -= PreferencesChanged;
            ShellPrefs.Changed -= ShellChanged;
            HomeMotion.Stop(page);
            UISettings.SetAnimationsEnabled(true);
            HomeMotion.ApplyPreference(UiAnimationLevel.Full, false);
        }

        void Check(UiAnimationLevel saved, bool savedGpu, bool enabled, int notifications, int reapplications)
        {
            var disk = store.LoadStrict().Ui;
            Assert.Equal(277, disk.WindowLeft);
            Assert.Equal(saved, disk.AnimationLevel);
            Assert.Equal(savedGpu, disk.GpuAnimationsEnabled);
            Assert.Equal(saved, HomeMotion.PreferenceLevel);
            Assert.Equal(savedGpu, HomeMotion.GpuPreferenceEnabled);
            Assert.Equal(enabled ? saved : UiAnimationLevel.Off, HomeMotion.EffectiveLevel);
            Assert.Equal(enabled && saved == UiAnimationLevel.Full, HomeMotion.ConnectedAnimationsEnabled);
            Assert.Equal(enabled && saved == UiAnimationLevel.Full, HomeMotion.DecorativeAnimationsEnabled);
            Assert.Equal(enabled && saved != UiAnimationLevel.Off, HomeMotion.AnimationsEnabled);
            Assert.Equal(notifications, changed);
            Assert.Equal(reapplications, apps);
        }
    }
}
