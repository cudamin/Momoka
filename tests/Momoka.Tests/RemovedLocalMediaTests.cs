using Momoka.Infrastructure;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

// Contracts for the retired product surface; legacy settings preservation has its own behavior suite.
internal static class RemovedLocalMediaTests
{
    internal static void Register()
    {
        Test("退役本机整理：不再提供专用探针分区，普通播放与服务器整理保留", () =>
        {
            Assert.False(ShellProbeSections.IsKnown("local-media"));
            Assert.True(ShellProbeSections.IsKnown(ShellProbeSections.Playback));
            Assert.True(ShellProbeSections.IsKnown(ShellProbeSections.MoviePilot));
            Assert.True(typeof(Momoka.Playback.PlaybackService).GetMethod("PlayLocalAsync") is not null);
            Assert.True(Source("src/Momoka.Shell/ShellNavigationProbe.ManualOrganize.cs")
                .Contains("MoviePilotManualOrganizeAsync", StringComparison.Ordinal));
        });
        Test("退役本机整理：专用页面服务和首页接线全部移除", () =>
        {
            foreach (var file in new[]
            {
                "src/Momoka.Shell/Views/LocalMediaPage.xaml",
                "src/Momoka.Shell/Views/LocalLibraryPage.xaml",
                "src/Momoka.Shell/Services/LocalLibraryCoordinator.cs",
                "src/Momoka.Shell/ViewModels/HomeViewModel.LocalLibraries.cs",
                "src/Momoka.Shell/ShellNavigationProbe.LocalMedia.cs"
            }) Assert.False(File.Exists(Path.Combine(Root(), file)), file);
            Assert.False(Source("src/Momoka.Shell/App.xaml.cs").Contains("LocalLibraryCoordinator", StringComparison.Ordinal));
            Assert.False(Source("src/Momoka.Shell/Views/HomePage.xaml.cs").Contains("OpenLocalLibrary", StringComparison.Ordinal));
            Assert.False(Source("src/Momoka.Shell/ViewModels/HomeViewModel.cs").Contains("LocalLibrary", StringComparison.Ordinal));
        });
    }

    private static string Source(string path) => File.ReadAllText(Path.Combine(Root(), path));

    private static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) return directory.FullName;
        throw new DirectoryNotFoundException("未找到当前 Momoka 工作树");
    }
}
