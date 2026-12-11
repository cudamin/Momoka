using System.Diagnostics;
using System.Net;
using System.Xml.Linq;
using Momoka.Configuration;
using Momoka.Shell.Localization;
using Momoka.Updates;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

/// <summary>
/// 「开启应用后自动检查有没有新版本」那件事的判据：发布源上的 tag 怎么读、和手上这一版怎么比、清单怎么挑、
/// 哪一版才算得上「可以自动提示的正式稳定版」。
/// <para>
/// 每一处错法屏上都不出声。tag 认错了就是永远查不到更新（用户以为这个功能坏了，或者以为确实没有新版）；
/// 版本号不补齐就是同一版被反复提示；把读不出来的正文当成「一版都没有」就是发布页抽风时答「已是最新版本」；
/// 把预发布当成正式版，是一版还没做完的构建在用户开机那一刻弹到脸上 —— 而它的反面（把正式版当成预发布）是
/// 新版发了却永远不提示。这几条都在这儿钉着，网络那一头用假页替身，不连真服务器。
/// </para>
/// <para>
/// 发布源是 <c>releases.atom</c>，只有已发布的条目 —— 草稿根本不出现在里面；条目里没有 pre-release 标记，
/// 所以「哪一版是正式版」另问一次 <c>/releases/latest</c> 的重定向终点（见 <see cref="UpdateClient"/> 头上那段、
/// <see cref="UpdateVersion.ApplyOfficial"/>）。
/// </para>
/// </summary>
internal static class UpdateTests
{
    public static void Register()
    {
        Test("检查更新：认得出发布页上的 tag 与版本类型", () =>
        {
            // 两种写法使用同一版号。没有后缀时由正式版指针确认渠道。
            Assert.True(UpdateVersion.TryReadTag("v0.1.6", out var tagged, out var taggedChannel), "v0.1.6");
            Assert.True(UpdateVersion.TryReadTag("0.1.6", out var plain, out var plainChannel), "0.1.6");
            Assert.Equal(0, UpdateVersion.Compare(tagged, plain), "带不带 v 是同一版");
            Assert.Equal(ReleaseChannel.Unconfirmed, taggedChannel, "仅凭 tag 无法确认渠道");
            Assert.Equal(ReleaseChannel.Unconfirmed, plainChannel, "无前缀时同样等待确认");

            Assert.True(UpdateVersion.TryReadTag("  V1.0  ", out var two, out _), "两段也认、两头空白不算");
            Assert.Equal("1.0.0.0", two.ToString(), "缺的两段补齐成 0");

            // 带后缀的是预发布：版本本体照读（设置页要说得出「发现了 0.1.7 的预发布」），类型单列。
            Assert.True(UpdateVersion.TryReadTag("v0.1.7-beta.1", out var beta, out var betaChannel), "带后缀的 tag");
            Assert.Equal(ReleaseChannel.Prerelease, betaChannel, "带后缀就是预发布");
            Assert.Equal("0.1.7", beta.ToString(3), "预发布的版本本体也读得出来");

            Assert.True(UpdateVersion.TryReadTag("v0.2.0-rc1", out var rc, out var rcChannel), "rc 后缀");
            Assert.Equal(ReleaseChannel.Prerelease, rcChannel, "rc 也是预发布");
            Assert.Equal("0.2.0", rc.ToString(3), "rc 的版本本体");

            Assert.True(UpdateVersion.TryReadTag("0.2.1+build.5", out _, out var buildChannel), "构建元数据");
            Assert.Equal(ReleaseChannel.Prerelease, buildChannel, "带 + 的也不当正式版");

            // 认不出来的 tag 一律跳过：发布页上可能有 nightly，猜一个比跳过危险。
            Assert.False(UpdateVersion.TryReadTag("nightly", out _, out _), "不是版本号的 tag");
            Assert.False(UpdateVersion.TryReadTag("1", out _, out _), "只有一段不算版本号");
            Assert.False(UpdateVersion.TryReadTag("v0.1.6-", out _, out _), "只有分隔符、没有后缀");
            Assert.False(UpdateVersion.TryReadTag("", out _, out _), "空 tag");
            Assert.False(UpdateVersion.TryReadTag(null, out _, out _), "没有 tag");
        });

        Test("检查更新：版本比大小", () =>
        {
            // 段是按数字比的，不是按字面比 —— 按字面比的话 0.1.9 会比 0.1.10 新，而这种事只在跨十位上发作。
            Assert.True(UpdateVersion.Compare(new Version(0, 1, 10), new Version(0, 1, 9)) > 0, "0.1.10 比 0.1.9 新");

            // 缺省的段是 -1 而不是 0：不补齐的话 0.1.6 与 0.1.6.0 比出来不相等，同一版会被反复当成新版提示。
            Assert.Equal(0, UpdateVersion.Compare(new Version(0, 1, 6), new Version(0, 1, 6, 0)), "0.1.6 与 0.1.6.0 是同一版");
            Assert.Equal(0, UpdateVersion.Compare(new Version(0, 1), new Version(0, 1, 0, 0)), "0.1 与 0.1.0.0 是同一版");

            Assert.True(UpdateVersion.Compare(new Version(0, 2, 0), new Version(0, 1, 6)) > 0, "0.2.0 比 0.1.6 新");
            Assert.True(UpdateVersion.Compare(new Version(0, 1, 6), new Version(0, 2, 0)) < 0, "反过来就是旧");
            Assert.Equal(0, UpdateVersion.Compare(new Version(1, 0, 0, 0), new Version(1, 0, 0, 0)), "同一版");
        });

        Test("检查更新：清单里挑出比当前新的最高一版", () =>
        {
            var current = new Version(0, 1, 6);
            var releases = new[]
            {
                new AppRelease(new Version(0, 1, 5, 0), "v0.1.5", "https://example/0.1.5", ReleaseChannel.Stable),
                new AppRelease(new Version(0, 2, 0, 0), "v0.2.0", "https://example/0.2.0", ReleaseChannel.Stable),
                new AppRelease(new Version(0, 1, 7, 0), "v0.1.7", "https://example/0.1.7", ReleaseChannel.Stable),
                new AppRelease(new Version(0, 1, 6, 0), "v0.1.6", "https://example/0.1.6", ReleaseChannel.Stable)
            };

            var newest = UpdateVersion.NewestNewer(releases, current);
            Assert.NotNull(newest, "清单里有比 0.1.6 新的");
            Assert.Equal("v0.2.0", newest!.Tag, "取的是最高那一版，不是清单里的第一条");
            Assert.True(newest.IsStable, "清单里这几版都是正式版");

            // 只有当前这一版和更旧的：答「没有新版」而不是硬挑一个 —— 挑错了用户会去下一份和手上一样的东西。
            Assert.Null(
                UpdateVersion.NewestNewer([new AppRelease(new Version(0, 1, 6, 0), "v0.1.6", "https://example", ReleaseChannel.Stable)], current),
                "清单里只有当前这一版");

            Assert.Null(UpdateVersion.NewestNewer([], current), "空清单");
        });

        Test("检查更新：有正式版就不推预发布", () =>
        {
            var current = new Version(0, 3, 6);
            var stable = new AppRelease(new Version(0, 3, 7, 0), "v0.3.7", "https://example/0.3.7", ReleaseChannel.Stable);
            var beta = new AppRelease(new Version(0, 4, 0, 0), "v0.4.0-beta.1", "https://example/0.4.0-beta.1",
                ReleaseChannel.Prerelease);

            // 0.4.0-beta 号更大，但手上这一版的人该被提醒去下 0.3.7 正式版，而不是去当测试员。
            var newest = UpdateVersion.NewestNewer([beta, stable], current);
            Assert.Equal("v0.3.7", newest!.Tag, "正式版优先，哪怕预发布的号更大");
            Assert.True(newest.IsStable, "挑出来的是正式版");

            // 只有预发布时照样要答出来（设置页手动检查要说这一句），但类型是预发布，启动那一趟据此闭嘴。
            var onlyBeta = UpdateVersion.NewestNewer([beta], current);
            Assert.Equal("v0.4.0-beta.1", onlyBeta!.Tag, "只有预发布时也要看得见");
            Assert.False(onlyBeta.IsStable, "它是预发布，自动提示不许弹");

            // 比手上旧的预发布不算更新，和正式版一条规矩。
            Assert.Null(
                UpdateVersion.NewestNewer(
                    [new AppRelease(new Version(0, 3, 5, 0), "v0.3.5-rc1", "https://example", ReleaseChannel.Prerelease)],
                    current),
                "比当前旧的预发布不算新版本");
        });

        Test("检查更新：GitHub 的正式版指针把没转正的版本降成预发布", () =>
        {
            // 本项目的 tag 一直不带上缀，正式与否靠发布页那个 pre-release 勾 —— 只看 tag 会把勾着的 0.3.7 当正式版。
            var list = UpdateClient.Parse(Feed("v0.3.7", "v0.3.6", "v0.3.5", "v0.3.7-beta.1"))!;
            var official = list[1] with { Channel = ReleaseChannel.Stable };
            var reconciled = UpdateVersion.ApplyOfficial(list, official).ToDictionary(release => release.Tag);
            Assert.Equal(ReleaseChannel.Prerelease, reconciled["v0.3.7"].Channel);
            Assert.Equal(ReleaseChannel.Stable, reconciled["v0.3.6"].Channel);
            Assert.Equal(ReleaseChannel.Unconfirmed, reconciled["v0.3.5"].Channel);
            Assert.Equal(ReleaseChannel.Prerelease, reconciled["v0.3.7-beta.1"].Channel);
            Assert.Equal(ReleaseChannel.Unconfirmed, list[0].Channel, "传进来的清单不被改写");

            var newer = UpdateVersion.NewestNewer(reconciled.Values, new Version(0, 3, 6));
            Assert.Equal("v0.3.7", newer!.Tag, "正式版已安装时仍能手动发现较新的候选");
            Assert.False(newer.IsStable, "较新的预发布不触发启动提示");

            var promoted = list[0] with { Channel = ReleaseChannel.Stable };
            var newest = UpdateVersion.NewestNewer(UpdateVersion.ApplyOfficial(list, promoted), new Version(0, 3, 6));
            Assert.Equal(promoted, newest, "指针跟上后可以自动提示同一个标签");

            var fallback = UpdateVersion.ApplyOfficial(list, null).ToArray();
            Assert.Equal(ReleaseChannel.Unconfirmed, fallback[0].Channel, "没有指针时保留候选，发布类型待确认");
            Assert.Equal(ReleaseChannel.Prerelease, fallback[3].Channel, "已知预发布仍按预发布处理");
        });

        Test("检查更新：发布清单读得懂，坏的那几条跳过", () =>
        {
            // 形状照 releases.atom 的真响应：命名空间、feed 自己那条 alternate、每条里那几栏（content 里的正文
            // 一个字都用不着，留着是为了证明多余的栏不影响解析）。
            const string feed = """
                <?xml version="1.0" encoding="UTF-8"?>
                <feed xmlns="http://www.w3.org/2005/Atom" xmlns:media="http://search.yahoo.com/mrss/" xml:lang="en-US">
                  <id>tag:github.com,2008:https://github.com/cudamin/Momoka/releases</id>
                  <link type="text/html" rel="alternate" href="https://github.com/cudamin/Momoka/releases"/>
                  <title>Release notes from Momoka</title>
                  <updated>2026-10-14T15:36:33Z</updated>
                  <entry>
                    <id>tag:github.com,2008:Repository/1352680664/v0.1.6</id>
                    <updated>2026-10-14T04:52:21Z</updated>
                    <link rel="alternate" type="text/html" href="https://github.com/cudamin/Momoka/releases/tag/v0.1.6"/>
                    <title>v0.1.6</title>
                    <content type="html">&lt;p&gt;Momoka 0.1.6 现已发布&lt;/p&gt;</content>
                    <author><name>cudamin</name></author>
                  </entry>
                  <entry>
                    <id>tag:github.com,2008:Repository/1352680664/v0.1.4</id>
                    <updated>2026-10-11T15:06:50Z</updated>
                    <link rel="alternate" type="text/html" href="https://github.com/cudamin/Momoka/releases/tag/v0.1.4"/>
                    <title>Momoka 0.1.4</title>
                    <content type="html">&lt;p&gt;…&lt;/p&gt;</content>
                  </entry>
                  <entry>
                    <id>tag:github.com,2008:Repository/1352680664/nightly</id>
                    <updated>2026-10-10T04:23:54Z</updated>
                    <link rel="alternate" type="text/html" href="https://github.com/cudamin/Momoka/releases/tag/nightly"/>
                    <title>nightly</title>
                  </entry>
                  <entry>
                    <id>tag:github.com,2008:Repository/1352680664/v0.1.3</id>
                    <updated>2026-10-09T03:11:01Z</updated>
                    <link rel="self" type="application/atom+xml" href="https://github.com/cudamin/Momoka/releases.atom"/>
                    <title>v0.1.3</title>
                  </entry>
                  <entry>
                    <id>tag:github.com,2008:Repository/1352680664/v0.2.0-beta.1</id>
                    <updated>2026-10-08T03:11:01Z</updated>
                    <link rel="alternate" type="text/html" href="https://github.com/cudamin/Momoka/releases/tag/v0.2.0-beta.1"/>
                    <title>Momoka 0.2.0 beta 1</title>
                  </entry>
                </feed>
                """;

            var releases = UpdateClient.Parse(feed);
            Assert.NotNull(releases, "这是一份发布清单");
            Assert.Equal(3, releases!.Count, "tag 不是版本号的、没有页面地址的都跳过");

            Assert.Equal("v0.1.6", releases[0].Tag, "tag 从页面地址里取");
            Assert.Equal("0.1.6", releases[0].VersionText, "给人看的是三段版本号");
            Assert.Equal("https://github.com/cudamin/Momoka/releases/tag/v0.1.6", releases[0].PageUrl, "打开下载页用的是这条地址");

            // 标题不是 tag：真响应里 v0.1.4 那条的 <title> 写的是「Momoka 0.1.4」。按标题认版本号会漏掉这一版，
            // 而屏上一个字都不说 —— 所以这一条必须靠页面地址认出来。
            Assert.Equal("v0.1.4", releases[1].Tag, "标题不是 tag 的那一条也认得出");

            // 带后缀的条目留着，只是标成预发布：清单里一条预发布不该让整份作废，也不该被当正式版。
            Assert.Equal("v0.2.0-beta.1", releases[2].Tag, "预发布条目也在清单里");
            Assert.Equal(ReleaseChannel.Prerelease, releases[2].Channel, "它的类型是预发布");
            Assert.Equal(ReleaseChannel.Unconfirmed, releases[0].Channel, "Atom 无法确认无后缀条目的渠道");

            // 读不出来与「一版都没有」是两件事：混成一个的话，发布页抽风时手动检查会答「已是最新版本」。
            Assert.Null(UpdateClient.Parse("Not Found"), "仓库改名后 GitHub 回的就是这段纯文本");
            Assert.Null(UpdateClient.Parse("<html><body>Not Found</body></html>"), "错误页是 HTML，不是 feed");
            Assert.Equal(0, UpdateClient.Parse("""<?xml version="1.0"?><feed xmlns="http://www.w3.org/2005/Atom"/>""")!.Count, "空 feed 是「一版都没有」");
        });

        Test("检查更新：两条请求选出该提示的那一版，预发布不发提示", () =>
        {
            // 第一段：清单里 0.3.7 的 tag 没后缀，GitHub 的正式版指针却还停在 0.3.6 —— 那一版勾着 pre-release，
            // 自动提示不许弹，但仍要能被「发现」（设置页那一行要写得出它）。
            using (var stub = new StubReleases(Feed("v0.3.7", "v0.3.6"), official: "v0.3.6"))
            using (var client = new UpdateClient(stub))
            {
                var release = client.FindNewerAsync(new Version(0, 3, 6), CancellationToken.None)
                    .GetAwaiter().GetResult();

                Assert.Equal(2, stub.Count, "清单与正式版指针各问一次");
                Assert.NotNull(release, "0.3.7 比手上新，要能发现");
                Assert.Equal("v0.3.7", release!.Tag);
                Assert.False(release.IsStable, "GitHub 还没把它转正，不许自动提示");
                Assert.Equal("https://github.com/cudamin/Momoka/releases/tag/v0.3.7", release.PageUrl, "下载页仍是它的发布页");
            }

            // 第二段：同一个 0.3.7 转正之后（指针跟着抬到它），就是该自动提示的那一版。
            using (var stub = new StubReleases(Feed("v0.3.7", "v0.3.6"), official: "v0.3.7"))
            using (var client = new UpdateClient(stub))
            {
                var release = client.FindNewerAsync(new Version(0, 3, 6), CancellationToken.None)
                    .GetAwaiter().GetResult();

                Assert.Equal("v0.3.7", release!.Tag);
                Assert.True(release.IsStable, "指针指向它，它就是正式版");
            }

            // 第三段：还没有任何正式版（指针 404）时，清单里的预发布照样认得出来，但不算正式版。
            using (var stub = new StubReleases(Feed("v0.4.0-beta.1"), official: null))
            using (var client = new UpdateClient(stub))
            {
                var release = client.FindNewerAsync(new Version(0, 3, 6), CancellationToken.None)
                    .GetAwaiter().GetResult();

                Assert.Equal("v0.4.0-beta.1", release!.Tag);
                Assert.False(release.IsStable, "没有正式版指针时也不能把它当正式版");
            }

            // 第四段：正式版已经掉出清单的十条之外（中间连发了好几版预发布）时，靠指针把它补回来。
            using (var stub = new StubReleases(Feed("v0.8.0-beta.1"), official: "v0.7.9"))
            using (var client = new UpdateClient(stub))
            {
                var release = client.FindNewerAsync(new Version(0, 3, 6), CancellationToken.None)
                    .GetAwaiter().GetResult();

                Assert.Equal("v0.7.9", release!.Tag, "有正式版就推正式版，不推号更大的 0.8.0-beta.1");
                Assert.True(release.IsStable, "指针那一版是正式版");
                Assert.Equal("https://github.com/cudamin/Momoka/releases/tag/v0.7.9", release.PageUrl, "补回来那版也要有下载页");
            }

            // 第五段：同一个号先发过预发布、后来转正（v0.3.7-beta.1 与 v0.3.7）。清单里那条 beta 不能让指针那一版
            // 进不来 —— 那种错法是「正式版发了，用户却一直只看到一条预发布」。
            using (var stub = new StubReleases(Feed("v0.3.7-beta.1", "v0.3.6"), official: "v0.3.7"))
            using (var client = new UpdateClient(stub))
            {
                var release = client.FindNewerAsync(new Version(0, 3, 6), CancellationToken.None)
                    .GetAwaiter().GetResult();

                Assert.Equal("v0.3.7", release!.Tag, "拣同一个号的正式版，不拣它的 beta");
                Assert.True(release.IsStable, "转正之后要能自动提示");
            }
        });

        Test("检查更新：没有正式版指针时无后缀候选仍可手动查看且不触发启动提示", () =>
        {
            foreach (var status in new[] { HttpStatusCode.NotFound, HttpStatusCode.BadGateway })
            {
                using var stub = new StubReleases(Feed("v0.4.4"), official: null) { MissingOfficialStatus = status };
                using var client = new UpdateClient(stub);
                var release = client.FindNewerAsync(new Version(0, 4, 3), CancellationToken.None)
                    .GetAwaiter().GetResult();

                Assert.Equal(2, stub.Count, "清单与正式版指针各问一次");
                Assert.Equal("v0.4.4", release?.Tag, "手动检查仍可看到 Atom 候选");
                Assert.False(release!.IsStable, $"正式版指针返回 {(int)status} 时不得触发启动提示");
                Assert.Equal(ReleaseChannel.Unconfirmed, release.Channel);
                Assert.Equal("https://github.com/cudamin/Momoka/releases/tag/v0.4.4", release.PageUrl);
                Assert.Equal("发现新版本，发布类型待确认", UpdateNotice.TitleOf(release));
                Assert.Equal("发现版本 0.4.4，发布类型待确认",
                    string.Format(UpdateNotice.FoundFormatOf(release), release.VersionText));
                Assert.Contains("暂未确认", UpdateNotice.Prompt(release, new Version(0, 4, 3)));
            }

            using var timedOut = new StubReleases(Feed("v0.4.4"), official: null) { OfficialTimesOut = true };
            using var timeoutClient = new UpdateClient(timedOut);
            var candidate = timeoutClient.FindNewerAsync(new Version(0, 4, 3), CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.Equal(ReleaseChannel.Unconfirmed, candidate!.Channel);
            Assert.False(candidate.IsStable);

            var original = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                Assert.Equal("New version available. Release type unconfirmed.", UiText.Translate(UpdateNotice.TitleOf(candidate)));
                Assert.Equal("Version 0.4.4 available. Release type unconfirmed.",
                    UiText.Format(UpdateNotice.FoundFormatOf(candidate), candidate.VersionText));
                Assert.Equal("Momoka 0.4.4 is available. Your current version is 0.4.3. The release type could not be confirmed. Open the download page to check?",
                    UiText.Format(UpdateNotice.PromptFormatOf(candidate), candidate.VersionText, "0.4.3"));
            }
            finally { UiText.Language = original; }
        });

        Test("检查更新：正式版指针必须指向本仓库的有效发布页", () =>
        {
            foreach (var page in new[]
            {
                "https://github.com/other/repo/releases/tag/v0.4.4",
                "https://example.invalid/cudamin/Momoka/releases/tag/v0.4.4",
                "https://github.com/cudamin/Momoka/releases/latest",
                "https://github.com/cudamin/Momoka/releases/tag/v0.4.4-beta.1"
            })
            {
                using var stub = new StubReleases(Feed("v0.4.4"), official: null) { OfficialPage = new Uri(page) };
                using var client = new UpdateClient(stub);
                var candidate = client.FindNewerAsync(new Version(0, 4, 3), CancellationToken.None)
                    .GetAwaiter().GetResult();
                Assert.Equal("v0.4.4", candidate?.Tag);
                Assert.Equal(ReleaseChannel.Unconfirmed, candidate!.Channel, page);
                Assert.False(candidate.IsStable, page);
            }
        });

        Test("检查更新：Atom 在 2 MiB 边界可用，超过上限直接失败", () =>
        {
            const int limit = 2 * 1024 * 1024;
            var current = new Version(0, 3, 6);
            var feed = Feed("v0.3.7");
            using (var stub = new StubReleases(feed.PadRight(limit), "v0.3.7"))
            using (var client = new UpdateClient(stub))
            {
                var release = client.FindNewerAsync(current, default).GetAwaiter().GetResult();
                Assert.Equal("v0.3.7", release?.Tag);
                Assert.Equal(2, stub.Count, "边界内的清单正常查正式版指针");
            }

            foreach (var declareLength in new[] { true, false })
            {
                var content = new AtomContent(feed.PadRight(limit + 1), declareLength);
                using var stub = new StubReleases(content, "v0.3.7");
                using var client = new UpdateClient(stub);
                var error = Assert.Catch<UpdateException>(() => client.FindNewerAsync(current, default).GetAwaiter().GetResult());
                Assert.True(error.InnerException is HttpRequestException, "超过传输缓冲上限时沿用更新检查失败处理");
                Assert.Equal(1, stub.Count, "超限时不再请求正式版指针");
            }
        });

        Test("发布版本：程序集和文件版本只认共享属性中的版本", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln")))
                directory = directory.Parent;
            Assert.NotNull(directory, "测试输出必须属于当前工作树");

            var props = XDocument.Load(Path.Combine(directory!.FullName, "Directory.Build.props"));
            var group = props.Root!.Elements("PropertyGroup").Single(value => value.Element("Version") is not null);
            var version = group.Element("Version")!.Value;
            var packageVersion = $"{version}.0";
            Assert.True(Version.TryParse(packageVersion, out var storeVersion), "商店包版本必须是四段整数");
            Assert.True(storeVersion!.Major > 0 || storeVersion.Minor > 0 || storeVersion.Build > 0, "商店包不能使用全零占位版本");
            Assert.True(storeVersion.Minor < 10 && storeVersion.Build < 10, "发行号的第二、第三段满十进位");
            Assert.Equal($"{storeVersion.Major}.{storeVersion.Minor}.{storeVersion.Build}", version, "发行号使用规范的三段数字");
            Assert.Equal(0, storeVersion.Revision, "微软商店要求保留第四段为零");
            Assert.Equal(packageVersion, group.Element("AssemblyVersion")!.Value, "程序集四段版本与发行号一致");
            Assert.Equal(packageVersion, group.Element("FileVersion")!.Value, "文件四段版本与商店包版本一致");

            var assembly = typeof(AppSettings).Assembly;
            Assert.Equal(packageVersion, assembly.GetName().Version!.ToString(), "实际构建不能沿用旧程序集版本");
            var fileVersion = FileVersionInfo.GetVersionInfo(assembly.Location);
            Assert.Equal(packageVersion, fileVersion.FileVersion, "实际文件版本必须更新，不能只改源码中的声明");
            Assert.Equal(version, fileVersion.ProductVersion?.Split('+', 2)[0], "实际产品版本应与三段发行号一致");
        });

        Test("检查更新：0.1.7 升至 0.1.9 后不重复提示同一发行版", () =>
        {
            const string feed = """
                <feed xmlns="http://www.w3.org/2005/Atom">
                  <entry><title>Momoka 0.1.7</title>
                    <link rel="alternate" type="text/html" href="https://github.com/cudamin/Momoka/releases/tag/v0.1.7"/>
                  </entry>
                  <entry><title>Momoka 0.1.9</title>
                    <link rel="alternate" type="text/html" href="https://github.com/cudamin/Momoka/releases/tag/v0.1.9"/>
                  </entry>
                </feed>
                """;
            var releases = UpdateClient.Parse(feed);
            Assert.NotNull(releases, "新发行版仍使用既有 Atom 发布源");
            var newest = UpdateVersion.NewestNewer(releases!, new Version(0, 1, 7, 0));
            Assert.NotNull(newest, "0.1.7 必须能发现 0.1.9");
            Assert.Equal("v0.1.9", newest!.Tag);
            Assert.Equal("0.1.9", newest.VersionText);
            Assert.Null(UpdateVersion.NewestNewer(releases!, new Version(0, 1, 9)), "三段本地版本不重复提示");
            Assert.Null(UpdateVersion.NewestNewer(releases!, new Version(0, 1, 9, 0)), "商店四段版本不重复提示");
        });

        Test("检查更新：提示第二段写明在 设置 → 关于 里打开或关闭自动检查", () =>
        {
            var release = new AppRelease(new Version(0, 3, 2, 0), "v0.3.2", "https://example/0.3.2", ReleaseChannel.Stable);
            var current = new Version(0, 3, 1);

            // 设置页拿模板走 UiText.Format、启动那一趟拿 Prompt：两处共用一份措辞，成品必须就是模板填出来的那一个。
            Assert.Equal(
                "Momoka 0.3.2 已发布，当前是 0.3.1。是否打开下载页？\n\n"
                + "设置 → 关于 里可以打开或关闭「启动时自动检查新版本」，关掉后启动时不再提示。",
                UpdateNotice.Prompt(release, current));
            Assert.Equal(UpdateNotice.Prompt(release, current),
                string.Format(UpdateNotice.PromptFormat, release.VersionText, current.ToString(3)));

            // 第二段指向的必须是设置页上那个开关的真名，照旧写「自动检查更新」的话用户按这个名字去设置里找会找不到。
            Assert.Contains(UpdateNotice.ToggleLabel, UpdateNotice.Prompt(release, current));

            // 英文界面下两段都要有译文：按行翻译，第二段没有键的话会原样掉回中文。
            var original = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                Assert.Equal(
                    "Momoka 0.3.2 is available. Your current version is 0.3.1. Open the download page?\n\n"
                    + "You can turn the automatic update check on or off in Settings → About; turning it off stops these startup prompts.",
                    UiText.Format(UpdateNotice.PromptFormat, release.VersionText, current.ToString(3)));
            }
            finally { UiText.Language = original; }
        });

        Test("检查更新：预发布那一套措辞说清它不会自动弹", () =>
        {
            var beta = new AppRelease(new Version(0, 4, 0, 0), "v0.4.0-beta.1", "https://example/0.4.0-beta.1",
                ReleaseChannel.Prerelease);
            var current = new Version(0, 3, 6);

            // 抬头与正文都得换一套：套用正式版那句「已发布，是否打开下载页」，用户分不出手上这一版是测试版。
            Assert.Equal("发现预发布版本", UpdateNotice.TitleOf(beta));
            var stable = new AppRelease(new Version(0, 3, 7, 0), "v0.3.7", "https://example", ReleaseChannel.Stable);
            Assert.Equal("发现新版本", UpdateNotice.TitleOf(stable));
            Assert.Equal(UpdateNotice.PrereleasePromptFormat, UpdateNotice.PromptFormatOf(beta));
            Assert.Equal("发现预发布版本 {0}", UpdateNotice.FoundFormatOf(beta));
            Assert.Equal("发现新版本 {0}", UpdateNotice.FoundFormatOf(stable));

            Assert.Equal(
                "Momoka 0.4.0 是预发布版本，当前是 0.3.6。预发布版本只用于测试，不会自动弹出更新提示。是否打开下载页？",
                UpdateNotice.Prompt(beta, current));

            var original = UiText.Language;
            try
            {
                UiText.Language = UiLanguages.English;
                Assert.Equal(
                    "Momoka 0.4.0 is a pre-release. Your current version is 0.3.6. Pre-releases are for testing only and never prompt you automatically. Open the download page?",
                    UiText.Format(UpdateNotice.PrereleasePromptFormat, beta.VersionText, current.ToString(3)));
                Assert.Equal("Pre-release available", UiText.Translate(UpdateNotice.PrereleaseTitle));
                Assert.Equal("Pre-release available: 0.4.0", UiText.Format(UpdateNotice.PrereleaseFoundFormat, beta.VersionText));
            }
            finally { UiText.Language = original; }
        });

        Test("检查更新：这一格装机默认开着，恢复默认也回到开", () =>
        {
            // 用户令 2026-10-14：这一格默认要开启。缺这个键的旧设置文件读出来也必须是开 —— 它不显式写出来，
            // 以后有人把它改回 false 时，从旧版本升上来的人就再也收不到更新提示，而屏上没有任何一处会红。
            Assert.True(new AppSettings().Ui.AutoCheckUpdates, "装机默认开");

            var live = new AppSettings();
            live.Ui.AutoCheckUpdates = false;
            SettingsPreferences.Apply(live, new AppSettings());
            Assert.True(live.Ui.AutoCheckUpdates, "恢复默认把这一格拨回开");
        });
    }

    /// <summary>清单里这几条发布的 Atom 正文，只有 tag 与页面地址，和真实响应同形。</summary>
    private static string Feed(params string[] tags) =>
        "<feed xmlns=\"http://www.w3.org/2005/Atom\">"
        + string.Concat(tags.Select(tag =>
            $"<entry><title>Momoka {tag}</title><link rel=\"alternate\" type=\"text/html\" "
            + $"href=\"https://github.com/cudamin/Momoka/releases/tag/{tag}\"/></entry>"))
        + "</feed>";

    /// <summary>
    /// 发布页的假替身：<c>/releases.atom</c> 答这份清单，<c>/releases/latest</c> 答一次跳到正式版那一页的重定向
    /// （<paramref name="official"/> 为 null 时答 404，即「还没有正式版」）。重定向由替身自己走完 —— 真客户端跟完
    /// 之后手上拿的就是终点地址，这里把终点写进 <see cref="HttpResponseMessage.RequestMessage"/>，形状一致。
    /// </summary>
    private sealed class StubReleases(HttpContent feed, string? official) : HttpMessageHandler
    {
        public StubReleases(string feed, string? official) : this(new StringContent(feed), official) { }

        public int Count { get; private set; }
        public HttpStatusCode MissingOfficialStatus { get; init; } = HttpStatusCode.NotFound;
        public bool OfficialTimesOut { get; init; }
        public Uri? OfficialPage { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            var url = request.RequestUri!.AbsoluteUri;

            if (url.Contains("releases.atom", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = feed });

            if (OfficialTimesOut) return Task.FromException<HttpResponseMessage>(new OperationCanceledException());
            if (OfficialPage is null && official is null)
                return Task.FromResult(new HttpResponseMessage(MissingOfficialStatus));

            var page = OfficialPage ?? new Uri($"https://github.com/cudamin/Momoka/releases/tag/{official}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, page)
            });
        }
    }

    private sealed class AtomContent(string feed, bool declareLength) : StringContent(feed)
    {
        protected override bool TryComputeLength(out long length)
        {
            if (declareLength) return base.TryComputeLength(out length);
            length = 0;
            return false;
        }
    }
}
