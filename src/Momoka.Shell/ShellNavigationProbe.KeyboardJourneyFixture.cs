using System.Net;
using System.Text;
using System.Text.Json;
using Momoka.Emby;

namespace Momoka.Shell;

/// <summary>Only the two anonymous hosts, artificial login and read-only movie catalogue used by the keyboard journey.</summary>
internal sealed class KeyboardJourneyProbeServer
{
    internal const string Address = "https://keyboard-a.invalid";
    internal const string Username = "keyboard-user";
    internal const string Password = "fixture-password";
    internal const string Keyword = "keyboard-query";
    internal const string MovieId = "keyboard-movie";
    internal byte[] Poster { get; set; } = [];
    internal int AuthenticationPosts { get; private set; }
    internal int RejectedWrites { get; private set; }
    internal List<(string Host, string Path, string Method, string? Search)> Requests { get; } = [];

    internal async Task<HttpResponseMessage> ReplyAsync(HttpRequestMessage request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var uri = request.RequestUri ?? throw new InvalidOperationException("键盘夹具缺少URI");
        if (uri.Host is not ("keyboard-a.invalid" or "keyboard-b.invalid"))
            throw new InvalidOperationException("键盘流程禁止真实网络地址");
        var path = uri.AbsolutePath;
        if (request.Method == HttpMethod.Post && path.EndsWith("/Users/AuthenticateByName", StringComparison.Ordinal))
        {
            AuthenticationPosts++;
            using var input = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var root = input.RootElement;
            var user = root.TryGetProperty("UserName", out var emby) ? emby.GetString()
                : root.TryGetProperty("Username", out var jellyfin) ? jellyfin.GetString() : null;
            if (user != Username || !root.TryGetProperty("Pw", out var password) || password.GetString() != Password)
                return new(HttpStatusCode.Unauthorized);
            return Json(new AuthenticationResult { AccessToken = "anonymous-keyboard-token", ServerId = uri.Host, User = User() });
        }
        if (request.Method != HttpMethod.Get)
        {
            RejectedWrites++;
            throw new InvalidOperationException("键盘流程只允许人工登录与只读目录");
        }
        var search = Parameter(uri, "SearchTerm");
        Requests.Add((uri.Host, path, request.Method.Method, search));
        if (path.EndsWith("/System/Info/Public", StringComparison.Ordinal))
            return Json(new PublicSystemInfo { Id = uri.Host, ProductName = "Emby", ServerName = uri.Host, Version = "4.10.1.0" });
        if (path.EndsWith("/Users/Public", StringComparison.Ordinal)) return Json(new[] { User() });
        if (path.EndsWith("/Users/" + Username, StringComparison.Ordinal)) return Json(User());
        if (path.Contains("/Images/", StringComparison.Ordinal))
            return Poster.Length == 0 ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = new ByteArrayContent(Poster) };
        if (path.EndsWith("/Views", StringComparison.Ordinal))
            return Json(new ItemsResult { Items = [new EmbyItem { Id = "keyboard-library", Name = "匿名电影库", Type = EmbyItemType.CollectionFolder, CollectionType = "movies" }], TotalRecordCount = 1 });
        if (path.EndsWith("/Items/" + MovieId, StringComparison.Ordinal)) return Json(Movie());
        if (path.EndsWith("/Items/Latest", StringComparison.Ordinal)) return Json(new[] { Movie() });
        if (path.EndsWith("/Movies/Recommendations", StringComparison.Ordinal)) return Json(Array.Empty<MovieRecommendation>());
        if (path.EndsWith("/Items", StringComparison.Ordinal))
        {
            var found = search is null || search == Keyword && uri.Host == "keyboard-b.invalid";
            return Json(new ItemsResult { Items = found ? [Movie()] : [], TotalRecordCount = found ? 1 : 0 });
        }
        if (path.EndsWith("/Items/Resume", StringComparison.Ordinal) || path.EndsWith("/Similar", StringComparison.Ordinal))
            return Json(new ItemsResult());
        if (path.EndsWith("/Items/Counts", StringComparison.Ordinal)) return Json(new { MovieCount = 1, SeriesCount = 0, EpisodeCount = 0 });
        throw new InvalidOperationException("键盘夹具未安排匿名路由：" + path);
    }

    private static EmbyUser User() => new()
    {
        Id = Username,
        Name = Username,
        HasPassword = true,
        Policy = new EmbyUserPolicy { IsAdministrator = false, EnableContentDeletion = false, EnableContentDownloading = false }
    };
    private static EmbyItem Movie() => new()
    {
        Id = MovieId,
        Name = "匿名键盘电影",
        Type = EmbyItemType.Movie,
        RunTimeTicks = TimeSpan.FromMinutes(90).Ticks,
        Overview = "此条目仅用于原生键盘导航，网络、媒体和写入均由匿名夹具隔离。",
        ImageTags = new() { ["Primary"] = "keyboard" },
        BackdropImageTags = ["keyboard"],
        MediaSources = [new MediaSource { Id = "keyboard-source", Name = "匿名版本", Container = "mkv",
            MediaStreams = [new() { Type = "Video", Index = 0, Codec = "h264", Width = 1920, Height = 1080 },
                new() { Type = "Audio", Index = 1, Codec = "aac", IsDefault = true }] }]
    };
    private static string? Parameter(Uri uri, string name) => uri.Query.TrimStart('?').Split('&').Select(value => value.Split('=', 2))
        .Where(pair => pair.Length == 2 && pair[0] == name).Select(pair => Uri.UnescapeDataString(pair[1])).FirstOrDefault();
    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}

internal sealed record KeyboardManualPromptReading(bool Connected, bool Visible, double Left, double Top, double Width, double Height,
    double RootWidth, double RootHeight, double InstructionWidth, double InstructionHeight, int ZIndex);

/// <summary>诊断只比较控件身份。前台和事件轨迹另记，不能代替既有的移动成功及最终焦点验证。</summary>
internal readonly record struct ShortcutTabObservation(bool StartExpected, bool Moved, bool ImmediateExpected, bool SettledExpected)
{
    internal static ShortcutTabObservation Observe(object start, object expected, object? before, bool moved, object? immediate, object? settled) =>
        new(ReferenceEquals(before, start), moved, ReferenceEquals(immediate, expected), ReferenceEquals(settled, expected));

    public string Outcome => !StartExpected ? "wrong-origin" : !Moved ? "refused"
        : SettledExpected ? ImmediateExpected ? "direct" : "delayed"
        : ImmediateExpected ? "displaced" : "missed";
}

internal sealed class KeyboardSettingsTabSequence
{
    internal int Steps { get; private set; }
    internal bool Complete => Steps == 2;
    internal bool IsExpectedPress(bool tab, bool shift, bool control, bool alt, bool repeated) =>
        tab && !control && !alt && !repeated && (Steps == 0 && !shift || Steps == 1 && shift);

    internal void Observe(bool tab, bool shift, bool control, bool alt, bool repeated, bool wasInSearch, bool nowInSearch)
    {
        if (Steps >= 2) return;
        if (IsExpectedPress(tab, shift, control, alt, repeated))
        {
            if (Steps == 0 && wasInSearch && !nowInSearch || Steps == 1 && !wasInSearch && nowInSearch) Steps++;
            else Steps = 0;
        }
        else if (tab) Steps = 0;
    }
}

/// <summary>只保留当前步骤的确认键。普通文本、修饰键本身和口令均不计入回执。</summary>
internal sealed class KeyboardJourneyPresses(string stage, nint window)
{
    internal int Count { get; private set; }
    internal bool Invalid { get; private set; }
    internal bool Complete => !Invalid && Count == (stage == "settings-ready" ? 2 : 1);

    internal bool Observe(string key, nint source, nint foreground, bool onTarget, bool shift, bool control, bool alt, bool repeated)
    {
        if (key is not ("Enter" or "Tab" or "F4" or "Left")) return false;
        var expected = stage switch
        {
            "address-ready" or "username-ready" or "password-ready" or "account-ready" or "source-ready"
                or "search-entry-ready" or "search-ready" or "result-ready" or "settings-entry-ready" => key == "Enter" && !shift && !alt,
            "settings-ready" => key == "Tab" && shift == (Count == 1) && !alt,
            "settings-close-ready" => key == "F4" && !shift && alt,
            "back-ready" => key == "Left" && !shift && alt,
            _ => false
        };
        Invalid |= Complete || !expected || control || repeated || !onTarget || window == 0 || source != window || foreground != window;
        if (Invalid) return false;
        Count++;
        return true;
    }
}

internal static class KeyboardJourneyProbeRules
{
    internal static void RequireInlineLayout(double titleBottom, double pageTop, double fieldTop, double contentTop,
        double contentHeight, double rootHeight, double fieldHeight)
    {
        if (!(titleBottom >= 47 && titleBottom <= 49 && Math.Abs(pageTop - titleBottom) <= 1
            && fieldTop >= pageTop - 1 && contentTop >= pageTop - 1 && fieldHeight > 0 && contentHeight > 0
            && double.IsFinite(rootHeight) && fieldTop + fieldHeight <= rootHeight + 1
            && contentTop + contentHeight <= rootHeight + 1))
            throw new InvalidOperationException("主窗口标题栏与页内设置重叠、重复留白或越界");
    }

    internal const int ManualStageMilliseconds = 300_000;
    internal const int AutomaticStageMilliseconds = 60_000;

    internal static bool IgnoreRepeatedCancelPress(bool activationKey, bool wasKeyDown) => activationKey && wasKeyDown;

    internal static void RequireVisiblePrompt(KeyboardManualPromptReading reading)
    {
        if (!reading.Connected || !reading.Visible || reading.ZIndex <= 0
            || !double.IsFinite(reading.Left) || !double.IsFinite(reading.Top)
            || !double.IsFinite(reading.Width) || !double.IsFinite(reading.Height)
            || !double.IsFinite(reading.RootWidth) || !double.IsFinite(reading.RootHeight)
            || !double.IsFinite(reading.InstructionWidth) || !double.IsFinite(reading.InstructionHeight)
            || !(reading.Width > 0) || !(reading.Height > 0) || !(reading.InstructionWidth > 0) || !(reading.InstructionHeight > 0)
            || !(reading.RootWidth > 0) || !(reading.RootHeight > 0)
            || reading.Left < -1 || reading.Top < -1 || reading.Left + reading.Width > reading.RootWidth + 1
            || reading.Top + reading.Height > reading.RootHeight + 1)
            throw new InvalidOperationException("手动键盘提示未连接、文字未布局、越出窗口或被兄弟背景层覆盖");
    }

    internal static void RequireSearchEntry(double width, bool buttonReady, bool titleSearchVisible)
    {
        if (!(width > 0 && width < 700) || !buttonReady || titleSearchVisible)
            throw new InvalidOperationException("键盘流程需要可聚焦的窄窗放大镜入口");
    }

    internal static void RequireResumeMode(bool manual, bool resumeFromSearch)
    {
        if (resumeFromSearch && !manual) throw new InvalidOperationException("从搜索继续只供手动匿名验收");
    }

    internal static string ManualInstruction(string stage, bool resumeFromSearch, bool resumeFromResult = false) => resumeFromResult
        ? "登录、来源与搜索上轮已验证，本轮从结果继续；本轮账号与搜索结果为匿名播种。" + ManualInstruction(stage)
        : resumeFromSearch ? "前六步上轮已验证，本轮从搜索继续；本轮账号为匿名播种。" + ManualInstruction(stage)
        : ManualInstruction(stage);

    internal static string ManualInstruction(string stage) => stage switch
    {
        "address-ready" => "第1步：焦点已放到服务器地址。输入 https://keyboard-a.invalid 后按 Enter。",
        "username-ready" => "第2步：焦点已放到用户名。按 Ctrl+A，输入 keyboard-user，再按 Enter。",
        "password-ready" => "第3步：焦点已放到密码。输入 fixture-password 后按 Enter 登录匿名测试账号。",
        "account-ready" => "第4步：焦点已放到右上角账号按钮。按 Enter 打开账号菜单。",
        "source-ready" => "第5步：焦点已放到 keyboard-b.invalid 来源。按 Enter 切换来源。",
        "search-entry-ready" => "第6步：焦点已放到标题栏搜索入口。按 Enter 进入搜索页。",
        "search-ready" => "第7步：焦点已放到搜索框。输入 keyboard-query 后按 Enter 搜索。",
        "result-ready" => "第8步：焦点已放到匿名影片的导航容器。按 Enter 打开详情。",
        "settings-entry-ready" => "第9步：焦点已放到侧栏设置项。按 Enter 打开设置窗口。",
        "settings-ready" => "第10步：焦点已放到设置搜索框。按 Tab，再按 Shift+Tab 返回该框。",
        "settings-close-ready" => "第11步：按 Alt+F4 关闭设置窗口。这里只隐藏测试设置窗口，继续回到详情页。",
        "back-ready" => "第12步：焦点已放到返回按钮。按 Alt+← 返回搜索页。",
        "complete" => "键盘流程已完成。测试已记录输入与返回结果，可回到检查台。",
        "cancelled" => "已取消本次键盘验收。取消不是通过，已保留执行到的步骤。",
        _ => "正在准备匿名键盘验收。每步最多等待5分钟；焦点由测试定位，按屏幕提示操作。"
    };
    internal static bool SourceReady(bool selectedSource, bool homeReady, bool accountMenuOpen, bool accountPopupPresent) =>
        selectedSource && homeReady && !accountMenuOpen && !accountPopupPresent;
    // x:Bind fills PosterCard.Card; ItemsView's outer container does not need a DataContext.
    internal static T? FindResult<T>(IEnumerable<T> containers, Func<T, string?> cardIdentity, string wanted) where T : class =>
        containers.FirstOrDefault(container => cardIdentity(container) == wanted);
    internal static void RequireName(string actual, string expected)
    {
        if (actual != expected) throw new InvalidOperationException("键盘流程自动化名称不匹配实际字段");
    }
    internal static void RequireFocus(string name, string role, bool inTarget)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(role) || !inTarget)
            throw new InvalidOperationException("键盘流程焦点或自动化名称/角色不正确");
    }
    internal static void RequireSettingsLayout(double captionBottom, double pageTop, double searchTop,
        double contentTop, double rootHeight, double searchHeight, double contentHeight)
    {
        if (!(captionBottom >= 31 && captionBottom <= 33 && pageTop >= captionBottom - 1
            && searchTop >= pageTop - 1 && contentTop >= pageTop - 1 && searchHeight > 0 && contentHeight > 0
            && double.IsFinite(rootHeight) && searchTop + searchHeight <= rootHeight + 1
            && contentTop + contentHeight <= rootHeight + 1))
            throw new InvalidOperationException("设置标题栏、搜索框或正文未布局、重叠或越出独立窗口");
    }
    internal static void RequireKeyProgress(int before, int after)
    {
        if (after <= before) throw new InvalidOperationException("阶段完成但没有收到真实XAML键盘事件");
    }
    internal static bool ExpectedResult(int count, string? id, string? host) =>
        count == 1 && id == KeyboardJourneyProbeServer.MovieId && host == "keyboard-b.invalid";

    internal static void RequireFinal(string search, bool expectedSource, int plays, int authentications, int rejectedWrites)
    {
        if (search != KeyboardJourneyProbeServer.Keyword || !expectedSource || plays != 0 || authentications != 1 || rejectedWrites != 0)
            throw new InvalidOperationException("键盘流程返回、身份、登录或零播放/写入回执不一致");
    }
}

/// <summary>标题可能重复，详情请求与异步载入结果都须对应打开卡片的完整来源身份。</summary>
internal readonly record struct LibraryDetailIdentity(string? Requested, string? Loaded)
{
    internal bool Matches(string target) => !string.IsNullOrWhiteSpace(target) && Requested == target && Loaded == target;

    internal bool FromKeyboard(string target, string? anchor, (string Identity, bool Keyboard)? opened) =>
        Matches(target) && anchor == target && opened is { } card && card.Keyboard && card.Identity == target;
}

/// <summary>详情首键必须依次出现一次按键和一次键盘移焦，不能靠结束时的焦点反推输入。</summary>
internal sealed class LibraryDetailFirstTab(bool reverse)
{
    internal int Keys { get; private set; }
    internal int Moves { get; private set; }
    internal bool Current { get; private set; } = true;
    internal bool ValidKey { get; private set; }
    internal bool ValidMove { get; private set; }

    internal void Invalidate() => Current = false;
    internal void Press(bool tab, bool shift, bool control, bool alt, bool repeated, bool fromBody)
    {
        Keys++;
        ValidKey = Current && Keys == 1 && Moves == 0 && tab && shift == reverse && !control && !alt && !repeated && fromBody;
    }
    internal void Move(bool keyboard, bool direction, bool fromBody, bool toExpected)
    {
        Moves++;
        ValidMove = Current && Moves == 1 && ValidKey && keyboard && direction && fromBody && toExpected;
    }
    internal bool Complete(bool focused) => Current && Keys == 1 && Moves == 1 && ValidKey && ValidMove && focused;
}

/// <summary>每步只接受目标控件收到的一对鼠标按放，或焦点在该控件时收到的一次首按。</summary>
internal sealed class FilterInputWitness
{
    private uint? _pointer;
    private bool _invalid;
    internal int Presses { get; private set; }
    internal int Releases { get; private set; }
    internal int Keys { get; private set; }

    internal void Press(uint pointer)
    {
        Presses++;
        _pointer = pointer;
    }

    internal void Release(uint pointer)
    {
        Releases++;
        _invalid |= _pointer != pointer;
    }

    internal void Key(bool onTarget, bool repeated)
    {
        Keys++;
        _invalid |= !onTarget || repeated;
    }

    internal bool Complete(bool keyboard) => !_invalid && (keyboard
        ? Keys == 1 && Presses == 0 && Releases == 0
        : Keys == 0 && Presses == 1 && Releases == 1);
}

/// <summary>检查台不注入输入。标题须有同一指针的按放，遮罩在按下时退出，不虚构松开。</summary>
internal sealed class MoreFormsInputWitness
{
    private static readonly string[] Sequence = ["title", "tab", "reverse", "select", "erase", "undo", "select", "erase", "outside"];
    private uint? _pressed;
    internal int Steps { get; private set; }
    internal string Expected => Steps < Sequence.Length ? Sequence[Steps] : "done";
    internal bool Invalid { get; private set; }
    internal bool Seen { get; private set; }
    internal bool Complete => !Invalid && Expected == "done";
    internal void Reject() => Invalid = true;
    internal void TitlePress(uint pointer, bool valid)
    {
        if (Expected != "title" || _pressed.HasValue || Seen || !valid) Reject();
        _pressed = pointer;
    }
    internal void TitleRelease(uint pointer, bool valid) => Observe("title", valid && _pressed == pointer);
    internal void Backdrop(bool leftMouse, bool outside, bool handled, bool current) =>
        Observe("outside", leftMouse && outside && handled && current);
    internal void Key(string key, bool shift, bool control, bool alt, bool repeated, bool current)
    {
        var action = (key, shift, control) switch
        {
            ("tab", false, false) => "tab",
            ("tab", true, false) => "reverse",
            ("a", false, true) => "select",
            ("back", false, false) => "erase",
            ("z", false, true) => "undo",
            _ => "other"
        };
        Observe(action, !alt && !repeated && current);
    }
    private void Observe(string action, bool valid)
    {
        if (Seen || action != Expected || !valid) Reject();
        Seen = true;
    }
    internal void Confirm(bool result)
    {
        if (Invalid || !Seen || !result) { Reject(); return; }
        Seen = false;
        Steps++;
    }
}

/// <summary>只接收当前一步首按、实际悬停和同一只鼠标的按放，实屏与读回相符才前进。</summary>
internal sealed class SelectionInputWitness(bool keyboardOnly = false)
{
    private static readonly string[] Sequence = ["click", "hover", "escape", "reverse", "tab", "space", "down", "enter"];
    private static readonly string[] Keyboard = ["entry-tab", "entry-space", "escape", "reverse", "tab", "space", "down", "enter"];
    private readonly string[] _steps = keyboardOnly ? Keyboard : Sequence;
    private uint? _pointer;
    internal int Steps { get; private set; }
    internal int Total => _steps.Length;
    internal string Expected => Steps == Total ? "done" : _steps[Steps];
    internal bool Seen { get; private set; }
    internal bool Invalid { get; private set; }
    internal bool Complete => !Invalid && Steps == Total;
    internal void Reject() => Invalid = true;
    internal void Press(uint pointer, bool valid)
    {
        if (Expected != "click" || _pointer.HasValue || !valid) Reject();
        _pointer = pointer;
    }
    internal void Release(uint pointer, bool valid) => Observe("click", valid && _pointer == pointer);
    internal void Hover(bool valid) => Observe("hover", valid);
    internal void Key(string key, bool shift, bool otherModifier, bool repeated, bool valid)
    {
        var reverse = key == "tab" && shift;
        var input = reverse ? "reverse" : key;
        if (Expected is "entry-tab" or "entry-space") input = "entry-" + input;
        Observe(input, !otherModifier && !repeated && (!shift || reverse)
            && (key is "escape" or "tab" or "space" or "down" or "enter") && valid);
    }
    private void Observe(string input, bool valid)
    {
        if (Seen || input != Expected || !valid) Reject();
        Seen = true;
    }
    internal void Confirm(bool valid)
    {
        if (Invalid || !Seen || !valid) { Reject(); return; }
        Steps++;
        Seen = false;
    }
}
