using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class ProbeAssetResolutionTests
{
    internal static void Register()
    {
        Test("千片库夹具：只补读库内单项，保留影片身份、封面和完整预览资料", () =>
        {
            const string prefix = "/media/emby/Users/user/Items/motion-";
            foreach (var index in new[] { 0, 6, 999 })
            {
                var detail = ShellNavigationProbe.MotionDetail(prefix + index, 1000)!;
                Assert.NotNull(detail);
                Assert.Equal($"motion-{index}", detail.Id);
                Assert.Equal($"匿名影片 {index + 1}", detail.Name);
                Assert.Equal("motion", detail.ImageTags["Primary"]);
                Assert.Contains(detail.Name, detail.Overview!);
                Assert.True(detail.Genres.Count > 0 && detail.CommunityRating > 0 && detail.LocalTrailerCount == 0);
            }
            foreach (var suffix in new[] { "", "-1", "01", "1000", "6/Images/Primary", "6/", "6X" })
                Assert.Null(ShellNavigationProbe.MotionDetail(prefix + suffix, 1000));
            Assert.Null(ShellNavigationProbe.MotionDetail("/media/emby/Items/motion-6", 1000));
        });
        Test("媒体库探针：预览必须读回单项资料，首字跳转核可见海报并保留灰格证据", () =>
        {
            var motion = Read("src/Momoka.Shell/ShellNavigationProbe.MotionBrowse.cs");
            Assert.Contains("MotionDetail(", motion);
            Assert.Contains("PreviewDetailsLoaded: true", motion);
            var jump = Read("src/Momoka.Shell/ShellNavigationProbe.LibraryBrowse.cs");
            Assert.Contains("library-alpha-posters.json", jump);
            Assert.Contains("repeater.TryGetElement(index)", jump);
            Assert.Contains("repeater.GetElementIndex(container)", jump);
            Assert.Contains("Require(unresolved.Count == 0", jump);
        });
        Test("探针夹具：探测输出目录的 ProbeAssets 优先于配置目录和仓库原件", () =>
        {
            using var scope = new TempScope();
            var executable = scope.Folder("app");
            var asset = scope.Folder("configured");
            scope.Write(Path.Combine(executable, "ProbeAssets", "store-trailer.mp4"), "local");
            scope.Write(Path.Combine(asset, "store-trailer.mp4"), "configured");
            scope.Write(Path.Combine(scope.Root, "tests", "fixtures", "store-trailer.mp4"), "repository");
            var resolved = ShellNavigationProbe.ResolveProbeAsset("store-trailer.mp4", executable, asset);
            Assert.Equal(Path.Combine(executable, "ProbeAssets", "store-trailer.mp4"), resolved);
            Assert.Equal("local", File.ReadAllText(resolved));
        });
        Test("探针夹具：发布件缺少 ProbeAssets 时回落到配置目录或本树 tests/fixtures", () =>
        {
            using var scope = new TempScope();
            var executable = scope.Folder("artifacts/publish/win-x64");
            var asset = scope.Folder("configured");
            var repositoryFixture = Path.Combine(scope.Root, "tests", "fixtures", "store-trailer.mp4");
            scope.Write(repositoryFixture, "repository");
            Assert.Equal(Path.GetFullPath(repositoryFixture),
                ShellNavigationProbe.ResolveProbeAsset("store-trailer.mp4", executable, configuredAssets: null));
            scope.Write(Path.Combine(asset, "store-trailer.mp4"), "configured");
            Assert.Equal(Path.Combine(asset, "store-trailer.mp4"),
                ShellNavigationProbe.ResolveProbeAsset("store-trailer.mp4", executable, asset));
        });
        Test("探针夹具：缺失时抛出可操作错误，不放行成通过", () =>
        {
            using var scope = new TempScope();
            var executable = scope.Folder("empty-output");
            const string missing = "missing-probe-fixture-does-not-exist.mp4";
            var error = Assert.Catch<FileNotFoundException>(
                () => ShellNavigationProbe.ResolveProbeAsset(missing, executable, configuredAssets: null));
            Assert.Contains(missing, error.Message);
            Assert.Contains("MomokaProbeAssets", error.Message);
            Assert.Contains(ShellNavigationProbe.ProbeAssetEnvironment, error.Message);
        });
        Test("探针夹具：拒绝路径分隔符与点目录，防止逃出夹具范围", () =>
        {
            using var scope = new TempScope();
            var executable = scope.Folder("app");
            foreach (var name in new[] { "sub/store-trailer.mp4", "sub\\store-trailer.mp4", ".", "..", " ", "" })
                Assert.Throws<ArgumentException>(() => ShellNavigationProbe.ResolveProbeAsset(name, executable, configuredAssets: null));
        });
        Test("探针夹具：Shell 项目只在探测/开发配置复制输出，且永不进入发布目录", () =>
        {
            var project = Read("src/Momoka.Shell/Momoka.Shell.csproj");
            Assert.Contains("<MomokaProbeAssets Condition=\"'$(MomokaProbeAssets)' == '' and '$(Configuration)' == 'Debug'\">true</MomokaProbeAssets>", project);
            Assert.Contains("<MomokaProbeAssets Condition=\"'$(MomokaProbeAssets)' == ''\">false</MomokaProbeAssets>", project);
            Assert.Contains("<ItemGroup Condition=\"'$(MomokaProbeAssets)' == 'true'\">", project);
            Assert.Contains("Link=\"ProbeAssets\\store-trailer.mp4\" CopyToOutputDirectory=\"PreserveNewest\" CopyToPublishDirectory=\"Never\"", project);
            Assert.DoesNotContain("Link=\"ProbeAssets\\store-trailer.mp4\" CopyToOutputDirectory=\"PreserveNewest\" CopyToPublishDirectory=\"PreserveNewest\"", project);
            var storeTrailer = Read("src/Momoka.Shell/ShellNavigationProbe.StoreTrailer.cs");
            var storeTrailerWeb = Read("src/Momoka.Shell/ShellNavigationProbe.StoreTrailerWeb.cs");
            Assert.Contains("ResolveProbeAsset(\"store-trailer.mp4\")", storeTrailer);
            Assert.Contains("ResolveProbeAsset(\"store-trailer.mp4\")", storeTrailerWeb);
            Assert.DoesNotContain("AppContext.BaseDirectory, \"ProbeAssets\"", storeTrailer);
            Assert.DoesNotContain("AppContext.BaseDirectory, \"ProbeAssets\"", storeTrailerWeb);
        });
        Test("发布验证：发布根混入 ProbeAssets、测试视频或夹具副本时拒绝", () =>
        {
            var guard = Read("tools/verify-publish.ps1");
            Assert.Contains("ProbeAssets", guard);
            Assert.Contains("测试夹具目录", guard);
            Assert.Contains("测试视频或夹具文件", guard);
            Assert.Contains("与匿名测试夹具同字节的文件", guard);
            Assert.Contains("tests\\fixtures", guard);
            var test = Read("tools/test-mpv-payload.ps1");
            Assert.Contains("probe asset directory rejects publish", test);
            Assert.Contains("video extension rejects publish", test);
            Assert.Contains("renamed same-byte fixture copy rejects publish", test);
        });
        Test("探针发布隔离方案：覆盖生产类残留点、元数据隔离与 bin/obj 输出隔离", () =>
        {
            var plan = Read("docs/探针与自检发布隔离方案.md");
            Assert.Contains("SettingsViewModel.Tools.cs", plan);
            Assert.Contains("SubtitleDialog.xaml.cs", plan);
            Assert.Contains("SubtitleProbeActive", plan);
            Assert.Contains("--probe-smtc", plan);
            Assert.Contains("Momoka.SelfCheckIsolation=1", plan);
            Assert.Contains("Momoka.Probes=0", plan);
            Assert.Contains("AgreementsTests.cs", plan);
            Assert.Contains("StartupReapplyNoticeTests.cs", plan);
            Assert.Contains("OutputPath", plan);
            Assert.Contains("IntermediateOutputPath", plan);
            Assert.DoesNotContain("--probe-media-session", plan);
            Assert.DoesNotContain("随探索剥离", plan);
        });
    }

    private static string Read(string relative)
    {
        for (var root = new DirectoryInfo(AppContext.BaseDirectory); root is not null; root = root.Parent)
            if (File.Exists(Path.Combine(root.FullName, "Momoka.sln"))) return File.ReadAllText(Path.Combine(root.FullName, relative));
        throw new AssertionException("找不到本树测试源");
    }

    private sealed class TempScope : IDisposable
    {
        private readonly FixtureDirectory _temp = new();
        internal string Root => _temp.FullName;

        internal string Folder(string relative)
        {
            var path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            System.IO.Directory.CreateDirectory(path);
            return path;
        }

        internal void Write(string path, string content)
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        public void Dispose() => _temp.Dispose();
    }
}
