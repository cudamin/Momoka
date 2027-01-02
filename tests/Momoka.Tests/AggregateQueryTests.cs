using Momoka.Configuration;
using Momoka.Emby;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class AggregateQueryTests
{
    public static void Register()
    {
        Case("聚合分页：不同来源并发读取、交错呈现，保留相同条目 ID", async () =>
        {
            var cursor = new AggregateQueryCursor(["a", "b"]);
            var gate = new TaskCompletionSource<ItemsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = new List<string>();
            var pending = cursor.ReadAsync((key, start, _) =>
            {
                calls.Add(key);
                Assert.Equal(0, start);
                return gate.Task;
            }, CancellationToken.None);
            Assert.Equal("a,b", string.Join(',', calls), "首个来源还未返回时其他来源已经开始读取");
            gate.SetResult(Page(2, "same", "second"));
            var result = await pending;
            Assert.Equal("same,same,second,second", string.Join(',', result.Result.Items.Select(item => item.Id)));
            Assert.Equal(4, result.Result.TotalRecordCount);
            Assert.False(cursor.HasMore);
        });

        Case("聚合分页：各来源独立 cursor，短页不会让另一个来源跳过结果", async () =>
        {
            var cursor = new AggregateQueryCursor(["a", "b"]);
            var calls = new List<string>();
            Task<ItemsResult> Read(string key, int offset, CancellationToken _)
            {
                calls.Add($"{key}:{offset}");
                return Task.FromResult(key == "a" ? Page(1, "a0")
                    : offset == 0 ? Page(3, "b0", "b1") : Page(3, "b2"));
            }
            var first = await cursor.ReadAsync(Read, CancellationToken.None);
            Assert.Equal("a0,b0,b1", string.Join(',', first.Result.Items.Select(item => item.Id)));
            Assert.True(cursor.HasMore);
            var second = await cursor.ReadAsync(Read, CancellationToken.None);
            Assert.Equal("b2", second.Result.Items.Single().Id);
            Assert.Equal("a:0,b:0,b:2", string.Join(',', calls));
            Assert.Equal(4, second.Result.TotalRecordCount);
            Assert.False(cursor.HasMore);
        });

        Case("聚合分页：一个来源离线仍返回其他来源，刷新使用新游标重试", async () =>
        {
            var cursor = new AggregateQueryCursor(["offline", "online"]);
            var result = await cursor.ReadAsync((key, _, _) => key == "offline"
                ? Task.FromException<ItemsResult>(new HttpRequestException("fixture offline"))
                : Task.FromResult(Page(1, "kept")), CancellationToken.None);
            Assert.Equal("kept", result.Result.Items.Single().Id);
            Assert.True(result.Failures.ContainsKey("offline"));
            Assert.False(cursor.HasMore);
            var refreshed = new AggregateQueryCursor(["offline", "online"]);
            var retry = await refreshed.ReadAsync((key, _, _) => Task.FromResult(Page(1, key)), CancellationToken.None);
            Assert.Equal(2, retry.Result.Items.Count);
            Assert.Equal(0, retry.Failures.Count);
        });

        Case("聚合分页：取消后的迟到结果不消费任何来源的游标", async () =>
        {
            var cursor = new AggregateQueryCursor(["a", "b"]);
            using var cancellation = new CancellationTokenSource();
            var gate = new TaskCompletionSource<ItemsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = cursor.ReadAsync((_, _, _) => gate.Task, cancellation.Token);
            cancellation.Cancel();
            gate.SetResult(Page(2, "late"));
            var cancelled = false;
            try { await pending; } catch (OperationCanceledException) { cancelled = true; }
            Assert.True(cancelled);
            var positions = new List<int>();
            await cursor.ReadAsync((_, offset, _) =>
            {
                positions.Add(offset);
                return Task.FromResult(Page(0));
            }, CancellationToken.None);
            Assert.True(positions.SequenceEqual([0, 0]));
        });

        Case("聚合分页：继续观看条目移除仅回退对应来源，下一页不漏项", async () =>
        {
            var cursor = new AggregateQueryCursor(["a", "b"]);
            await cursor.ReadAsync((key, _, _) => Task.FromResult(Page(4, key + "0", key + "1")), CancellationToken.None);
            cursor.RemoveConsumed("a");
            var positions = new List<string>();
            await cursor.ReadAsync((key, offset, _) =>
            {
                positions.Add($"{key}:{offset}");
                return Task.FromResult(Page(0));
            }, CancellationToken.None);
            Assert.Equal("a:1,b:2", string.Join(',', positions));
        });

        Case("续播消费游标：单来源20/21条回退后从19取尾项", async () =>
        {
            var cursor = new AggregateQueryCursor(["a"]);
            await cursor.ReadAsync((_, offset, _) => Task.FromResult(Page(21,
                Enumerable.Range(offset, 20).Select(index => "a" + index).ToArray())), CancellationToken.None,
                allowPartialFailure: false);
            Assert.Equal(20, cursor.ConsumedCount);
            cursor.RemoveConsumed("a");
            Assert.Equal(19, cursor.ConsumedCount);
            var last = await cursor.ReadAsync((_, offset, _) =>
            {
                Assert.Equal(19, offset);
                return Task.FromResult(Page(20, "tail"));
            }, CancellationToken.None, allowPartialFailure: false);
            Assert.Equal("tail", last.Result.Items.Single().Id);
            Assert.Equal(20, cursor.ConsumedCount);
            Assert.Equal(20, last.Result.TotalRecordCount);
            Assert.False(cursor.HasMore);
        });

        Case("续播消费游标：单来源失败继续抛出且不消费偏移", async () =>
        {
            var cursor = new AggregateQueryCursor(["a"]);
            await cursor.ReadAsync((_, _, _) => Task.FromResult(Page(3, "first")), CancellationToken.None,
                allowPartialFailure: false);
            var failed = false;
            try
            {
                await cursor.ReadAsync((_, _, _) => Task.FromException<ItemsResult>(new IOException("fixture")),
                    CancellationToken.None, allowPartialFailure: false);
            }
            catch (IOException) { failed = true; }
            Assert.True(failed);
            Assert.Equal(1, cursor.ConsumedCount);
            Assert.True(cursor.HasMore);
            await cursor.ReadAsync((_, offset, _) =>
            {
                Assert.Equal(1, offset);
                return Task.FromResult(Page(3, "second", "last"));
            }, CancellationToken.None, allowPartialFailure: false);
            Assert.False(cursor.HasMore);
        });

        Case("续播消费游标：取消在飞读取后回退，不消费未发布页", async () =>
        {
            var cursor = new AggregateQueryCursor(["a", "b"]);
            await cursor.ReadAsync((_, _, _) => Task.FromResult(Page(3, "first")), CancellationToken.None);
            using var cancellation = new CancellationTokenSource();
            var reply = new TaskCompletionSource<ItemsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = cursor.ReadAsync((_, _, _) => reply.Task, cancellation.Token);
            cancellation.Cancel();
            cursor.RemoveConsumed("a");
            reply.SetResult(Page(3, "late"));
            var canceled = false;
            try { await pending; } catch (OperationCanceledException) { canceled = true; }
            Assert.True(canceled);
            Assert.Equal(1, cursor.ConsumedCount);
            var positions = new List<string>();
            await cursor.ReadAsync((key, offset, _) =>
            {
                positions.Add($"{key}:{offset}");
                return Task.FromResult(Page(offset));
            }, CancellationToken.None);
            Assert.Equal("a:0,b:1", string.Join(',', positions));
        });

        Case("续播消费游标：未发布副本的成功页不消费原游标", async () =>
        {
            var cursor = new AggregateQueryCursor(["a", "b"]);
            await cursor.ReadAsync((key, _, _) => Task.FromResult(Page(2, key + "0")), CancellationToken.None);
            var pending = cursor.Copy();
            await pending.ReadAsync((key, _, _) => Task.FromResult(Page(2, key + "1")), CancellationToken.None);
            Assert.False(pending.HasMore);
            Assert.Equal(4, pending.ConsumedCount);
            Assert.True(cursor.HasMore);
            Assert.Equal(2, cursor.ConsumedCount);
            cursor.RemoveConsumed("a");
            Assert.Equal(1, cursor.ConsumedCount);
            Assert.Equal(4, pending.ConsumedCount);
        });

        Case("续播消费游标：副本完整保留已完成来源，不重复请求", async () =>
        {
            var cursor = new AggregateQueryCursor(["a", "b"]);
            await cursor.ReadAsync((key, _, _) => Task.FromResult(Page(key == "a" ? 1 : 2, key + "0")), CancellationToken.None);
            var pending = cursor.Copy();
            var positions = new List<string>();
            await pending.ReadAsync((key, offset, _) =>
            {
                positions.Add($"{key}:{offset}");
                return Task.FromResult(Page(2, key + "1"));
            }, CancellationToken.None);
            Assert.Equal("b:1", string.Join(',', positions));
            Assert.False(pending.HasMore);
            Assert.True(cursor.HasMore);
            Assert.Equal(2, cursor.ConsumedCount);
        });

        Test("续播消费游标：已完成来源移除后仍完成，未知来源不回退", () =>
        {
            var cursor = new AggregateQueryCursor(["a"]);
            cursor.ReadAsync((_, _, _) => Task.FromResult(Page(1, "only")), CancellationToken.None).GetAwaiter().GetResult();
            cursor.RemoveConsumed("unknown");
            Assert.Equal(1, cursor.ConsumedCount);
            cursor.RemoveConsumed("a");
            Assert.Equal(0, cursor.ConsumedCount);
            Assert.False(cursor.HasMore);
            cursor.RemoveConsumed("a");
            Assert.Equal(0, cursor.ConsumedCount);
        });

        Case("聚合分页：首个来源同步重入后，外层仍读取开始时待请求的全部来源", async () =>
        {
            var cursor = new AggregateQueryCursor(["a", "b"]);
            var calls = new List<string>();
            var page = await cursor.ReadAsync(async (key, _, token) =>
            {
                calls.Add("outer:" + key);
                if (key == "a")
                    await cursor.ReadAsync((inner, _, _) =>
                    {
                        calls.Add("inner:" + inner);
                        return Task.FromResult(Page(0));
                    }, token);
                return Page(1, key);
            }, CancellationToken.None);
            Assert.Equal("outer:a,inner:a,inner:b,outer:b", string.Join(',', calls));
            Assert.Equal("a,b", string.Join(',', page.Result.Items.Select(item => item.Id)));
            Assert.False(cursor.HasMore);
        });

        Case("聚合分页：多次复制保留大小写不同的来源、部分失败和已删项，副本独立完成", async () =>
        {
            var original = new AggregateQueryCursor(["a", "A", "b", "a", "offline"]);
            var calls = new List<string>();
            var first = await original.ReadAsync((key, offset, _) =>
            {
                calls.Add($"{key}:{offset}");
                return key switch
                {
                    "a" => Task.FromResult(Page(1, "only")),
                    "A" => Task.FromResult(Page(7, "1", "2")),
                    "b" => Task.FromResult(Page(2, "3")),
                    _ => throw new IOException("offline")
                };
            }, CancellationToken.None);
            Assert.Equal("a:0,A:0,b:0,offline:0", string.Join(',', calls));
            Assert.Equal("only,1,3,2", string.Join(',', first.Result.Items.Select(item => item.Id)));
            Assert.Equal(10, first.Result.TotalRecordCount);
            Assert.Equal("offline", first.Failures.Keys.Single());
            var snapshot = original.Copy();
            snapshot.RemoveConsumed("a");
            snapshot.RemoveConsumed("A");
            var reading = snapshot.Copy();
            calls.Clear();
            var last = await reading.ReadAsync((key, offset, _) =>
            {
                calls.Add($"{key}:{offset}");
                return Task.FromResult(key == "A" ? Page(9) : Page(0, "4"));
            }, CancellationToken.None);
            Assert.Equal("A:1,b:1", string.Join(',', calls));
            Assert.Equal(3, last.Result.TotalRecordCount);
            Assert.False(reading.HasMore);
            Assert.Equal(3, reading.ConsumedCount);
            Assert.True(snapshot.HasMore);
            Assert.Equal(2, snapshot.ConsumedCount);
            Assert.True(original.HasMore);
            Assert.Equal(4, original.ConsumedCount);
            var untouched = await original.ReadAsync((key, offset, _) =>
                Task.FromResult(key == "A" ? Page(7, "next") : Page(2, "tail")), CancellationToken.None);
            Assert.Equal(10, untouched.Result.TotalRecordCount);
            Assert.Equal(6, original.ConsumedCount);
            Assert.True(original.HasMore);
        });

        Case("聚合分页：零来源和读完后再读都不发请求，总数饱和后仍可回退", async () =>
        {
            var empty = new AggregateQueryCursor([]).Copy();
            var none = await empty.ReadAsync((_, _, _) => throw new InvalidOperationException(), CancellationToken.None);
            Assert.False(empty.HasMore);
            Assert.Equal(0, none.Result.TotalRecordCount);
            Assert.Equal(0, none.Failures.Count);
            var cursor = new AggregateQueryCursor(["a", "b"]).Copy();
            var full = await cursor.ReadAsync((key, _, _) =>
                Task.FromResult(Page(int.MaxValue, key)), CancellationToken.None);
            Assert.Equal(int.MaxValue, full.Result.TotalRecordCount);
            cursor.RemoveConsumed("a");
            Assert.True(cursor.HasMore);
            await cursor.ReadAsync((_, _, _) => Task.FromResult(Page(int.MaxValue)), CancellationToken.None);
            Assert.False(cursor.HasMore);
            var again = await cursor.Copy().ReadAsync((_, _, _) => throw new InvalidOperationException(), CancellationToken.None);
            Assert.Equal(1, again.Result.TotalRecordCount);
            Assert.Equal(0, again.Result.Items.Count);
            Assert.Equal(0, again.Failures.Count);
        });

        Test("聚合主页：相同库 ID 按服务器账号保留独立货架，key 可还原原始 ID", () =>
        {
            var first = Scope("a", "user").Bind(new EmbyItem { Id = "same:id", Name = "电影" });
            var second = Scope("a", "other").Bind(new EmbyItem { Id = "same:id", Name = "电影" });
            var third = Scope("b", "user").Bind(new EmbyItem { Id = "same:id", Name = "电影" });
            var rows = HomeLayout.Plan([], [first, second, third]).Where(row => HomeLayout.LibraryId(row.Key) is not null).ToArray();
            Assert.Equal(3, rows.Length);
            Assert.Equal(3, rows.Select(row => row.Key).Distinct().Count());
            Assert.True(rows.All(row => HomeLayout.LibraryId(row.Key) == "same:id"));
            Assert.True(rows.All(row => row.Title == HomeLayout.LibraryTitle(first.Name)));
            Assert.Equal(rows[0].Title, rows[1].Title);
            Assert.DoesNotContain("user", rows[0].Title);
            Assert.DoesNotContain("other", rows[1].Title);
        });

        Test("来源文字：前缀写账号用户名，追加仍写服务器名称，隐藏与空内容不留下分隔符", () =>
        {
            var source = Scope("家庭库", "账号甲");
            Assert.Equal("2024 · 100 分钟 · 家庭库", SourceCaption.Append("2024 · 100 分钟", source));
            Assert.Equal("2024 · 100 分钟", SourceCaption.Append("2024 · 100 分钟", source, showSource: false));
            Assert.Equal("家庭库", SourceCaption.Append(null, source));
            Assert.Equal("家庭库", SourceCaption.Append(" ", source));
            Assert.Equal("", SourceCaption.Append(null, source, showSource: false));
            Assert.Equal("2024", SourceCaption.Append("2024", null));
            Assert.Equal("", SourceCaption.Append(null, null));
            Assert.Equal("家庭库 · 账号甲", source.DisplayName, "内容显示不改变账号管理身份");

            Assert.Equal("账号甲 · 电影", SourceCaption.Prefix("电影", source));
            Assert.Equal("最近添加 · 电影", SourceCaption.Prefix("最近添加 · 电影", source, showSource: false));
            Assert.Equal("电影", SourceCaption.Prefix("电影", null));
            Assert.Equal("账号甲", SourceCaption.Prefix("", source));
            Assert.Equal("", SourceCaption.Prefix(null, source, showSource: false));
        });

        Test("主页账号用户名：只有一个影视来源时，飞牛音乐不触发行前缀", () =>
        {
            var video = Scope("a", "user");
            Assert.False(SourceCaption.ShowsAccountNames([video]), "单来源主页不应写账号用户名");
            Assert.False(SourceCaption.ShowsAccountNames([video, MusicScope("m", "listener")]),
                "飞牛音乐只有「音乐」一格，不该让单影视来源的首页库名带账号用户名");
            Assert.False(SourceCaption.ShowsAccountNames([video, MusicScope("m", "listener"), MusicScope("n", "other")]));
            Assert.True(SourceCaption.ShowsAccountNames([video, Scope("b", "other")]),
                "两个影视来源在线时主页仍要写账号用户名");
        });

        Test("媒体库顺序表：聚合多账号时库排前面写账号用户名，固定排与存档标题不动", () =>
        {
            var first = Scope("a", "user");
            var second = Scope("b", "other");
            var music = MusicScope("m", "listener");
            var firstKey = HomeLayout.LibraryKey(first.Bind(new EmbyItem { Id = "same", Name = "电影" }));
            var secondKey = HomeLayout.LibraryKey(second.Bind(new EmbyItem { Id = "same", Name = "电影" }));
            var awayKey = HomeLayout.LibraryKey(Scope("c", "away").Bind(new EmbyItem { Id = "same", Name = "电影" }));

            Assert.Equal("user · 最近添加 · 电影", HomeLayout.Caption(firstKey, "最近添加 · 电影", [first, second]));
            Assert.Equal("other · 最近添加 · 电影", HomeLayout.Caption(secondKey, "最近添加 · 电影", [first, second]));

            // 一个影视来源不写；外加几座飞牛音乐也不写（与主页同一判据）。
            Assert.Equal("最近添加 · 电影", HomeLayout.Caption(firstKey, "最近添加 · 电影", [first]));
            Assert.Equal("最近添加 · 电影", HomeLayout.Caption(firstKey, "最近添加 · 电影", [first, music]));

            // 固定排没有来源；不在线的来源、旧版无来源钥匙和空来源表都原样交回标题。
            Assert.Equal("继续观看", HomeLayout.Caption(HomeLayout.Resume, "继续观看", [first, second]));
            Assert.Equal("媒体库", HomeLayout.Caption(HomeLayout.Libraries, "媒体库", [first, second]));
            Assert.Equal("订阅·电影", HomeLayout.Caption(HomeLayout.MoviePilotMovies, "订阅·电影", [first, second]));
            Assert.Equal("最近添加 · 电影", HomeLayout.Caption(awayKey, "最近添加 · 电影", [first, second]));
            Assert.Equal("最近添加 · 电影", HomeLayout.Caption("library:same", "最近添加 · 电影", [first, second]));
            Assert.Equal("最近添加 · 电影", HomeLayout.Caption(firstKey, "最近添加 · 电影", null));

            // 前缀只在屏上：调用方存回设置的仍是传进来的原句，钥匙本身也没有被改写。
            Assert.Equal("最近添加 · 电影", HomeLayout.Caption(firstKey, "最近添加 · 电影", [first, second]).Split(" · ", 2)[1]);
            Assert.Equal(HomeLayout.LibraryKey(first.Bind(new EmbyItem { Id = "same", Name = "电影" })), firstKey);
        });

        Test("侧栏顺序：固定排不进栏，订阅与库排同一份次序、勾选不影响入口", () =>
        {
            var first = Scope("a", "user").Bind(new EmbyItem { Id = "movies", Name = "电影" });
            var second = Scope("b", "other").Bind(new EmbyItem { Id = "shows", Name = "电视剧" });
            var firstKey = HomeLayout.LibraryKey(first);
            var secondKey = HomeLayout.LibraryKey(second);
            var plan = HomeLayout.Plan(null, [first, second]).ToList();
            var order = HomeLayout.SidebarOrder(plan, [firstKey, secondKey]);

            // 继续观看、媒体库、接下来看是主页的货架，不进栏；两条订阅在出厂次序里补在库后面。
            Assert.Equal($"{firstKey},{secondKey},{HomeLayout.MoviePilotMovies},{HomeLayout.MoviePilotSeries}",
                string.Join(',', order));

            // 用户把「订阅·电影」拖到最前、把电影库勾掉：栏里订阅排第一，勾掉的库仍有入口 ——
            // 那一列管的是主页显不显示，侧栏不该跟着少一行。
            var movie = plan.Single(row => row.Key == HomeLayout.MoviePilotMovies);
            plan.Remove(movie);
            plan.Insert(0, movie);
            plan = [.. plan.Select(row => row.Key == firstKey ? row with { Visible = false } : row)];
            order = HomeLayout.SidebarOrder(plan, [firstKey, secondKey]);
            Assert.Equal($"{HomeLayout.MoviePilotMovies},{firstKey},{secondKey},{HomeLayout.MoviePilotSeries}",
                string.Join(',', order));

            // 版面里没有的库（这一跑刚读出来、设置文件还没写回去）补在末尾，入口不会悄悄消失。
            var thirdKey = HomeLayout.LibraryKey(Scope("c", "third").Bind(new EmbyItem { Id = "music", Name = "音乐" }));
            order = HomeLayout.SidebarOrder(plan, [firstKey, secondKey, thirdKey]);
            Assert.Equal(5, order.Count);
            Assert.Equal(thirdKey, order[^1]);
        });

        Test("侧栏顺序：新版入口表把汇总订阅放在库之间，电影和电视剧入口相邻", () =>
        {
            var first = Scope("a", "user").Bind(new EmbyItem { Id = "movies", Name = "电影" });
            var second = Scope("b", "other").Bind(new EmbyItem { Id = "shows", Name = "电视剧" });
            var firstKey = HomeLayout.LibraryKey(first);
            var secondKey = HomeLayout.LibraryKey(second);
            var subscriptionKey = HomeLibraryLayout.SubscriptionLibraryKey;
            var entries = new List<HomeRowSetting>
            {
                new() { Key = secondKey, Title = second.Name },
                new() { Key = subscriptionKey, Title = "订阅" },
                new() { Key = firstKey, Title = first.Name, Visible = false }
            };
            var legacy = HomeLayout.Plan(null, [first, second]);
            var order = HomeLayout.SidebarOrder(legacy, [firstKey, secondKey], entries);

            Assert.Equal($"{secondKey},{HomeLayout.MoviePilotMovies},{HomeLayout.MoviePilotSeries},{firstKey}",
                string.Join(',', order));
            Assert.True(order.Contains(firstKey), "主页取消勾选只隐藏主页卡片，侧栏仍保留入口");
            Assert.False(order.Contains(subscriptionKey), "汇总库只是排序键，侧栏仍展示两条实际目的地");
        });

        Test("侧栏顺序：新子表为空或尚未有媒体库时维持旧主页排序规则", () =>
        {
            const string firstKey = "library:first";
            const string secondKey = "library:second";
            var legacy = new[]
            {
                new HomeRowPlan(HomeLayout.MoviePilotMovies, "订阅·电影", true),
                new HomeRowPlan(firstKey, "最近添加 · 电影", false),
                new HomeRowPlan(HomeLayout.MoviePilotSeries, "订阅·电视剧", true),
                new HomeRowPlan(secondKey, "最近添加 · 剧集", true)
            };

            var empty = HomeLayout.SidebarOrder(legacy, [firstKey, secondKey], []);
            Assert.Equal($"{HomeLayout.MoviePilotMovies},{firstKey},{HomeLayout.MoviePilotSeries},{secondKey}",
                string.Join(',', empty));
            var unsubscribed = HomeLayout.SidebarOrder(legacy, [firstKey, secondKey], [
                new HomeRowSetting { Key = HomeLibraryLayout.SubscriptionLibraryKey, Title = "订阅", Visible = true }
            ]);
            Assert.Equal(string.Join(',', empty), string.Join(',', unsubscribed));
        });

        Test("聚合主页：移除来源文字仍保留独立货架、排列和勾选", () =>
        {
            var first = Scope("a", "user").Bind(new EmbyItem { Id = "same", Name = "电影" });
            var second = Scope("a", "other").Bind(new EmbyItem { Id = "same", Name = "电影" });
            var single = HomeLayout.Plan([new HomeRowSetting { Key = HomeLayout.LibraryKey(first), Visible = false,
                Title = "最近添加 · 电影 · a · user" }], [first]);
            Assert.Equal("最近添加 · 电影", single[0].Title);
            var multiple = HomeLayout.Plan(HomeLayout.Save(single), [first, second]);
            Assert.Equal("最近添加 · 电影", multiple[0].Title);
            Assert.False(multiple[0].Visible);
            var restored = HomeLayout.Plan(HomeLayout.Save(multiple), [first, second]);
            Assert.True(multiple.Select(row => row.Key).SequenceEqual(restored.Select(row => row.Key)));
            Assert.False(restored[0].Visible);
            Assert.Equal(2, restored.Count(row => HomeLayout.LibraryId(row.Key) == "same"));
            Assert.True(restored.Where(row => HomeLayout.LibraryId(row.Key) is not null).All(row => row.Title == "最近添加 · 电影"));
        });

        Test("聚合轮播：同一来源的同剧合并，不同来源相同剧 ID 分别保留", () =>
        {
            var first = Scope("a", "user");
            var second = Scope("b", "user");
            EmbyItem Episode(EmbySessionScope source, string id) => source.Bind(new EmbyItem
            {
                Id = id,
                Type = EmbyItemType.Episode,
                SeriesId = "same-series",
                BackdropImageTags = ["backdrop"]
            });
            var slides = HomeCarousel.Slides([Episode(first, "1"), Episode(first, "2"), Episode(second, "1")]);
            Assert.Equal(2, slides.Count);
            Assert.False(slides[0].IdentityKey == slides[1].IdentityKey);
        });

        Test("聚合主页：迁移旧库偏好，来源临时离线后保留版面位置和勾选", () =>
        {
            var first = Scope("a", "user").Bind(new EmbyItem { Id = "same", Name = "电影" });
            var second = Scope("b", "user").Bind(new EmbyItem { Id = "same", Name = "电影" });
            var plan = HomeLayout.Plan([new HomeRowSetting { Key = HomeLayout.LibraryKey("same"), Visible = false }], [first, second]);
            Assert.Equal(HomeLayout.LibraryKey(first), plan[0].Key);
            Assert.False(plan[0].Visible);
            var offline = HomeLayout.Plan(HomeLayout.Save(plan), [second]);
            Assert.Equal(HomeLayout.LibraryKey(first), offline[0].Key);
            Assert.False(offline[0].Visible);
            var restored = HomeLayout.Plan(HomeLayout.Save(offline), [first, second]);
            Assert.Equal(HomeLayout.LibraryKey(first), restored[0].Key);
            Assert.False(restored[0].Visible);
        });
    }

    private static ItemsResult Page(int total, params string[] ids) => new()
    {
        Items = ids.Select(id => new EmbyItem { Id = id }).ToList(),
        TotalRecordCount = total
    };

    private static EmbySessionScope Scope(string server, string account)
    {
        var connection = new EmbyConnection(new Uri($"https://{server}.invalid/"), "fixture", account, account,
            server, DeviceIdentity.Create("aggregate-fixture", "test"));
        return AnonymousScopeFixture.DetachedIdentity(connection,
            new ServerProfile { Id = server, Name = server }, new AccountProfile { Id = account, Username = account });
    }

    /// <summary>飞牛音乐只交出「音乐」一格；首页改标判据按来源类型分开数。</summary>
    private static EmbySessionScope MusicScope(string server, string account)
    {
        var connection = new EmbyConnection(new Uri($"https://{server}.invalid/"), "fixture", account, account,
            server, DeviceIdentity.Create("aggregate-fixture", "test"))
        { ServerKind = MediaServerKind.FnMusic };
        return AnonymousScopeFixture.DetachedIdentity(connection,
            new ServerProfile { Id = server, Name = server }, new AccountProfile { Id = account, Username = account });
    }

    private static void Case(string name, Func<Task> run) =>
        Test(name, () => run().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
}
