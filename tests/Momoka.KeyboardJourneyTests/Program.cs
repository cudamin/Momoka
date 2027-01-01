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
        Test("设置下拉纯键盘只接受首个 Tab 实际转到媒体框和空格展开，混入鼠标、悬停或错向均无效", () =>
        {
            var good = new SelectionInputWitness(keyboardOnly: true);
            foreach (var (action, key, shift) in new[]
            {
                ("entry-tab", "tab", false), ("entry-space", "space", false), ("escape", "escape", false),
                ("reverse", "tab", true), ("tab", "tab", false), ("space", "space", false),
                ("down", "down", false), ("enter", "enter", false)
            })
            {
                Assert.Equal(action, good.Expected);
                good.Key(key, shift, false, false, true);
                good.Confirm(true);
                Assert.False(good.Invalid);
            }
            Assert.Equal(8, good.Total);
            Assert.True(good.Complete);
            foreach (var bad in new Action<SelectionInputWitness>[]
            {
                w => w.Press(8, true), w => w.Hover(true), w => w.Key("tab", true, false, false, true),
                w => w.Key("space", false, false, false, true), w => w.Key("tab", false, false, true, true),
                w => w.Key("tab", false, false, false, false),
                w => { w.Key("tab", false, false, false, true); w.Confirm(true); w.Hover(true); },
                w => { w.Key("tab", false, false, false, true); w.Confirm(true); w.Key("enter", false, false, false, true); }
            })
            {
                var invalid = new SelectionInputWitness(keyboardOnly: true);
                bad(invalid);
                Assert.True(invalid.Invalid);
                Assert.False(invalid.Complete);
            }
        });
        Test("设置下拉键鼠须同指按放、实际悬停、取消、逆向与正向转焦、重开和确认", () =>
        {
            static SelectionInputWitness Opened()
            {
                var witness = new SelectionInputWitness();
                witness.Press(42, true);
                witness.Release(42, true);
                witness.Confirm(true);
                witness.Hover(true);
                witness.Confirm(true);
                Assert.False(witness.Invalid);
                Assert.Equal("escape", witness.Expected);
                return witness;
            }
            var good = Opened();
            foreach (var (key, shift) in new[]
            {
                ("escape", false), ("tab", true), ("tab", false), ("space", false), ("down", false), ("enter", false)
            })
            {
                good.Key(key, shift, false, false, true);
                Assert.True(good.Seen);
                good.Confirm(true);
            }
            Assert.True(good.Complete);
            Assert.Equal(8, good.Steps);
            foreach (var bad in new Action<SelectionInputWitness>[]
            {
                w => w.Release(42, true), w => w.Press(42, false), w => w.Confirm(true), w => w.Hover(true),
                w => { w.Press(42, true); w.Release(43, true); }, w => { w.Press(42, true); w.Press(42, true); },
                w => { w.Press(42, true); w.Release(42, true); w.Confirm(true); w.Hover(false); }
            })
            {
                var witness = new SelectionInputWitness();
                bad(witness);
                Assert.True(witness.Invalid);
                Assert.False(witness.Complete);
            }
            foreach (var bad in new Action<SelectionInputWitness>[]
            {
                w => w.Key("escape", true, false, false, true), w => w.Key("escape", false, true, false, true),
                w => w.Key("escape", false, false, true, true), w => w.Key("escape", false, false, false, false),
                w => w.Key("enter", false, false, false, true), w => w.Reject(),
                w => { w.Key("escape", false, false, false, true); w.Confirm(false); },
                w => { w.Key("escape", false, false, false, true); w.Key("escape", false, false, false, true); },
                w => { w.Key("escape", false, false, false, true); w.Confirm(true); w.Key("tab", false, false, false, true); }
            })
            {
                var witness = Opened();
                bad(witness);
                witness.Confirm(true);
                Assert.True(witness.Invalid);
                Assert.False(witness.Complete);
            }
        });
        Test("更多表单键鼠只接受一次真实按放、正确方向与目标、清空后撤销再清空、遮罩按下取消", () =>
        {
            static MoreFormsInputWitness Title()
            {
                var witness = new MoreFormsInputWitness();
                witness.TitlePress(4, true);
                witness.TitleRelease(4, true);
                witness.Confirm(true);
                Assert.False(witness.Invalid);
                Assert.Equal("tab", witness.Expected);
                return witness;
            }
            static MoreFormsInputWitness Edited()
            {
                var witness = Title();
                foreach (var (key, shift, control) in new[]
                {
                    ("tab", false, false), ("tab", true, false), ("a", false, true), ("back", false, false),
                    ("z", false, true), ("a", false, true), ("back", false, false)
                })
                {
                    witness.Key(key, shift, control, false, false, true);
                    witness.Confirm(true);
                    Assert.False(witness.Invalid);
                    Assert.False(witness.Complete);
                }
                Assert.Equal("outside", witness.Expected);
                return witness;
            }
            var good = Edited();
            good.Backdrop(true, true, true, true);
            Assert.False(good.Complete);
            good.Confirm(true);
            Assert.True(good.Complete);
            Assert.Equal(9, good.Steps);
            good.Reject();
            Assert.False(good.Complete);
            var missing = new MoreFormsInputWitness();
            missing.Confirm(true);
            Assert.True(missing.Invalid);
            var broken = new MoreFormsInputWitness();
            broken.TitlePress(4, true);
            broken.TitleRelease(8, true);
            Assert.True(broken.Invalid);
            var early = Title();
            early.Backdrop(true, true, true, true);
            Assert.True(early.Invalid);
            foreach (var (key, shift, control, alt, repeat, target) in new[]
            {
                ("tab", true, false, false, false, true), ("tab", false, true, false, false, true),
                ("tab", false, false, true, false, true), ("tab", false, false, false, true, true),
                ("tab", false, false, false, false, false), ("z", false, true, false, false, true)
            })
            {
                var bad = Title();
                bad.Key(key, shift, control, alt, repeat, target);
                Assert.True(bad.Invalid);
            }
            var extra = Title();
            extra.Key("tab", false, false, false, false, true);
            extra.Key("tab", false, false, false, false, true);
            Assert.True(extra.Invalid);
            foreach (var (mouse, outside, handled, front, outcome) in new[]
            {
                (false, true, true, true, true), (true, false, true, true, true), (true, true, false, true, true),
                (true, true, true, false, true), (true, true, true, true, false)
            })
            {
                var bad = Edited();
                bad.Backdrop(mouse, outside, handled, front);
                bad.Confirm(outcome);
                Assert.True(bad.Invalid);
                Assert.False(bad.Complete);
            }
        });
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
            Assert.Contains("KeyboardJourneyProbeRules.RequireKeyProgress(before, keys);", source);
            Assert.DoesNotContain("minimumKeys", source);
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
        Test("窄窗键盘搜索入口拒绝分界宽度、隐藏按钮和重复入口", () =>
        {
            KeyboardJourneyProbeRules.RequireSearchEntry(660, true, false);
            KeyboardJourneyProbeRules.RequireSearchEntry(699.5, true, false);
            Reject(() => KeyboardJourneyProbeRules.RequireSearchEntry(700, true, false));
            Reject(() => KeyboardJourneyProbeRules.RequireSearchEntry(1280, false, true));
            Reject(() => KeyboardJourneyProbeRules.RequireSearchEntry(660, false, false));
            Reject(() => KeyboardJourneyProbeRules.RequireSearchEntry(660, true, true));
            Reject(() => KeyboardJourneyProbeRules.RequireSearchEntry(double.NaN, true, false));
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
            var cleanup = journey[journey.IndexOf("async Task Stage(", StringComparison.Ordinal)..];
            Assert.Contains("FrameworkElement host = settingsStage ? shell.SettingsRoot", cleanup);
            Assert.Contains("stageKeys = null;", cleanup);
            Assert.Contains("else host.RemoveHandler(UIElement.PreviewKeyDownEvent, witness);", cleanup);
            Assert.Contains("system.SystemKeyDown -= SystemKey;", cleanup);
            Assert.Contains("settingsTabWitnessHost?.RemoveHandler(UIElement.PreviewKeyDownEvent, settingsTabWitness);", journey);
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
        Test("快捷键焦点诊断区分错误起点、移动拒绝、延后到达和到达后移走，不记录控件内容", () =>
        {
            var origin = new object();
            const string marker = "private-tab-test-1edb6c8f";
            var target = new string(marker.ToCharArray());
            var other = new string(marker.ToCharArray());
            Assert.False(ReferenceEquals(target, other));
            var direct = ShortcutTabObservation.Observe(origin, target, origin, true, target, target);
            Assert.Equal("direct", direct.Outcome);
            Assert.Equal("wrong-origin", ShortcutTabObservation.Observe(origin, target, null, true, target, target).Outcome);
            Assert.Equal("refused", ShortcutTabObservation.Observe(origin, target, origin, false, target, target).Outcome);
            Assert.Equal("delayed", ShortcutTabObservation.Observe(origin, target, origin, true, null, target).Outcome);
            var displaced = ShortcutTabObservation.Observe(origin, target, origin, true, target, other);
            Assert.Equal("displaced", displaced.Outcome);
            Assert.True(displaced.ImmediateExpected && !displaced.SettledExpected);
            var missed = ShortcutTabObservation.Observe(origin, target, origin, true, other, other);
            Assert.Equal("missed", missed.Outcome);
            Assert.False(missed.ImmediateExpected || missed.SettledExpected);
            Assert.DoesNotContain(marker, JsonSerializer.Serialize(new[] { direct, displaced, missed }));
        });
        Test("快捷键探针按步保留移动前后、窗口激活和指针来源，单次移动及终态身份断言不可替代", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var source = File.ReadAllText(Path.Combine(directory!.FullName, "src/Momoka.Shell/ShellNavigationProbe.Shortcuts.cs"));
            var tab = source[source.IndexOf("async Task CheckTabOrderAsync(", StringComparison.Ordinal)..source.IndexOf("async Task FilterAsync(string title)", StringComparison.Ordinal)];
            foreach (var step in new[] { "settingsWindow.Activated += Activated", "windowRoot.GettingFocus += Getting",
                "AddHandler(UIElement.PointerPressedEvent, pressed, true)", "ShortcutTabObservation.Observe(origin, expected, before, moved, immediate, actual)",
                "Require(moved && ReferenceEquals(actual, expected)", "settingsWindow.Activated -= Activated", "windowRoot.GettingFocus -= Getting",
                "RemoveHandler(UIElement.PointerPressedEvent, pressed)", "WritePerformanceEvidenceAsync(" }) Assert.Contains(step, tab);
            Assert.Equal(2, tab.Split("TryMoveFocus(", StringSplitOptions.None).Length);
            Assert.Equal(2, tab.Split(".Focus(", StringSplitOptions.None).Length);
            Assert.DoesNotContain(".Activate()", tab);
            Assert.DoesNotContain(".Text", tab);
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
        Test("页内设置紧随主窗标题，拒绝重叠及多留独立窗标题行", () =>
        {
            KeyboardJourneyProbeRules.RequireInlineLayout(48, 48, 56, 56, 688, 760, 32);
            KeyboardJourneyProbeRules.RequireInlineLayout(48, 48, 64, 162, 582, 760, 32);
            Reject(() => KeyboardJourneyProbeRules.RequireInlineLayout(32, 32, 56, 56, 688, 760, 32));
            Reject(() => KeyboardJourneyProbeRules.RequireInlineLayout(48, 80, 88, 88, 600, 760, 32));
            Reject(() => KeyboardJourneyProbeRules.RequireInlineLayout(48, 48, 32, 56, 688, 760, 32));
            Reject(() => KeyboardJourneyProbeRules.RequireInlineLayout(48, 48, 56, 47, 730, 760, 32));
            Reject(() => KeyboardJourneyProbeRules.RequireInlineLayout(48, 48, 56, 56, 0, 760, 32));
            Reject(() => KeyboardJourneyProbeRules.RequireInlineLayout(48, 48, 56, double.NaN, 688, 760, 32));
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
            Assert.Contains("() => tabSequence.Complete && IsWithin(settingsSearch)", source);
            Assert.Contains("Native.GetForegroundWindow() != settingsWindow.Handle || !IsWithin(settings)", source);
        });
        Test("键盘流程按阶段只观察目标分支，系统键不接管消息，离开时解绑", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var source = File.ReadAllText(Path.Combine(directory!.FullName, "src/Momoka.Shell/ShellNavigationProbe.KeyboardJourney.cs"));
            var start = source.IndexOf("async Task Stage(", StringComparison.Ordinal);
            var end = source.IndexOf("void WriteStage(", start, StringComparison.Ordinal);
            var stage = source[start..end];
            Assert.Contains("stage == \"source-ready\" ? accountMenuBody : shell", stage);
            Assert.Contains("host.AddHandler(UIElement.PreviewKeyDownEvent, witness, handledEventsToo: true);", stage);
            Assert.Contains("InputKeyboardSource.GetForIsland(root!.ContentIsland)", stage);
            Assert.Contains("system.SystemKeyDown += SystemKey;", stage);
            Assert.Contains("ReferenceEquals(stageKeys, observed)", stage);
            Assert.Contains("Native.GetForegroundWindow(), focused", stage);
            Assert.Contains("observed.Complete && ready()", stage);
            var cleanup = stage[stage.IndexOf("finally", StringComparison.Ordinal)..];
            Assert.Contains("stageKeys = null;", cleanup);
            Assert.Contains("system.SystemKeyDown -= SystemKey;", cleanup);
            Assert.Contains("host.RemoveHandler(UIElement.PreviewKeyDownEvent, witness);", cleanup);
            Assert.DoesNotContain(".Handled =", stage);
            Assert.DoesNotContain("minimumKeys", source);
            Assert.DoesNotContain("lastKey = args.Key.ToString()", source);
            Assert.DoesNotContain(KeyboardJourneyProbeServer.Password, source);
            Assert.Contains("input = stage == \"password-ready\" ?", source);
            Assert.Contains("keyWindow = keyWindow.ToInt64()", source);
            Assert.Contains("stageKeys = stageKeys?.Count", source);
            Assert.Contains("stageKeyValid = stageKeys?.Complete", source);
            Assert.Contains("Require(ExpectedResult(searchPage)", source);
            Assert.Contains("ExpectedResult(restoredSearch)", source);
            Assert.DoesNotContain("restoredSearch.ViewModel.Cards.All(", source);
        });
        Test("搜索与返回都要求唯一的原影片和第二来源，空表和错片不能冒充", () =>
        {
            const string host = "keyboard-b.invalid";
            const string movie = KeyboardJourneyProbeServer.MovieId;
            Assert.True(KeyboardJourneyProbeRules.ExpectedResult(1, movie, host));
            Assert.False(KeyboardJourneyProbeRules.ExpectedResult(0, null, null));
            Assert.False(KeyboardJourneyProbeRules.ExpectedResult(0, movie, host));
            Assert.False(KeyboardJourneyProbeRules.ExpectedResult(2, movie, host));
            Assert.False(KeyboardJourneyProbeRules.ExpectedResult(1, "other", host));
            Assert.False(KeyboardJourneyProbeRules.ExpectedResult(1, movie, "keyboard-a.invalid"));
            Assert.False(KeyboardJourneyProbeRules.ExpectedResult(1, movie, null));
        });
        Test("键盘阶段拒绝错键、重复、错误修饰与其他窗口，不计普通输入", () =>
        {
            foreach (var stage in new[] { "address-ready", "username-ready", "password-ready", "account-ready", "source-ready",
                "search-entry-ready", "search-ready", "result-ready", "settings-entry-ready", "settings-close-ready", "back-ready" })
            {
                var key = stage switch { "settings-close-ready" => "F4", "back-ready" => "Left", _ => "Enter" };
                var alt = key != "Enter";
                var valid = new KeyboardJourneyPresses(stage, 1);
                Assert.False(valid.Complete);
                Assert.False(valid.Observe("A", 1, 1, true, false, true, false, false));
                Assert.Equal(0, valid.Count);
                Assert.True(valid.Observe(key, 1, 1, true, false, false, alt, false));
                Assert.True(valid.Complete);
                Assert.False(valid.Observe(key, 1, 1, true, false, false, alt, false));
                Assert.False(valid.Complete);
                foreach (var (input, source, front, focus, shift, ctrl, menu, repeat) in new[]
                {
                    ("Tab", 1, 1, true, false, false, alt, false), (key, 2, 1, true, false, false, alt, false),
                    (key, 1, 2, true, false, false, alt, false), (key, 1, 1, false, false, false, alt, false),
                    (key, 1, 1, true, true, false, alt, false), (key, 1, 1, true, false, true, alt, false),
                    (key, 1, 1, true, false, false, !alt, false), (key, 1, 1, true, false, false, alt, true)
                })
                {
                    var invalid = new KeyboardJourneyPresses(stage, 1);
                    Assert.False(invalid.Observe(input, source, front, focus, shift, ctrl, menu, repeat));
                    Assert.False(invalid.Observe(key, 1, 1, true, false, false, alt, false));
                    Assert.True(invalid.Invalid);
                    Assert.False(invalid.Complete);
                }
            }
            var unknown = new KeyboardJourneyPresses("other", 1);
            Assert.False(unknown.Observe("Enter", 1, 1, true, false, false, false, false));
            var missing = new KeyboardJourneyPresses("address-ready", 0);
            Assert.False(missing.Observe("Enter", 0, 0, true, false, false, false, false));
        });
        Test("设置窗口先Tab再Shift+Tab，单键和逆序均不能完成", () =>
        {
            var valid = new KeyboardJourneyPresses("settings-ready", 2);
            Assert.True(valid.Observe("Tab", 2, 2, true, false, false, false, false));
            Assert.False(valid.Complete);
            Assert.True(valid.Observe("Tab", 2, 2, true, true, false, false, false));
            Assert.True(valid.Complete);
            var reversed = new KeyboardJourneyPresses("settings-ready", 2);
            Assert.False(reversed.Observe("Tab", 2, 2, true, true, false, false, false));
            Assert.False(reversed.Complete);
        });
        Test("键盘来源阶段等待自己的账号菜单关闭，不把别的提示气泡算成账号浮层", () =>
        {
            Assert.True(KeyboardJourneyProbeRules.SourceReady(true, true, false, false));
            Assert.False(KeyboardJourneyProbeRules.SourceReady(true, true, true, false));
            Assert.False(KeyboardJourneyProbeRules.SourceReady(true, true, false, true));
            Assert.False(KeyboardJourneyProbeRules.SourceReady(false, true, false, false));
            Assert.False(KeyboardJourneyProbeRules.SourceReady(true, false, false, false));
        });
        Test("同名影片不能互换，键盘打开的条目必须贯穿锚点、请求和异步载入", () =>
        {
            var film = new EmbyItem { Id = "return-79", Name = "匿名影片 80" };
            var twin = new EmbyItem { Id = "return-78", Name = film.Name };
            Assert.Equal(film.Name, twin.Name);
            var target = "a:" + film.Id;
            var detail = new LibraryDetailIdentity(target, target);
            Assert.True(detail.FromKeyboard(target, target, (target, true)));
            Assert.False(detail.FromKeyboard(target, target, (target, false)));
            Assert.False(detail.FromKeyboard(target, target, null));
            Assert.False(detail.FromKeyboard(target, null, (target, true)));
            Assert.False(new LibraryDetailIdentity("", "").Matches(""));
            foreach (var other in new[] { "a:" + twin.Id, "b:" + film.Id, film.Id, "" })
            {
                Assert.False(detail.FromKeyboard(target, other, (target, true)));
                Assert.False(detail.FromKeyboard(target, target, (other, true)));
                Assert.False(new LibraryDetailIdentity(other, target).FromKeyboard(target, target, (target, true)));
                Assert.False(new LibraryDetailIdentity(target, other).FromKeyboard(target, target, (target, true)));
                Assert.False(new LibraryDetailIdentity(other, other).Matches(target));
            }
            Assert.False(new LibraryDetailIdentity(null, target).Matches(target));
            Assert.False(new LibraryDetailIdentity(target, null).Matches(target));
        });
        Test("片库返回晚到海报先等真实请求与待图状态，再记录暂缓和释放", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var source = File.ReadAllText(Path.Combine(directory!.FullName, "src/Momoka.Shell/ShellNavigationProbe.LibraryReturn.cs"));
            var back = source.IndexOf("Invoke(back);", StringComparison.Ordinal);
            var wait = source.IndexOf("await UntilAsync(() => held.Task.IsCompleted", back, StringComparison.Ordinal);
            var sample = source.IndexOf("var pending = held.Task.IsCompleted", back, StringComparison.Ordinal);
            var release = source.IndexOf("release.TrySetResult(true);", sample, StringComparison.Ordinal);
            Assert.True(back >= 0 && wait > back && sample > wait && release > sample);
            Assert.Contains("returnedRepeater.TryGetElement(target) is ItemContainer", source[wait..sample]);
            Assert.Contains("after.ViewModel.Cards[target].ImagePending", source[wait..sample]);
            Assert.Contains("if (!pending) failures.Add(\"未实际暂缓原卡海报\")", source[sample..release]);
        });
        Test("片库详情首键复用滚动和返回流程，按键前后不程序移焦", () =>
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Momoka.sln"))) directory = directory.Parent;
            Assert.NotNull(directory);
            var root = directory!.FullName;
            var source = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.LibraryReturn.cs"));
            var inspect = File.ReadAllText(Path.Combine(root, "src/Momoka.Shell/ShellNavigationProbe.Inspect.cs"));
            Assert.Contains("AddCheck(\"InspectLibraryDetailKeyboard\"", inspect);
            Assert.Contains("input = \"programmatic\", physicalTab = false", source);
            Assert.Contains("RunLibraryReturnAsync(viaDisplay: false, direction, run)", source);
            Assert.Contains("RunLibraryReturnAsync(viaDisplay: true, direction, run)", source);
            var start = source.IndexOf("async Task ObserveLibraryDetailTabAsync(", StringComparison.Ordinal);
            var end = source.IndexOf("async Task RunLibraryReturnAsync(", start, StringComparison.Ordinal);
            var check = source[start..end];
            foreach (var expected in new[] { "LibraryDetailKeyboardInstruction", "Get<ScrollView>(page, \"Body\")",
                "Get<Button>(shell, \"AccountButton\")", "Get<Button>(page, \"ColumnWatchedButton\")", "Native.GetForegroundWindow() == window.Handle",
                "FocusState.Keyboard", "Native.ShiftHeld", "Native.CtrlHeld", "Native.AltHeld", "args.KeyStatus.WasKeyDown",
                "args.OriginalSource", "Current() && fromBody && On(body)", "args.InputDevice == FocusInputDeviceKind.Keyboard",
                "args.Direction == direction", "ReferenceEquals(args.OldFocusedElement, body)", "ReferenceEquals(args.NewFocusedElement, expected)",
                "Capture(\"entry\")", "Capture(\"settled\")", "-tab-screen.png", "Capture(\"after\")", "beforeShot && record.Complete(Current() && On(expected))",
                "window.FocusChanged -= Activated;", "shell.GettingFocus -= Getting;", "shell.RemoveHandler(UIElement.PreviewKeyDownEvent, key);" })
                Assert.Contains(expected, check);
            foreach (var invalid in new[] { ".Focus(", "TryMoveFocus(", "Invoke(", "SendInput", "args.Handled =", "IsTabStop =" })
                Assert.DoesNotContain(invalid, check);
            var enter = source.IndexOf("new ItemContainerAutomationPeer(container).Invoke();", end, StringComparison.Ordinal);
            var observe = source.IndexOf("await ObserveLibraryDetailTabAsync(", enter, StringComparison.Ordinal);
            var back = source.IndexOf("Invoke(back);", observe, StringComparison.Ordinal);
            Assert.True(enter > end && observe > enter && back > observe);
            Assert.Contains("ReadLibraryDetail(page).Matches(identity)", check);
            Assert.Contains("(page.NavigationRequest as DetailRequest)?.Item.IdentityKey, page.CurrentItem?.IdentityKey", source);
            Assert.Contains("other.Title == card.Title", source[..enter]);
            Assert.Contains("visibleLead == leadIdentity", source[..enter]);
            Assert.Contains("targetIdentity == identity && (!targetVisible || visibleTarget == identity)", source[..enter]);
            var resize = source.IndexOf("if (width != 1280) ResizeProbeClient(width, 800)", enter, StringComparison.Ordinal);
            Assert.True(enter < resize && resize < observe);
            Assert.Contains("detailAtEntry.FromKeyboard(identity, history.AnchorIdentityKey, history.OpenedCard)", source[enter..resize]);
            Assert.Contains("ReadLibraryDetail(detailPage).Matches(identity)", source[resize..observe]);
            Assert.Contains("detailBeforeBack.Matches(identity)", source[observe..back]);
            Assert.Contains("returnedIdentity != identity || focusedIdentity != identity || currentIdentity != identity", source[back..]);
            Assert.Contains("if (!focused || current != index)", source[back..]);
            Assert.Contains("Require(actions.Plays == 0", source[back..]);
        });
        Test("详情首次 Tab 与 Shift+Tab 拒绝 Pointer、错目标、重复、旧事件和跨窗口焦点", () =>
        {
            foreach (var reverse in new[] { false, true })
            {
                var valid = new LibraryDetailFirstTab(reverse);
                Assert.False(valid.Complete(true));
                valid.Press(true, reverse, false, false, false, true);
                Assert.False(valid.Complete(true));
                valid.Move(true, true, true, true);
                Assert.True(valid.Complete(true));
                Assert.False(valid.Complete(false));
                valid.Invalidate();
                Assert.False(valid.Complete(true));
                foreach (var (tab, shift, control, alt, repeated, body) in new[]
                {
                    (false, reverse, false, false, false, true), (true, !reverse, false, false, false, true),
                    (true, reverse, true, false, false, true), (true, reverse, false, true, false, true),
                    (true, reverse, false, false, true, true), (true, reverse, false, false, false, false)
                })
                {
                    var invalid = new LibraryDetailFirstTab(reverse);
                    invalid.Press(tab, shift, control, alt, repeated, body);
                    invalid.Move(true, true, true, true);
                    Assert.False(invalid.Complete(true));
                }
                foreach (var (keyboard, direction, fromBody, target) in new[]
                    { (false, true, true, true), (true, false, true, true), (true, true, false, true), (true, true, true, false) })
                {
                    var invalid = new LibraryDetailFirstTab(reverse);
                    invalid.Press(true, reverse, false, false, false, true);
                    invalid.Move(keyboard, direction, fromBody, target);
                    Assert.False(invalid.Complete(true));
                }
                var early = new LibraryDetailFirstTab(reverse);
                early.Move(true, true, true, true);
                early.Press(true, reverse, false, false, false, true);
                Assert.False(early.Complete(true));
                var doubleKey = new LibraryDetailFirstTab(reverse);
                doubleKey.Press(true, reverse, false, false, false, true);
                doubleKey.Press(true, reverse, false, false, false, true);
                doubleKey.Move(true, true, true, true);
                Assert.False(doubleKey.Complete(true));
                var doubleMove = new LibraryDetailFirstTab(reverse);
                doubleMove.Press(true, reverse, false, false, false, true);
                doubleMove.Move(true, true, true, true);
                doubleMove.Move(true, true, true, true);
                Assert.False(doubleMove.Complete(true));
            }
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
        Test("独立设置窗允许并排和上下布局，拒绝标题侵入、越界和未布局", () =>
        {
            Assert.Contains("侧栏设置项", KeyboardJourneyProbeRules.ManualInstruction("settings-entry-ready"));
            KeyboardJourneyProbeRules.RequireSettingsLayout(32, 32, 40, 40, 760, 32, 704);
            KeyboardJourneyProbeRules.RequireSettingsLayout(32, 32, 48, 152, 760, 32, 592);
            Reject(() => KeyboardJourneyProbeRules.RequireSettingsLayout(0, 32, 40, 40, 760, 32, 704));
            Reject(() => KeyboardJourneyProbeRules.RequireSettingsLayout(32, 0, 40, 40, 760, 32, 704));
            Reject(() => KeyboardJourneyProbeRules.RequireSettingsLayout(32, 32, 22, 40, 760, 32, 704));
            Reject(() => KeyboardJourneyProbeRules.RequireSettingsLayout(32, 32, 40, 24, 760, 32, 704));
            Reject(() => KeyboardJourneyProbeRules.RequireSettingsLayout(32, 32, 40, 40, 760, 0, 704));
            Reject(() => KeyboardJourneyProbeRules.RequireSettingsLayout(32, 32, 40, 40, 760, 32, 730));
            Reject(() => KeyboardJourneyProbeRules.RequireSettingsLayout(32, 32, double.NaN, 40, 760, 32, 704));
        });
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
