using System.Net;
using System.Text.Json;
using Momoka.Emby;
using Momoka.Shell;
using static Momoka.Tests.TestHarness;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main()
    {
        Test("匿名筛选键鼠交替只认同一鼠标的一次按放或目标上的一次首按", () =>
        {
            var mouse = new FilterInputWitness();
            Assert.False(mouse.Complete(keyboard: false));
            mouse.Press(7);
            Assert.False(mouse.Complete(keyboard: false));
            mouse.Release(7);
            Assert.True(mouse.Complete(keyboard: false));
            Assert.False(mouse.Complete(keyboard: true));
            mouse.Press(7);
            Assert.False(mouse.Complete(keyboard: false));
            var other = new FilterInputWitness();
            other.Press(2);
            other.Release(3);
            Assert.False(other.Complete(keyboard: false));
            var reversed = new FilterInputWitness();
            reversed.Release(1);
            reversed.Press(1);
            Assert.False(reversed.Complete(keyboard: false));
            var key = new FilterInputWitness();
            key.Key(onTarget: true, repeated: false);
            Assert.True(key.Complete(keyboard: true));
            Assert.False(key.Complete(keyboard: false));
            key.Key(onTarget: true, repeated: false);
            Assert.False(key.Complete(keyboard: true));
            foreach (var (focused, repeated) in new[] { (false, false), (false, true), (true, true) })
            {
                var invalid = new FilterInputWitness();
                invalid.Key(focused, repeated);
                Assert.False(invalid.Complete(keyboard: true));
            }
            var mixed = new FilterInputWitness();
            mixed.Press(4);
            mixed.Release(4);
            mixed.Key(onTarget: true, repeated: false);
            Assert.False(mixed.Complete(keyboard: true));
            Assert.False(mixed.Complete(keyboard: false));
        });
        Test("从搜索继续仅供手动：播种身份与前六步明确单列，后半仍须真实输入", () =>
        {
            KeyboardJourneyProbeRules.RequireResumeMode(false, false);
            KeyboardJourneyProbeRules.RequireResumeMode(true, false);
            KeyboardJourneyProbeRules.RequireResumeMode(true, true);
            Assert.Throws<InvalidOperationException>(() => KeyboardJourneyProbeRules.RequireResumeMode(false, true));
            Assert.Contains("前六步上轮已验证", KeyboardJourneyProbeRules.ManualInstruction("search-ready", true));
            Assert.Contains("本轮账号为匿名播种", KeyboardJourneyProbeRules.ManualInstruction("search-ready", true));
            Assert.Contains("第7步", KeyboardJourneyProbeRules.ManualInstruction("search-ready", true));
            Assert.False(KeyboardJourneyProbeRules.ManualInstruction("search-ready", false).Contains("匿名播种", StringComparison.Ordinal));
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var source = File.ReadAllText(Path.Combine(directory!.FullName, "src/Momoka.Shell/ShellNavigationProbe.KeyboardJourney.cs"));
            Assert.Contains("KeyboardJourneyProbeRules.RequireResumeMode(manual, resumeFromAnonymousSeed);", source);
            RequireSeedReceiptFields(source);
            Assert.Contains("Read(\"anonymous-first-six-seeded\"", source);
            Assert.Contains("await fixture.Session.SignInAsync", source);
            Assert.Contains("await Stage(\"search-ready\"", source);
            Assert.Contains("KeyboardJourneyProbeRules.RequireFinal", source);
            Assert.Contains("if (minimumKeys > 0) KeyboardJourneyProbeRules.RequireKeyProgress(before, keys);", source);
        });
        Test("从结果继续仅播种匿名查询，真实后半按键与回执明确范围", () =>
        {
            Assert.Contains("本轮从结果继续", KeyboardJourneyProbeRules.ManualInstruction("result-ready", false, true));
            Assert.Contains("搜索结果为匿名播种", KeyboardJourneyProbeRules.ManualInstruction("result-ready", false, true));
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var source = File.ReadAllText(Path.Combine(directory!.FullName, "src/Momoka.Shell/ShellNavigationProbe.KeyboardJourney.cs"));
            Assert.Contains("await searchPage.SubmitSearchAsync(KeyboardJourneyProbeServer.Keyword);", source);
            Assert.Contains("Read(\"anonymous-search-seeded\"", source);
            Assert.Contains("resumedFromResult = resumeFromResult", source);
            Assert.Contains("seededSearch = resumeFromResult", source);
            Assert.Contains("await Stage(\"result-ready\"", source);
            Assert.Contains("KeyboardJourneyProbeRules.RequireFinal", source);
        });
        Test("从搜索继续回执接线忽略格式换行但拒绝字段或值漂移", () =>
        {
            var expressions = "resumedFromSearch = resumeFromSearch, resumedFromResult = resumeFromResult, seededIdentity = resumeFromAnonymousSeed, seededSearch = resumeFromResult";
            RequireSeedReceiptFields(expressions + "\n" + expressions);
            RequireSeedReceiptFields(expressions.Replace(", ", ",\n                ") + "\n" + expressions.Replace(", ", ",\n                "));
            foreach (var invalid in new[] { expressions, (expressions + "\n" + expressions).Replace("seededIdentity", "otherIdentity", StringComparison.Ordinal),
                (expressions + "\n" + expressions).Replace("= resumeFromSearch", "= false", StringComparison.Ordinal),
                (expressions + "\n" + expressions).Replace("= resumeFromAnonymousSeed", "= resumeFromSearch", StringComparison.Ordinal) })
                Assert.Throws<AssertionException>(() => RequireSeedReceiptFields(invalid));
        });
        Test("手动取消单独记录且重新抛出，不能冒称完整通过", () =>
        {
            Assert.Contains("取消不是通过", KeyboardJourneyProbeRules.ManualInstruction("cancelled"));
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var source = File.ReadAllText(Path.Combine(directory!.FullName, "src/Momoka.Shell/ShellNavigationProbe.KeyboardJourney.cs"));
            var start = source.IndexOf("catch (OperationCanceledException) when (cancelled.IsCancellationRequested)", StringComparison.Ordinal);
            var end = source.IndexOf("        finally", start, StringComparison.Ordinal);
            Assert.True(start >= 0 && end > start);
            Assert.Contains("WriteStage(\"cancelled\"", source[start..end]);
            Assert.Contains("throw;", source[start..end]);
        });
        Test("原生搜索名称：媒体库与设置外层有本地化名并保留原生模板传给输入层", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var root = directory!.FullName;
            System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
            var resources = System.Xml.Linq.XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Strings/zh-Hans/Resources.resw"));
            foreach (var (file, name, uid, label) in new[] { ("LibraryPage.xaml", "SearchInput", "LibrarySearchBox", "搜索媒体库"),
                ("SettingsPage.xaml", "SettingsSearchBox", "SettingsSearchBox", "搜索设置") })
            {
                var page = System.Xml.Linq.XDocument.Load(Path.Combine(root, "src/Momoka.Shell/Views", file));
                var control = page.Descendants().Single(node => (string?)node.Attribute(x + "Name") == name);
                Assert.Equal("AutoSuggestBox", control.Name.LocalName);
                Assert.Equal(uid, (string?)control.Attribute(x + "Uid"));
                Assert.Equal(label, (string?)control.Attribute("AutomationProperties.Name"));
                Assert.False(control.Attributes().Any(attribute => attribute.Name.LocalName == "Template"));
                var key = uid + ".[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name";
                Assert.Equal(label, resources.Descendants("data").Single(data => (string?)data.Attribute("name") == key).Element("value")!.Value);
            }
            var probe = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.KeyboardJourney.cs"));
            Assert.Contains("KeyboardJourneyProbeRules.RequireName(inputPeer.GetName(), peer.GetName());", probe);
            Assert.Contains("box.Name == \"TextBox\"", probe);
        });
        Test("手动键盘提示：12步中文动作与5分钟时限，普通模式仍60秒", () =>
        {
            Assert.Equal(300_000, KeyboardJourneyProbeRules.ManualStageMilliseconds);
            Assert.Equal(60_000, KeyboardJourneyProbeRules.AutomaticStageMilliseconds);
            var stages = new[] { "address-ready", "username-ready", "password-ready", "account-ready", "source-ready", "search-entry-ready",
                "search-ready", "result-ready", "settings-entry-ready", "settings-ready", "settings-close-ready", "back-ready" };
            foreach (var stage in stages)
            {
                var text = KeyboardJourneyProbeRules.ManualInstruction(stage);
                Assert.Contains("第", text);
                Assert.Contains("步", text);
                Assert.True(text.Any(ch => ch is >= '\u4e00' and <= '\u9fff'));
            }
            Assert.Contains(KeyboardJourneyProbeServer.Address, KeyboardJourneyProbeRules.ManualInstruction("address-ready"));
            Assert.Contains(KeyboardJourneyProbeServer.Username, KeyboardJourneyProbeRules.ManualInstruction("username-ready"));
            Assert.Contains(KeyboardJourneyProbeServer.Password, KeyboardJourneyProbeRules.ManualInstruction("password-ready"));
            Assert.Contains(KeyboardJourneyProbeServer.Keyword, KeyboardJourneyProbeRules.ManualInstruction("search-ready"));
        });
        Test("手动键盘提示：独立提示行/取消入口/状态播报不覆盖产品按钮", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var root = directory!.FullName;
            var prompt = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.KeyboardManualPrompt.cs"));
            var journey = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.KeyboardJourney.cs"));
            var inspect = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.Inspect.cs"));
            Assert.Contains("KeyboardManualInstruction", prompt);
            Assert.Contains("AutomationLiveSetting.Polite", prompt);
            Assert.Contains("KeyboardManualCancel", prompt);
            Assert.Contains("cancel(\"cancel-button\")", prompt);
            Assert.Contains("cancel(\"cancel-accelerator\")", prompt);
            Assert.Contains("Grid.SetRow(shell, 1);", journey);
            Assert.Contains("cancelled.Token.ThrowIfCancellationRequested();", journey);
            Assert.Contains("Task.Delay(50, cancelled.Token)", journey);
            Assert.Contains("settingsWitnessHost?.RemoveHandler", journey);
            Assert.Contains("InspectKeyboardJourneyManual", inspect);
            Assert.Contains("KeyboardJourneyAsync(manual: true)", inspect);
            Assert.Contains("inspectKeyboardStarted.TrySetResult();", inspect);
            Assert.Contains("Task.Delay(TimeSpan.FromMinutes(20))", inspect);
        });
        Test("手动提示几何拒绝未连接、零文字、越界与兄弟层覆盖", () =>
        {
            var reading = new KeyboardManualPromptReading(true, true, 0, 40, 760, 90, 760, 760, 450, 72, 1);
            KeyboardJourneyProbeRules.RequireVisiblePrompt(reading);
            foreach (var invalid in new[] { reading with { Connected = false }, reading with { Visible = false },
                reading with { ZIndex = 0 }, reading with { Width = 0 }, reading with { Height = 0 },
                reading with { InstructionWidth = 0 }, reading with { InstructionHeight = 0 }, reading with { Left = -5 },
                reading with { Top = -5 }, reading with { Width = 770 }, reading with { Top = 700 }, reading with { Left = double.NaN },
                reading with { RootWidth = 0 }, reading with { RootHeight = double.NaN }, reading with { RootWidth = double.PositiveInfinity },
                reading with { InstructionWidth = double.PositiveInfinity } })
                Reject(() => KeyboardJourneyProbeRules.RequireVisiblePrompt(invalid));
        });
        Test("取消入口只拒激活键的重复按下，单次Enter/Space和其它键仍可达", () =>
        {
            Assert.True(KeyboardJourneyProbeRules.IgnoreRepeatedCancelPress(true, true));
            Assert.False(KeyboardJourneyProbeRules.IgnoreRepeatedCancelPress(true, false));
            Assert.False(KeyboardJourneyProbeRules.IgnoreRepeatedCancelPress(false, true));
            Assert.False(KeyboardJourneyProbeRules.IgnoreRepeatedCancelPress(false, false));
        });
        Test("提示原生接线保留Window.Content及原行，阶段有几何断言且取消先存来源", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var root = directory!.FullName;
            var prompt = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.KeyboardManualPrompt.cs"));
            var journey = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.KeyboardJourney.cs"));
            Assert.Contains("Canvas.SetZIndex(Surface, 1);", prompt);
            Assert.Contains("TabIndex = int.MaxValue", prompt);
            Assert.Contains("args.KeyStatus.WasKeyDown", prompt);
            Assert.Contains("KeyboardJourneyProbeRules.RequireVisiblePrompt(activePrompt.ReadGeometry());", journey);
            Assert.False(journey.Contains("settingsFrameworkWindow.Content =", StringComparison.Ordinal));
            Assert.Contains("settingsPromptHost.RowDefinitions.Insert(1", journey);
            Assert.Contains("if (row >= 1) Grid.SetRow(element, row + 1);", journey);
            Assert.Contains("settingsPromptHost.RowDefinitions.RemoveAt(1);", journey);
            Assert.Contains("Grid.SetRow(element, row);", journey);
            Assert.Contains("promptGeometry =", journey);
            var start = journey.IndexOf("void CancelManual(string source)", StringComparison.Ordinal);
            Assert.True(start >= 0);
            var cancel = journey[start..];
            var read = cancel.IndexOf("Read(\"cancel-requested\"", StringComparison.Ordinal);
            var stop = cancel.IndexOf("cancelled.Cancel();", StringComparison.Ordinal);
            Assert.True(read >= 0 && stop > read);
            Assert.Contains("cancelSource ??= source;", cancel);
            Assert.Contains("cancelSource,", journey);
        });
        Test("主提示子树在Shell后登记，默认同TabIndex时取消入口保持末序", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var source = File.ReadAllText(Path.Combine(directory!.FullName, "src/Momoka.Shell/ShellNavigationProbe.KeyboardJourney.cs"));
            var shell = source.IndexOf("manualHost.Children.Add(shell);", StringComparison.Ordinal);
            var prompt = source.IndexOf("manualHost.Children.Add(prompt.Surface);", StringComparison.Ordinal);
            Assert.True(shell >= 0 && prompt > shell);
            Assert.Equal(-1, source.IndexOf("manualHost.Children.Add(prompt.Surface);", 0, shell, StringComparison.Ordinal));
            var settings = source.IndexOf("settingsPromptHost.Children.Add(settingsPrompt.Surface);", StringComparison.Ordinal);
            Assert.True(settings >= 0);
        });
        Test("设置Tab验收只接受正Tab离开搜索后ShiftTab返回，任意两个键不能通过", () =>
        {
            var sequence = new KeyboardSettingsTabSequence();
            sequence.Observe(false, false, false, false, false, true, true);
            sequence.Observe(false, false, false, false, false, true, true);
            Assert.False(sequence.Complete);
            sequence.Observe(true, false, false, false, false, true, false);
            Assert.Equal(1, sequence.Steps);
            Assert.False(sequence.Complete);
            sequence.Observe(true, true, false, false, false, false, true);
            Assert.True(sequence.Complete);
            Assert.Equal(2, sequence.Steps);
        });
        Test("设置Tab验收拒逆序、未离焦、重复Tab、CtrlAlt组合与非搜索起点", () =>
        {
            foreach (var invalid in new[]
            {
                new (bool Tab, bool Shift, bool Ctrl, bool Alt, bool Repeated, bool WasIn, bool NowIn)[]
                    { (true, true, false, false, false, true, false), (true, false, false, false, false, false, true) },
                [(true, false, false, false, false, true, true), (true, true, false, false, false, true, true)],
                [(true, false, false, false, false, true, false), (true, false, false, false, false, false, true)],
                [(true, false, true, false, false, true, false), (true, true, false, false, false, false, true)],
                [(true, false, false, true, false, true, false), (true, true, false, false, false, false, true)],
                [(true, false, false, false, true, true, false), (true, true, false, false, false, false, true)],
                [(true, false, false, false, false, false, false), (true, true, false, false, false, false, true)]
            })
            {
                var sequence = new KeyboardSettingsTabSequence();
                foreach (var press in invalid) sequence.Observe(press.Tab, press.Shift, press.Ctrl, press.Alt, press.Repeated, press.WasIn, press.NowIn);
                Assert.False(sequence.Complete);
            }
        });
        Test("设置Tab原生witness读取修饰键与导航后焦点，离阶段解除并拒迟到回调", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var source = File.ReadAllText(Path.Combine(directory!.FullName, "src/Momoka.Shell/ShellNavigationProbe.KeyboardJourney.cs"));
            Assert.Contains("args.Key == VirtualKey.Tab", source);
            foreach (var modifier in new[] { "Native.ShiftHeld", "Native.CtrlHeld", "Native.AltHeld" }) Assert.Contains(modifier, source);
            Assert.Contains("var wasInSearch = IsWithin(settingsSearch);", source);
            Assert.Contains("var nowInSearch = IsWithin(settingsSearch);", source);
            Assert.Contains("tabSequence.Observe(tab, shift, control, alt, repeated, wasInSearch, nowInSearch);", source);
            Assert.Contains("tabGeneration != settingsTabGeneration", source);
            Assert.Contains("settingsTabWitnessHost.RemoveHandler", source);
            Assert.Contains("settingsTabSequence = settingsTabs?.Steps", source);
            Assert.Contains("settingsTabKeys = settingsTabObservations.ToArray()", source);
            Assert.Contains("() => tabSequence.Complete && IsWithin(settingsSearch), minimumKeys: 2", source);
        });
        Test("键盘流程菜单按键独立挂Flyout分支并在finally解绑，来源仍要求按键增量", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var source = File.ReadAllText(Path.Combine(directory!.FullName, "src/Momoka.Shell/ShellNavigationProbe.KeyboardJourney.cs"));
            Assert.Contains("accountMenuBody.AddHandler(UIElement.PreviewKeyDownEvent, witness, handledEventsToo: true);", source);
            Assert.Contains("accountMenuBody.RemoveHandler(UIElement.PreviewKeyDownEvent, witness);", source);
            var start = source.IndexOf("await Stage(\"source-ready\"", StringComparison.Ordinal);
            var end = source.IndexOf("Require(!accountMenu.IsOpen", start, StringComparison.Ordinal);
            Assert.False(source[start..end].Contains("minimumKeys: 0", StringComparison.Ordinal));
        });
        Test("键盘来源阶段等待自己的账号菜单关闭，不把别的提示气泡算成账号浮层", () =>
        {
            Assert.True(KeyboardJourneyProbeRules.SourceReady(true, true, false, false));
            Assert.False(KeyboardJourneyProbeRules.SourceReady(true, true, true, false));
            Assert.False(KeyboardJourneyProbeRules.SourceReady(true, true, false, true));
            Assert.False(KeyboardJourneyProbeRules.SourceReady(false, true, false, false));
            Assert.False(KeyboardJourneyProbeRules.SourceReady(true, false, false, false));
        });
        InfoTableProbeTests.Register();
        InfoGeometryTraceTests.Register();
        NotificationsLayoutTests.Register();
        PlaybackReturnTraceTests.Register();
        PlaybackReturnScrollTests.Register();
        SelfCheckReadinessTests.Register();
        Test("键盘结果定位按子卡片身份，不依赖原生容器DataContext", () =>
        {
            var correct = new object();
            var wrong = new object();
            var cards = new Dictionary<object, string?> { [correct] = KeyboardJourneyProbeServer.MovieId, [wrong] = "other" };
            Assert.True(ReferenceEquals(correct, KeyboardJourneyProbeRules.FindResult([wrong, correct], container => cards[container], KeyboardJourneyProbeServer.MovieId)));
            Assert.Null(KeyboardJourneyProbeRules.FindResult([wrong], container => cards[container], KeyboardJourneyProbeServer.MovieId));
            Assert.Null(KeyboardJourneyProbeRules.FindResult([correct], _ => null, KeyboardJourneyProbeServer.MovieId));
        });
        foreach (var host in new[] { "keyboard-a.invalid", "keyboard-b.invalid" })
            Test("键盘匿名源公开信息和目录 " + host, () => TestHarnessRun(async () =>
            {
                var server = new KeyboardJourneyProbeServer();
                using var info = await server.ReplyAsync(new(HttpMethod.Get, "https://" + host + "/emby/System/Info/Public"), default);
                var publicInfo = JsonSerializer.Deserialize<PublicSystemInfo>(await info.Content.ReadAsStringAsync())!;
                Assert.Equal(host, publicInfo.Id);
                Assert.Equal(MediaServerKind.Emby, publicInfo.ServerKind);
                using var views = await server.ReplyAsync(new(HttpMethod.Get, "https://" + host + "/emby/Users/keyboard-user/Views"), default);
                Assert.Equal("keyboard-library", JsonSerializer.Deserialize<ItemsResult>(await views.Content.ReadAsStringAsync())!.Items.Single().Id);
            }));
        Test("键盘匿名源只有正确人工账号密码能够登录", () => TestHarnessRun(async () =>
        {
            var server = new KeyboardJourneyProbeServer();
            using var correct = Authentication(KeyboardJourneyProbeServer.Username, KeyboardJourneyProbeServer.Password);
            using var response = await server.ReplyAsync(correct, default);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var auth = JsonSerializer.Deserialize<AuthenticationResult>(await response.Content.ReadAsStringAsync())!;
            Assert.Equal(KeyboardJourneyProbeServer.Username, auth.User!.Id);
            Assert.False(auth.User.Policy!.IsAdministrator);
            using var wrong = Authentication(KeyboardJourneyProbeServer.Username, "wrong");
            using var rejected = await server.ReplyAsync(wrong, default);
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
            Assert.Equal(2, server.AuthenticationPosts);
        }));
        Test("键盘搜索只从第二匿名来源返回固定影片，详情不包含媒体URL", () => TestHarnessRun(async () =>
        {
            var server = new KeyboardJourneyProbeServer();
            foreach (var (host, count) in new[] { ("keyboard-a.invalid", 0), ("keyboard-b.invalid", 1) })
            {
                using var response = await server.ReplyAsync(new(HttpMethod.Get, "https://" + host + "/emby/Users/keyboard-user/Items?SearchTerm=keyboard-query"), default);
                var page = JsonSerializer.Deserialize<ItemsResult>(await response.Content.ReadAsStringAsync())!;
                Assert.Equal(count, page.TotalRecordCount);
                Assert.Equal(count, page.Items.Count);
            }
            using var detail = await server.ReplyAsync(new(HttpMethod.Get, "https://keyboard-b.invalid/emby/Users/keyboard-user/Items/keyboard-movie"), default);
            var item = JsonSerializer.Deserialize<EmbyItem>(await detail.Content.ReadAsStringAsync())!;
            Assert.Equal(KeyboardJourneyProbeServer.MovieId, item.Id);
            Assert.True(item.MediaSources.All(source => string.IsNullOrEmpty(source.Path)));
        }));
        Test("键盘匿名源拒绝真实目标、未知写入和取消", () => TestHarnessRun(async () =>
        {
            var server = new KeyboardJourneyProbeServer();
            await RejectAsync(() => server.ReplyAsync(new(HttpMethod.Get, "https://example.com/Items"), default));
            await RejectAsync(() => server.ReplyAsync(new(HttpMethod.Post, "https://keyboard-a.invalid/Items/a"), default));
            await RejectAsync(() => server.ReplyAsync(new(HttpMethod.Get, "https://keyboard-a.invalid/unknown"), default));
            Assert.Equal(1, server.RejectedWrites);
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            try { using var response = await server.ReplyAsync(new(HttpMethod.Get, KeyboardJourneyProbeServer.Address + "/Items"), canceled.Token); throw new AssertionException("取消仍执行"); }
            catch (OperationCanceledException) { }
        }));
        Test("键盘流程读数拒绝虚假输入、缺失焦点/名称/角色和错误字段名", () =>
        {
            KeyboardJourneyProbeRules.RequireFocus("服务器地址", "Edit", true);
            KeyboardJourneyProbeRules.RequireName("服务器地址", "服务器地址");
            KeyboardJourneyProbeRules.RequireKeyProgress(10, 11);
            foreach (var action in new Action[]
            {
                () => KeyboardJourneyProbeRules.RequireFocus("", "Edit", true),
                () => KeyboardJourneyProbeRules.RequireFocus("服务器地址", "", true),
                () => KeyboardJourneyProbeRules.RequireFocus("服务器地址", "Edit", false),
                () => KeyboardJourneyProbeRules.RequireName("错误名称夹具", "服务器地址"),
                () => KeyboardJourneyProbeRules.RequireKeyProgress(10, 10)
            }) Reject(action);
        });
        Test("键盘最终回执拒绝丢查询、错来源、真播放和多登录/写入", () =>
        {
            KeyboardJourneyProbeRules.RequireFinal(KeyboardJourneyProbeServer.Keyword, true, 0, 1, 0);
            foreach (var action in new Action[]
            {
                () => KeyboardJourneyProbeRules.RequireFinal("", true, 0, 1, 0),
                () => KeyboardJourneyProbeRules.RequireFinal(KeyboardJourneyProbeServer.Keyword, false, 0, 1, 0),
                () => KeyboardJourneyProbeRules.RequireFinal(KeyboardJourneyProbeServer.Keyword, true, 1, 1, 0),
                () => KeyboardJourneyProbeRules.RequireFinal(KeyboardJourneyProbeServer.Keyword, true, 0, 2, 0),
                () => KeyboardJourneyProbeRules.RequireFinal(KeyboardJourneyProbeServer.Keyword, true, 0, 1, 1)
            }) Reject(action);
        });
        return Run();
    }

    private static HttpRequestMessage Authentication(string user, string password) => new(HttpMethod.Post, "https://keyboard-a.invalid/emby/Users/AuthenticateByName")
    { Content = new StringContent(JsonSerializer.Serialize(new { UserName = user, Pw = password })) };
    private static void RequireSeedReceiptFields(string source)
    {
        foreach (var (field, value) in new[] { ("resumedFromSearch", "resumeFromSearch"), ("resumedFromResult", "resumeFromResult"),
            ("seededIdentity", "resumeFromAnonymousSeed"), ("seededSearch", "resumeFromResult") })
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(source, @"\b" + field + @"\s*=\s*" + value + @"\b").Count,
                "阶段与最终读数必须分别保留来源播种字段和原值：" + field);
    }
    private static void TestHarnessRun(Func<Task> action)
    {
        var running = action();
        while (!running.IsCompleted) Thread.Sleep(1);
        if (running.IsFaulted) throw running.Exception!.InnerException!;
        if (running.IsCanceled) throw new OperationCanceledException();
    }
    private static void Reject(Action action)
    {
        try { action(); throw new AssertionException("接受错误读数"); }
        catch (InvalidOperationException) { }
    }
    private static async Task RejectAsync(Func<Task<HttpResponseMessage>> action)
    {
        try { using var response = await action(); throw new AssertionException("接受禁止请求"); }
        catch (InvalidOperationException) { }
    }
}
