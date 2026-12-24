using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.MoviePilot;
using Momoka.Shell.Localization;
using Windows.Foundation;
using Momoka.Shell.Presentation;
using Momoka.FnNas;
using Momoka.Plex;

namespace Momoka.Shell.Views;

/// <summary>
/// 需求 6：一张卡片能做的事都在这一处 —— 主页上的一张海报、媒体库里的一张、搜索结果里的一张，点开「更多」
/// 看到的是同一张菜单。
/// <para>
/// <b>菜单上有哪几条、每条写什么字，答案在 Core</b>（<see cref="ItemMenu"/>）；这个文件把它变成
/// <c>MenuFlyout</c> 的几行，再把每一行接到一件事上（<see cref="Invoke"/>）。分开是为了覆盖：单元测试只够得到
/// Core，而「一部剧上不该有搜索字幕」「一张媒体库卡片上不该有删除」正是那种写错了屏上也看着正常的判断。
/// </para>
/// <para>
/// 每次打开重新搭一张而不是在 XAML 里摆好：菜单上的字跟着条目走（继续播放还是立即播放、标记为已观看
/// 还是未观看），摆好的那张每次打开也得整条走一遍改字 —— 同样的活儿，只是把条目的状态摊到了两个文件里。
/// </para>
/// <para>
/// 这里直接拿着 <see cref="EmbySession"/> 而不是走一层服务：主页上没有 <see cref="LibraryRequest"/>，而这里
/// 也不需要一个 —— 菜单是打开一个条目，不是列出一批。会碰服务器的那几条在
/// <c>ItemCommands.Server.cs</c>（同一个 partial）。
/// </para>
/// </summary>
internal static partial class ItemCommands
{
    private const string Category = "ui";

    /// <summary>
    /// The handler both grids attach. <c>ContextRequested</c> rather than a right-tap handler because it
    /// is the one event that covers right-click, touch long-press and the keyboard's own menu request;
    /// <see cref="ContextRequestedEventArgs.TryGetPosition"/> returning false is how the keyboard case
    /// announces itself, and a menu placed at a made-up point is a menu that opens away from the card
    /// the focus is on.
    /// </summary>
    public static void Handle(
        EmbySession? session,
        IShellActions? shell,
        object sender,
        ContextRequestedEventArgs args,
        IReadOnlyList<EmbyItem>? siblings = null,
        Action? changed = null,
        Action<CardItem>? removed = null,
        Action<CardItem>? watched = null,
        Style? presenterStyle = null,
        Func<CardItem, Action?>? select = null,
        Action<CardItem>? resumeRemoved = null,
        Func<CardItem, IReadOnlyList<EmbyItem>?>? playFromHere = null,
        IReadOnlyList<CardItem>? visible = null)
    {
        if (session is null || shell is null || sender is not FrameworkElement owner) return;
        if (Card(owner) is not { } card) return;

        Show(session, shell, owner, card, args.TryGetPosition(owner, out var point) ? point : null, siblings, changed, removed, watched, presenterStyle, select,
            resumeRemoved: resumeRemoved, playFromHere: playFromHere, visible: visible);

        // Handled, or the request keeps bubbling and the page behind opens its own menu over ours.
        args.Handled = true;
    }

    /// <summary>
    /// 需求 6：the same three commands from the card's own hover buttons. Two of them are the menu's
    /// entries with the menu skipped; 更多 <em>is</em> the menu, anchored to the button rather than to
    /// the card so it does not open a poster's height away from what was pressed. The episode list's
    /// rows raise the same event, with the play button they carry where a poster has it.
    /// </summary>
    public static void Handle(
        EmbySession? session,
        IShellActions? shell,
        object? sender,
        CardActionEventArgs args,
        IReadOnlyList<EmbyItem>? siblings = null,
        Action? changed = null,
        Action<CardItem>? removed = null,
        Action<CardItem>? watched = null,
        Style? presenterStyle = null,
        Func<CardItem, Action?>? select = null,
        Action<CardItem>? resumeRemoved = null,
        Func<CardItem, IReadOnlyList<EmbyItem>?>? playFromHere = null,
        IReadOnlyList<CardItem>? visible = null)
    {
        if (session is null || shell is null) return;

        var card = sender switch
        {
            PosterCard { Card: { } poster } => poster,
            EpisodeRow { Card: { } row } => row,
            _ => null
        };
        if (card is null || !card.IsCurrent) return;

        switch (args.Action)
        {
            case CardAction.Details:
                shell.OpenItem(card.Item);
                break;
            case CardAction.Play:
                _ = shell.PlayAsync(card.Item, episodes: siblings);
                break;
            case CardAction.Watched:
                ToggleWatched(session, shell, card, watched, args.Confirmed);
                break;
            case CardAction.Favorite:
                ToggleFavorite(session, shell, card, args.Confirmed);
                break;
            default:
                Show(session, shell, args.Anchor, card, position: null, siblings, changed, removed, watched, presenterStyle, select,
                    resumeRemoved: resumeRemoved, playFromHere: playFromHere, visible: visible);
                break;
        }
    }

    /// <summary>Pops the menu up over <paramref name="owner"/>.</summary>
    /// <param name="position">
    /// Where the gesture happened, in <paramref name="owner"/>'s coordinates, or null for a keyboard
    /// request. Null is not a missing value to work around: it means 「no pointer was involved」.
    /// </param>
    /// <param name="siblings">
    /// The episodes already on screen beside this one, so 选集 and 上一集/下一集 work off the grid the
    /// user is looking at instead of a fresh request. Null when the neighbours are not episodes.
    /// </param>
    /// <param name="changed">
    /// Run after a change this menu could not apply to the card on the spot — a metadata save, a
    /// 从继续观看中移除, a new cover. Every one of those can move the title, the artwork or
    /// whether the item belongs in this row at all, and no amount of patching one card covers that.
    /// User-state changes do not use it: they patch the card.
    /// </param>
    /// <param name="removed">删除成功后原地移除卡片；未提供时沿用 changed 刷新。</param>
    /// <param name="resumeRemoved">只核对当前来源的续播记录，不走媒体删除或整页刷新。</param>
    /// <param name="watched">
    /// 标记已看成功之后喊一声（用户令 2026-10-15「主页的继续观看标记已看之后要自动切换为下一集，如果没有下一集
    /// 或者是电影标记已看后要移出继续观看」）。和 <paramref name="changed"/> 分开是因为这一件事「补一张卡」就够：
    /// 继续观看那一排那一格的去处由 <see cref="Momoka.Emby.ResumeRow"/> 说了算，而重读整排既换不来下一集
    /// （服务器那条 Resume 接口只认播放进度）、又要重建一页海报。
    /// <para>
    /// 只有主页那一排和它点进去的那一页递它 —— 别的排上的卡标记已看只是它自己那个对勾的事，条目还在那一排里。
    /// </para>
    /// </param>
    /// <param name="restart">
    /// 「从头开始」那一行，只由详情页递进来（2026-11-14 用户令：把它从操作键里折进「更多」）。它和菜单上
    /// 别的行不同 —— 起点、媒体源、音轨和字幕都取详情页当前的选择，所以动作由那一页的视图模型给，
    /// 这里只负责在「继续播放」旁边摆一行；null 是「这颗条目没有断点」，菜单和从前一模一样。
    /// </param>
    /// <param name="trailer">
    /// 「预告片」那一行，同样只由详情页递进来（2026-11-19 用户令：把沉浸模式里的预告片按钮收进「更多」）。
    /// 它要连服务器读这一条目的本地预告，选完还要按预告自己的身份起播，这些只有详情页知道 —— 这里只摆一行
    /// 并把按下的那颗「更多」交给它当锚点；null 是这一页此刻没有预告入口（没有资源、或商店模式），
    /// 菜单里就不出现这一行。
    /// </param>
    /// <returns>
    /// 刚弹出来的那张菜单。调用方多数用不上（菜单自己管开合），详情页留一份是为了自检能读回它排了哪几行 ——
    /// 那些行是现搭的，抓不到实例就只能去浮层模板里翻。
    /// </returns>
    public static MenuFlyout Show(
        EmbySession session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        Point? position,
        IReadOnlyList<EmbyItem>? siblings = null,
        Action? changed = null,
        Action<CardItem>? removed = null,
        Action<CardItem>? watched = null,
        Style? presenterStyle = null,
        Func<CardItem, Action?>? select = null,
        bool self = false,
        Action? restart = null,
        Action? trailer = null,
        Action<CardItem>? resumeRemoved = null,
        Func<CardItem, IReadOnlyList<EmbyItem>?>? playFromHere = null,
        IReadOnlyList<CardItem>? visible = null)
    {
        var invalidated = 0;
        bool CanContinue() => Volatile.Read(ref invalidated) == 0;
        void InvokeCurrent(ItemCommand command)
        {
            if (CanContinue()) Invoke(command, shell, owner, card, siblings, changed, removed, watched, playFromHere, visible);
        }
        // 匿名本地服务或缓存可能在菜单关完之前返回。先发命令，仅让局部核对等本菜单归还焦点。
        var closed = false;
        CardItem? pendingResume = null;
        void ResumeChanged(CardItem item)
        {
            if (closed) resumeRemoved?.Invoke(item);
            else pendingResume = item;
        }
        Action<CardItem>? refreshResume = resumeRemoved is null ? null : ResumeChanged;
        var menu = Build(session, shell, owner, card, siblings, changed, removed, watched, CanContinue, select, self, restart, trailer, refreshResume, playFromHere, visible);
        if (presenterStyle is not null) menu.MenuFlyoutPresenterStyle = presenterStyle;
        menu.Closed += (_, _) =>
        {
            Interlocked.Exchange(ref invalidated, 1);
            closed = true;
            if (pendingResume is not { } item) return;
            pendingResume = null;
            resumeRemoved?.Invoke(item);
        };

        // 季、集的 Genres 常留在所属剧集上，菜单打开后只补查这一份元数据。
        // 不把父级类型塞回 EmbyItem，且关菜单、换账号或断线后不再插入迟到的行。
        // 开机后 MoviePilot 晚连上时，「搜索不同版本」和「重新整理」是 AvailabilityChanged 补出来的 —— 这段
        // 补查也要一起补跑，否则「AniBT 识别」仍要关掉菜单再开一次才出现。
        // async void 是这里的既有形状：它靠调用方的同步上下文登记一桩在途操作，测试夹具据此等它跑完。
        CancellationTokenSource? genreLifetime = null;
        async void ResolveGenre()
        {
            if (genreLifetime is not null || !shell.MoviePilotEnabled || !shell.AniBtEnabled || card.Scope is not { IsAvailable: true } scope ||
                !Momoka.AniBt.AniBtEligibility.Supports(card.Item) || Momoka.AniBt.AniBtEligibility.HasGenre(card.Item)) return;
            var lifetime = genreLifetime = new CancellationTokenSource();
            var original = card.Item;
            try
            {
                if (!CanContinue()) return;
                var eligible = await scope.ExecuteAsync((client, token) =>
                    Momoka.AniBt.AniBtEligibility.ResolveAsync(client, original, token), lifetime.Token);
                if (!CanContinue() || !eligible || lifetime.IsCancellationRequested || !scope.IsAvailable || !card.IsCurrent || card.Item.IdentityKey != original.IdentityKey || !shell.MoviePilotEnabled || !shell.AniBtEnabled) return;
                var plan = ItemMenu.For(original, scope.Connection.Capabilities, moviePilotEnabled: true, animeGenre: true,
                    aniBtScrapeAvailable: scope.IsCurrent,
                    moviePilotManagementAvailable: shell.MoviePilotMediaManagementEnabled,
                    moviePilotSmartAvailable: shell.MoviePilotSmartReorganizeEnabled,
                    permissions: shell.MenuPermissionsFor(scope), aniBtEnabled: shell.AniBtEnabled,
                    allowResumeRemoval: card.AllowResumeRemoval, collectionMembership: card.CollectionMembership,
                    listContext: playFromHere?.Invoke(card) is { Count: > 0 },
                    canQueue: card.IsCurrent && shell.CanQueueVideo(card.Item),
                    serverVersion: scope.Connection.ServerVersion,
                    plexMenu: shell.PlexMenuFor(scope));
                var versions = menu.Items.OfType<MenuFlyoutItem>().FirstOrDefault(row => row.Tag is ItemCommand.MoviePilotVersions);
                if (versions is not null)
                    menu.Items[menu.Items.IndexOf(versions)] =
                        BuildEntry(plan.Single(row => row.Command == ItemCommand.MoviePilotVersions), InvokeCurrent);

                // 「AniBT 识别」住在「重新整理」子菜单里：迟到的这条按 Core 排好的整组重建，不在顶层另插一行。
                var reorganize = menu.Items.OfType<MenuFlyoutSubItem>()
                    .FirstOrDefault(row => row.Tag is ItemCommand.MoviePilotReorganizeMenu);
                var reorganizePlan = plan.FirstOrDefault(row => row.Command == ItemCommand.MoviePilotReorganizeMenu);
                if (scope.IsCurrent && reorganize is not null && reorganizePlan.Command is not null
                    && !reorganize.Items.OfType<MenuFlyoutItem>().Any(row => row.Tag is ItemCommand.AniBtScrape))
                    menu.Items[menu.Items.IndexOf(reorganize)] = BuildEntry(reorganizePlan, InvokeCurrent);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { Log.Info("anibt", $"无法核对动画类型：{Failure.Describe(error)}"); }
        }
        menu.Closed += (_, _) => { genreLifetime?.Cancel(); genreLifetime?.Dispose(); };
        menu.Opened += (_, _) => ResolveGenre();

        // MoviePilot 的可用性和媒体管理能力是两趟异步探测，开机后要几秒才回来，「更多」很可能在那之前就打开了。
        // 能力增加时原地重排、把迟到的行补上；只有 MP 入口要失去（掉线、失权）才收起整张菜单 —— 那几行点下去
        // 只会失败。按 MP 那几行比较而不是按能力布尔值：一张本来就没有 MP 行的菜单（比如演员卡）不该因此被收掉，
        // 服务器权限探测迟到而收起的那几条也不该连累整张菜单。
        void AvailabilityChanged(object? sender, EventArgs args)
        {
            var rows = Rows(shell, owner, card, siblings, changed, removed, watched, CanContinue, select, self, restart, trailer, refreshResume, playFromHere, visible);
            var before = MoviePilotCommands(menu.Items);
            var after = MoviePilotCommands(rows);
            if (before.SetEquals(after)) return;
            if (!before.IsSubsetOf(after))
            {
                Interlocked.Exchange(ref invalidated, 1);
                menu.Hide();
                return;
            }
            Apply(menu, rows);
            ResolveGenre();
        }
        menu.Opened += (_, _) =>
        {
            shell.MoviePilotAvailabilityChanged += AvailabilityChanged;
            AvailabilityChanged(null, EventArgs.Empty);
        };
        menu.Closed += (_, _) => shell.MoviePilotAvailabilityChanged -= AvailabilityChanged;
        void PermissionsChanged(object? sender, EmbySessionScope source)
        {
            if (source.Key != card.Scope?.Key) return;
            owner.DispatcherQueue.TryEnqueue(() =>
            {
                if (CanContinue()) Apply(menu, Rows(shell, owner, card, siblings, changed, removed, watched, CanContinue, select, self, restart, trailer, refreshResume, playFromHere, visible));
            });
        }
        menu.Opened += (_, _) => session.PermissionsChanged += PermissionsChanged;
        menu.Closed += (_, _) => session.PermissionsChanged -= PermissionsChanged;
        void QueueChanged(object? sender, EventArgs args) => owner.DispatcherQueue.TryEnqueue(() =>
        {
            if (CanContinue()) Apply(menu, Rows(shell, owner, card, siblings, changed, removed, watched, CanContinue, select, self, restart, trailer, refreshResume, playFromHere, visible));
        });
        menu.Opened += (_, _) => shell.VideoQueueChanged += QueueChanged;
        menu.Closed += (_, _) => shell.VideoQueueChanged -= QueueChanged;

        // AniBT identification still belongs to the default management source, unlike independent searches.
        // Keep an open menu from advertising a now-inapplicable action; reopening recomputes the rows.
        if (shell.MoviePilotEnabled && shell.AniBtEnabled && card.Scope is { IsAvailable: true } menuScope
            && Momoka.AniBt.AniBtEligibility.Supports(card.Item)
            && ItemMenu.Supports(ItemCommand.AniBtScrape, menuScope.Connection.Capabilities))
        {
            var currentAtBuild = menuScope.IsCurrent;
            var open = false;
            void SourcesChanged(object? sender, EventArgs args)
            {
                // Latch ownership loss at the notification, not after a queued A -> B -> A round trip.
                if (!menuScope.IsAvailable || menuScope.IsCurrent != currentAtBuild)
                    Interlocked.Exchange(ref invalidated, 1);
                owner.DispatcherQueue.TryEnqueue(() =>
                {
                    if (open && !CanContinue()) menu.Hide();
                });
            }
            menu.Opened += (_, _) =>
            {
                // An earlier Opened handler may already have closed this one-use menu on disconnect.
                if (!CanContinue()) return;
                open = true;
                session.SourcesChanged += SourcesChanged;
                SourcesChanged(null, EventArgs.Empty);
            };
            menu.Closed += (_, _) =>
            {
                open = false;
                session.SourcesChanged -= SourcesChanged;
            };
        }

        if (position is { } point) menu.ShowAt(owner, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(owner);
        return menu;
    }

    /// <summary>
    /// 把 <see cref="ItemMenu.For"/> 排好的那几行搭成一张真菜单。
    /// <para>
    /// 单独一支而不是并进 <see cref="Show"/>，是为了自检够得着：搭出来的行数、每行的字、每行带的那条命令
    /// （放在 <c>Tag</c> 上）都能读回来对账，而不用真把一张浮层弹到屏幕上 —— 弹出来会挡住自检接着要走的几步。
    /// 「代码搭的东西搭空了，屏上看着像一行普通的字」这种事这个项目撞过（详情页那一行类型）。
    /// </para>
    /// </summary>
    internal static MenuFlyout Build(
        EmbySession session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        IReadOnlyList<EmbyItem>? siblings = null,
        Action? changed = null,
        Action<CardItem>? removed = null,
        Action<CardItem>? watched = null,
        Func<bool>? canContinue = null,
        Func<CardItem, Action?>? select = null,
        bool self = false,
        Action? restart = null,
        Action? trailer = null,
        Action<CardItem>? resumeRemoved = null,
        Func<CardItem, IReadOnlyList<EmbyItem>?>? playFromHere = null,
        IReadOnlyList<CardItem>? visible = null)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        Apply(menu, Rows(shell, owner, card, siblings, changed, removed, watched, canContinue, select, self, restart, trailer, resumeRemoved, playFromHere, visible));
        return menu;
    }

    /// <summary>
    /// 照当前的 MoviePilot 可用性和账号能力排出菜单的几行。单独一支是为了让打开菜单和「能力迟到」两条路
    /// 用同一份排版：那条路只换行、不换规矩。
    /// </summary>
    private static List<MenuFlyoutItemBase> Rows(
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        IReadOnlyList<EmbyItem>? siblings,
        Action? changed,
        Action<CardItem>? removed,
        Action<CardItem>? watched,
        Func<bool>? canContinue,
        Func<CardItem, Action?>? select,
        bool self = false,
        Action? restart = null,
        Action? trailer = null,
        Action<CardItem>? resumeRemoved = null,
        Func<CardItem, IReadOnlyList<EmbyItem>?>? playFromHere = null,
        IReadOnlyList<CardItem>? visible = null)
    {
        var rows = new List<MenuFlyoutItemBase>(16);
        var permissions = card.Scope is { } scope ? shell.MenuPermissionsFor(scope) : default;
        var fromHere = playFromHere?.Invoke(card);
        var plexMenu = card.Scope is { } plexScope ? shell.PlexMenuFor(plexScope) : null;
        var capabilities = card.Scope?.Connection.Capabilities ?? ServerCapabilitiesProfile.Default;
        // Emby 网页端（baseitemcontroller.getCommands）与 Jellyfin 网页端（itemContextMenu.js getCommands）都把
        // 「多选」摆在播放组之后、合集／播放列表／下载之前（网页端放在播放组后的第一条，Momoka 统一菜单在这一段
        // 还有「标为已播放／收藏」的用户状态行，沿用与 Emby 相同的落点：用户状态段之后、组织段之前），各自独占一段；
        // 飞牛与 Plex 维持既有「插最顶」，不在本次对齐范围内。
        var positionedMenu = !capabilities.UsesNativeLayout && !capabilities.UsesSectionCatalog;
        MenuFlyoutItem? selection = null;

        if (select?.Invoke(card) is not null)
        {
            selection = new MenuFlyoutItem { Text = "多选", Icon = new FontIcon { Glyph = "\uE762" } };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(selection, "LibrarySelectItem");
            selection.Click += (_, _) =>
            {
                if (canContinue?.Invoke() != false) select?.Invoke(card)?.Invoke();
            };
            if (!positionedMenu)
            {
                rows.Add(selection);
                rows.Add(new MenuFlyoutSeparator());
                selection = null;
            }
        }

        foreach (var row in ItemMenu.For(card.Item, capabilities,
            moviePilotEnabled: shell.MoviePilotEnabled, aniBtScrapeAvailable: card.Scope?.IsCurrent == true,
            moviePilotManagementAvailable: shell.MoviePilotMediaManagementEnabled,
            moviePilotSmartAvailable: shell.MoviePilotSmartReorganizeEnabled,
            permissions: permissions, aniBtEnabled: shell.AniBtEnabled, allowResumeRemoval: card.AllowResumeRemoval,
            collectionMembership: card.CollectionMembership, self: self,
            listContext: fromHere is { Count: > 0 }, canQueue: card.IsCurrent && shell.CanQueueVideo(card.Item),
            serverVersion: card.Scope?.Connection.ServerVersion, plexMenu: plexMenu))
        {
            if (row.Command == ItemCommand.RemoveFromLibrary && !shell.FnNasRemovalAvailable) continue;
            // 详情页「更多」自己递了带着当前媒体源/音轨/字幕的「从头开始」行时，不再重复摆 Core 的通用「从头播放」。
            if (row.Command == ItemCommand.PlayFromBeginning && restart is not null) continue;
            if (row.Command is not { } command)
            {
                rows.Add(new MenuFlyoutSeparator());
                continue;
            }

            rows.Add(BuildEntry(row, selected =>
            {
                if (canContinue?.Invoke() == false) return;
                Action? refresh = resumeRemoved is not null && selected is (ItemCommand.HideFromResume or ItemCommand.RemoveContinueWatching)
                    ? () => resumeRemoved(card) : changed;
                Invoke(selected, shell, owner, card, siblings, refresh, removed, watched, playFromHere, visible);
            }));
        }

        if (selection is not null) InsertMenuSelect(rows, selection);

        // 详情页的「从头开始」：紧跟在「继续播放」那一行后面（那是它从前站的位置 —— 播放键旁边），
        // 不在 Core 的 ItemMenu 里排，因为它带着那一页当前选中的媒体源、音轨和字幕，只有那一页自己知道。
        // 不带 Tag：它不是一条 ItemCommand，也不该被那些按命令对账的路径（MoviePilot 补行、队列变化）当成
        // 菜单自己排出来的行。
        // 「预告片」也是同一支规矩（2026-11-19 用户令「把沉浸模式中的预告片按钮收进更多按钮中」）：它要连
        // 服务器读这一条目的预告，选完按预告自己的身份起播，只有详情页办得到；挨着「从头开始」摆，
        // 因为这两行都是「这一部片子还能怎么看」。两颗都不带 Tag。
        if (restart is not null || trailer is not null)
        {
            var play = rows.FindIndex(row => row is MenuFlyoutItem { Tag: ItemCommand.Play });
            var insert = play < 0 ? 0 : play + 1;

            if (restart is not null)
            {
                var entry = new MenuFlyoutItem
                {
                    Text = "从头开始",
                    Icon = new FontIcon { Glyph = "\uE892" }
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(entry, "DetailRestartMenuItem");
                entry.Click += (_, _) =>
                {
                    if (canContinue?.Invoke() != false) restart();
                };
                rows.Insert(insert++, entry);
            }

            if (trailer is not null)
            {
                var entry = new MenuFlyoutItem
                {
                    Text = "预告片",
                    Icon = new FontIcon { Glyph = "\uE786" }
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(entry, "DetailTrailerMenuItem");
                entry.Click += (_, _) =>
                {
                    if (canContinue?.Invoke() != false) trailer();
                };
                rows.Insert(insert, entry);
            }
        }

        AddQueueRows(rows, shell, card, canContinue);
        return rows;
    }

    /// <summary>
    /// 把新排的几行换进一张可能正开着的菜单。逐位替换而不是先清空再填：浮层开着时中间那一瞬的空表会让
    /// 它收起/闪一下，而这里要的正是「一直在，只是多了几行」。
    /// </summary>
    private static void Apply(MenuFlyout menu, IReadOnlyList<MenuFlyoutItemBase> rows)
    {
        var shared = Math.Min(menu.Items.Count, rows.Count);
        for (var index = 0; index < shared; index++) menu.Items[index] = rows[index];
        while (menu.Items.Count > rows.Count) menu.Items.RemoveAt(menu.Items.Count - 1);
        for (var index = menu.Items.Count; index < rows.Count; index++) menu.Items.Add(rows[index]);
    }

    /// <summary>用户状态段的命令：Emby／Jellyfin 的「多选」都紧跟在它们之后（网页端 favorite → markplayed → multiselect）。</summary>
    private static readonly HashSet<ItemCommand> SelectAfterUserState =
    [
        ItemCommand.MarkPlayed, ItemCommand.MarkUnplayed, ItemCommand.Favorite, ItemCommand.Unfavorite,
        ItemCommand.HideFromResume, ItemCommand.RemoveContinueWatching
    ];

    /// <summary>组织段的命令：条目没有用户状态行时，「多选」退到它们之前。</summary>
    private static readonly HashSet<ItemCommand> SelectBeforeOrganising =
    [
        ItemCommand.RemoveFromCollection, ItemCommand.AddToCollection, ItemCommand.AddToPlaylist, ItemCommand.Download,
        ItemCommand.DownloadAll
    ];

    /// <summary>播放组与遗漏项：连组织段也没有时，「多选」接在它们之后。</summary>
    private static readonly HashSet<ItemCommand> SelectAfterOpening =
    [
        ItemCommand.Play, ItemCommand.Details, ItemCommand.Open, ItemCommand.PlayFromBeginning, ItemCommand.PlayAllFromHere,
        ItemCommand.PlayNext, ItemCommand.AppendToQueue, ItemCommand.Shuffle, ItemCommand.ViewMissingEpisodes,
        ItemCommand.ViewMissingItems
    ];

    /// <summary>
    /// 把「多选」摆进 Emby／Jellyfin 菜单。网页端 getCommands 里它排在播放组之后、合集／播放列表／下载之前
    /// （Jellyfin 10.10.7 与 12.4 同一位置）；Momoka 的 Core 行里没有这条命令（它不是协议动作，只是进入多选
    /// 状态的壳层入口），由这里按用户状态段定位，不再像从前那样一律插最顶。飞牛与 Plex 不走这里。
    /// </summary>
    private static void InsertMenuSelect(List<MenuFlyoutItemBase> rows, MenuFlyoutItem selection)
    {
        var userState = LastCommandIndex(rows, SelectAfterUserState);
        if (userState >= 0)
        {
            InsertOwnSectionAfter(rows, userState, selection);
            return;
        }

        var organising = rows.FindIndex(row => row is MenuFlyoutItem { Tag: ItemCommand command } && SelectBeforeOrganising.Contains(command));
        if (organising >= 0)
        {
            if (organising > 0 && rows[organising - 1] is MenuFlyoutSeparator)
            {
                rows.Insert(organising, selection);
                rows.Insert(organising + 1, new MenuFlyoutSeparator());
            }
            else
            {
                rows.Insert(organising, new MenuFlyoutSeparator());
                rows.Insert(organising + 1, selection);
                rows.Insert(organising + 2, new MenuFlyoutSeparator());
            }
            return;
        }

        var opening = LastCommandIndex(rows, SelectAfterOpening);
        if (opening >= 0)
        {
            InsertOwnSectionAfter(rows, opening, selection);
            return;
        }

        rows.Insert(0, selection);
        rows.Insert(1, new MenuFlyoutSeparator());
    }

    private static int LastCommandIndex(List<MenuFlyoutItemBase> rows, HashSet<ItemCommand> commands)
    {
        for (var index = rows.Count - 1; index >= 0; index--)
            if (rows[index] is MenuFlyoutItem { Tag: ItemCommand command } && commands.Contains(command)) return index;
        return -1;
    }

    /// <summary>把多选插成独立一段：前后各一条分隔线，和网页端 multiselect 自带 dividerAfter 一致。</summary>
    private static void InsertOwnSectionAfter(List<MenuFlyoutItemBase> rows, int anchor, MenuFlyoutItem selection)
    {
        var next = anchor + 1;
        if (next < rows.Count && rows[next] is MenuFlyoutSeparator)
        {
            rows.Insert(next + 1, selection);
            rows.Insert(next + 2, new MenuFlyoutSeparator());
        }
        else
        {
            rows.Insert(next, new MenuFlyoutSeparator());
            rows.Insert(next + 1, selection);
        }
    }

    /// <summary>
    /// 菜单上属于 MoviePilot 的那几条命令（含「重新整理」里的 AniBT 识别）。只比这一组：别的行不跟
    /// MoviePilot 的可用性走。
    /// </summary>
    private static HashSet<ItemCommand> MoviePilotCommands(IEnumerable<MenuFlyoutItemBase> items)
    {
        var commands = new HashSet<ItemCommand>();
        foreach (var item in items)
        {
            if (item.Tag is ItemCommand command && IsMoviePilotRow(command)) commands.Add(command);
            if (item is not MenuFlyoutSubItem submenu) continue;
            foreach (var child in submenu.Items)
                if (child.Tag is ItemCommand childCommand && IsMoviePilotRow(childCommand)) commands.Add(childCommand);
        }
        return commands;
    }

    private static bool IsMoviePilotRow(ItemCommand command) =>
        ItemMenu.IsMoviePilot(command) || command is ItemCommand.AniBtScrape or ItemCommand.AniBtVersions;

    private static MenuFlyoutItemBase BuildEntry(ItemMenuEntry row, Action<ItemCommand> invoke)
    {
        if (row.Children is not { } children)
            return Entry(row.Label, row.Command!.Value, () => invoke(row.Command.Value));
        var submenu = new MenuFlyoutSubItem { Text = row.Label, Tag = row.Command, Icon = new FontIcon { Glyph = Glyph.Of(row.Command!.Value) } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(submenu, row.Command switch
        {
            ItemCommand.MoviePilotMediaManagement => "MoviePilotMediaManagement",
            ItemCommand.MoviePilotReorganizeMenu => "MoviePilotReorganizeMenu",
            _ => "SearchVersionSources"
        });
        foreach (var child in children) submenu.Items.Add(BuildEntry(child, invoke));
        return submenu;
    }

    /// <summary>
    /// 按一条命令做事，但不弹那张菜单。给 <c>--show-cover</c> 用。
    /// <para>
    /// <see cref="Show"/> 只把菜单摆出来，按下去的动作在 <see cref="Invoke"/> 里 —— 那一头是私有的，
    /// 因为「谁能按这条命令」该由菜单说了算。这一支是给工具的那扇门：走的是同一个 <see cref="Invoke"/>，
    /// 所以拍到的和用户按下去的是同一件事，只是省掉了那颗指针。
    /// </para>
    /// </summary>
    internal static void Run(
        ItemCommand command,
        EmbySession session,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        IReadOnlyList<EmbyItem>? siblings = null,
        Action? changed = null,
        Action<CardItem>? removed = null,
        Action<CardItem>? watched = null) =>
        Invoke(command, shell, owner, card, siblings, changed, removed, watched, playFromHere: null, visible: null);

    /// <summary>
    /// 按下一行之后做什么。一处 switch 而不是把动作塞进 <see cref="ItemMenu"/>：那一头是「有哪几条」，这一头
    /// 才有服务器、外壳和对话框。每一条命令在这里都必须有着落 —— 漏一条的下场是点下去什么都不发生。
    /// </summary>
    private static void Invoke(
        ItemCommand command,
        IShellActions shell,
        FrameworkElement owner,
        CardItem card,
        IReadOnlyList<EmbyItem>? siblings,
        Action? changed,
        Action<CardItem>? removed,
        Action<CardItem>? watched,
        Func<CardItem, IReadOnlyList<EmbyItem>?>? playFromHere = null,
        IReadOnlyList<CardItem>? visible = null)
    {
        if (card.Scope is not { IsAvailable: true } scope) return;
        if (!ItemMenu.Allows(command, shell.MenuPermissionsFor(scope), scope.Connection.Capabilities, card.Item,
                plexMenu: shell.PlexMenuFor(scope))) return;
        if (!ItemMenu.Supports(command, scope.Connection.Capabilities)) return;
        if ((ItemMenu.IsMoviePilot(command) || command is ItemCommand.AniBtScrape or ItemCommand.AniBtVersions) && !shell.MoviePilotEnabled) return;
        if (command is (ItemCommand.AniBtScrape or ItemCommand.AniBtVersions) && !shell.AniBtEnabled) return;
        if (command is ItemCommand.MoviePilotDeleteRecord or ItemCommand.MoviePilotDeleteSource or ItemCommand.MoviePilotDeleteDestination
            or ItemCommand.MoviePilotDeleteAll or ItemCommand.MoviePilotSmartReorganize && !shell.MoviePilotMediaManagementEnabled) return;
        if (command == ItemCommand.MoviePilotSmartReorganize && !shell.MoviePilotSmartReorganizeEnabled) return;
        var item = card.Item;
        if (scope.Connection.IsPlex && PlexInvoke(command, shell, owner, card, scope, changed, watched)) return;

        switch (command)
        {
            // 媒体库卡片上的播放要先把这个库展开成一列视频；Jellyfin 的剧/季/合集/播放列表卡同理
            // （网页端卡片的「播放」是整张卡展开成队列）；其余可播条目的播放仍交给播放器自己。
            case ItemCommand.Play when item.Type == EmbyItemType.CollectionFolder
                || scope.Connection.ServerKind == MediaServerKind.Jellyfin && !item.IsPlayable:
                _ = PlayLibraryAsync(scope, shell, card, shuffle: false);
                break;

            case ItemCommand.Shuffle:
                _ = PlayLibraryAsync(scope, shell, card, shuffle: true);
                break;

            case ItemCommand.Play:
                _ = shell.PlayAsync(item, episodes: siblings);
                break;

            // 「从这里开始播放」：Jellyfin 从点击卡向后展开当前可见卡片成队列（见 ItemCommands.Jellyfin.cs）；
            // Emby 用页面递进来的同页条目清单（见 ItemCommands.Emby.cs）。两边由 Supports 分派，互不越界。
            case ItemCommand.PlayAllFromHere:
                if (scope.Connection.ServerKind == MediaServerKind.Jellyfin)
                    _ = PlayAllFromHereAsync(scope, shell, card, visible);
                else
                    _ = PlayFromHereAsync(scope, shell, card, playFromHere?.Invoke(card));
                break;

            // Jellyfin 网页端「全部下载」：剧/季（10.10.x 起）与合集（12.x 起）整容器逐项下载。
            case ItemCommand.DownloadAll:
                _ = DownloadAllAsync(scope, shell, card);
                break;

            // Jellyfin 网页端「媒体信息」：按 id 重拉完整条目，弹只读明细（见 JellyfinMediaInfoDialog）。
            case ItemCommand.MoreMediaInfo:
                _ = JellyfinMediaInfoAsync(scope, shell, owner, card);
                break;

            // 打开 rather than two entries for a series or a box set: for one this is the detail page and
            // for the other another grid, and which of the two it is is not a decision to put in front of
            // the user.
            case ItemCommand.Details:
            case ItemCommand.Open:
                shell.OpenItem(item);
                break;

            // 菜单上这两条是指定方向的（两条会同时出现，见 ItemMenu.UserState），所以不能走那个读当前状态再
            // 翻面的 ToggleWatched —— 那是悬浮层上那颗按钮的活儿。
            case ItemCommand.MarkPlayed:
            case ItemCommand.MarkUnplayed:
                SetWatched(scope, shell, card, played: command == ItemCommand.MarkPlayed, watched);
                break;

            case ItemCommand.Favorite:
            case ItemCommand.Unfavorite:
                SetFavorite(scope, shell, card, favourite: command == ItemCommand.Favorite);
                break;

            case ItemCommand.HideFromResume:
                HideFromResume(scope, shell, card, changed);
                break;

            case ItemCommand.RemoveContinueWatching:
                _ = FnNasRemoveContinueAsync(scope, shell, owner, card, changed);
                break;

            case ItemCommand.RestartPlay:
                _ = FnNasRestartAsync(scope, shell, card);
                break;

            case ItemCommand.AddToCollection:
                _ = CollectAsync(scope, shell, owner, card);
                break;

            case ItemCommand.AddToPlaylist:
                _ = AddPlaylistAsync(scope, shell, owner, card);
                break;

            case ItemCommand.RemoveFromCollection:
                _ = RemoveCollectionMemberAsync(scope, shell, card, changed);
                break;

            case ItemCommand.Download:
                _ = DownloadAsync(scope, shell, card);
                break;

            case ItemCommand.EditMetadata:
                _ = EditAsync(scope, shell, owner, card, changed);
                break;

            case ItemCommand.ChangeCover:
                _ = CoverAsync(scope, shell, owner, card, changed);
                break;

            case ItemCommand.Subtitles:
                _ = SubtitlesAsync(scope, shell, owner, card, changed);
                break;

            case ItemCommand.Identify:
                _ = IdentifyAsync(scope, shell, owner, card, changed);
                break;

            // 「更多」菜单里的「移除识别…」：和批量那一层同一个接口，先问一句再发。
            case ItemCommand.ResetMetadata:
                _ = ResetMetadataAsync(scope, shell, owner, card, changed);
                break;

            case ItemCommand.ManageVersions:
                _ = FnNasVersionsAsync(scope, shell, owner, card, changed, removed);
                break;

            case ItemCommand.RemoveFromLibrary:
                _ = FnNasRemoveFromLibraryAsync(scope, shell, owner, card, changed, removed);
                break;

            case ItemCommand.FnNasMatch:
                _ = FnNasMatchAsync(scope, shell, owner, card, changed);
                break;

            case ItemCommand.FnNasUnmatch:
                _ = FnNasUnmatchAsync(scope, shell, owner, card, changed);
                break;

            case ItemCommand.RefreshMetadata:
                _ = RefreshAsync(scope, shell, owner, card);
                break;

            case ItemCommand.FnNasLibraryPoster:
                _ = FnNasLibraryPosterAsync(scope, shell, owner, card, changed);
                break;

            case ItemCommand.ScanLibrary:
                if (scope.Connection.Capabilities.UsesNativeLayout) _ = FnNasScanLibraryAsync(scope, shell, card);
                else ScanLibrary(scope, shell);
                break;

            case ItemCommand.ScanLibraryFiles:
                _ = ScanLibraryFilesAsync(scope, shell, card);
                break;

            case ItemCommand.OpenSeries:
                OpenSeries(scope, shell, item);
                break;

            // 查看遗漏集：剧和季才有这一条（菜单由 Core 排，见 ItemMenu.MissingEpisodes）。先把这部剧的
            // 遗漏集问回来，季那一档再按季号筛，然后交给外壳弹表（表上的剧照要容器里的图片服务）。
            case ItemCommand.ViewMissingEpisodes:
                _ = MissingEpisodesAsync(scope, shell, card);
                break;

            // 新开一个窗口去 MoviePilot 找这个条目的其他版本；关键字怎么拼由 Core 定（MoviePilotVersionQuery），
            // 窗口生命周期归外壳（同设置窗口）。
            case ItemCommand.MoviePilotVersions:
                shell.SearchMoviePilotVersions(item);
                break;

            case ItemCommand.MoviePilotSubtitles:
                shell.SearchMoviePilotSubtitles(scope, item);
                break;

            case ItemCommand.AniBtVersions:
                shell.SearchAniBtVersions(item);
                break;

            // 剧先带身份去 MoviePilot 选择历史资源；其他条目仍收齐原文件，再交给外壳弹表单。
            case ItemCommand.MoviePilotReorganize:
                _ = GuardAsync(shell, "手动整理失败", async () =>
                {
                    var context = await AskAsync(scope, (client, token) =>
                        MoviePilotTransferCollect.CollectAsync(client, item, token)).ConfigureAwait(true);

                    if (!context.BrowseSeriesHistory && context.Files.Count == 0)
                    {
                        shell.Notify($"「{item.Name}」背后没有找到可整理的文件", InfoBarSeverity.Warning);
                        return;
                    }

                    shell.ShowMoviePilotReorganize(context);
                });
                break;

            case ItemCommand.MoviePilotDeleteRecord:
            case ItemCommand.MoviePilotDeleteSource:
            case ItemCommand.MoviePilotDeleteDestination:
            case ItemCommand.MoviePilotDeleteAll:
            case ItemCommand.MoviePilotSmartReorganize:
                shell.ShowMoviePilotHistoryAction(scope, item, command switch
                {
                    ItemCommand.MoviePilotDeleteRecord => MoviePilotHistoryAction.DeleteRecord,
                    ItemCommand.MoviePilotDeleteSource => MoviePilotHistoryAction.DeleteSource,
                    ItemCommand.MoviePilotDeleteDestination => MoviePilotHistoryAction.DeleteDestination,
                    ItemCommand.MoviePilotDeleteAll => MoviePilotHistoryAction.DeleteAll,
                    _ => MoviePilotHistoryAction.SmartReorganize
                });
                break;

            case ItemCommand.AniBtScrape:
                if (!scope.IsCurrent) return;
                shell.ShowAniBtScrape(scope, item);
                break;

            case ItemCommand.FnNasManageEpisodes:
                _ = FnNasManageEpisodesAsync(scope, shell, owner, card, changed);
                break;

            case ItemCommand.FnNasLibraryFiles:
                _ = FnNasLibraryFilesAsync(scope, shell, owner, card, changed);
                break;

            case ItemCommand.FnNasLibrarySettings:
                _ = FnNasLibrarySettingsAsync(scope, shell, card);
                break;

            // Emby 分支新增（网页端播放组与导航）：从头播放、从这里播放、队列两行、转到季、合集遗漏项、媒体信息。
            case ItemCommand.PlayFromBeginning:
                PlayFromBeginning(scope, shell, card, siblings);
                break;

            case ItemCommand.PlayNext:
            case ItemCommand.AppendToQueue:
                if (card.IsCurrent && shell.CanQueueVideo(card.Item))
                    shell.QueueVideo(card.Item, next: command == ItemCommand.PlayNext);
                break;

            case ItemCommand.OpenSeason:
                _ = OpenSeasonAsync(scope, shell, item);
                break;

            case ItemCommand.ViewMissingItems:
                _ = MissingItemsAsync(scope, shell, card);
                break;

            case ItemCommand.MediaInfo:
                _ = MediaInfoAsync(scope, shell, owner, card);
                break;

            case ItemCommand.Delete:
                _ = DeleteAsync(scope, shell, owner, card, changed, removed);
                break;
        }
    }

    /// <summary>
    /// 已看，从悬浮层那颗按钮上按下的。当前状态在这里读而不是传进来：一颗按钮说的是「翻到另一面」，而它按下的
    /// 那一刻的状态才算数。
    /// </summary>
    public static void ToggleWatched(
        EmbySession session,
        IShellActions shell,
        CardItem card,
        Action<CardItem>? watched = null,
        Action? confirmed = null)
    {
        if (card.Scope is { IsAvailable: true } scope)
            SetWatched(scope, shell, card, played: card.Item.UserData?.Played != true, watched, Feedback(session, confirmed));
    }

    /// <summary>收藏。同上。</summary>
    public static void ToggleFavorite(EmbySession session, IShellActions shell, CardItem card, Action? confirmed = null)
    {
        if (card.CanFavorite && card.Scope is { } scope)
            SetFavorite(scope, shell, card, favourite: card.Item.UserData?.IsFavorite != true, Feedback(session, confirmed));
    }

    // 聚合页的条目可以来自非默认账号。切换默认账号不撤销原写入，但不沿用上一次选择时的反馈。
    private static Action? Feedback(EmbySession session, Action? confirmed)
    {
        if (confirmed is null) return null;
        var account = session.Account;
        return () => { if (ReferenceEquals(account, session.Account)) confirmed(); };
    }

    /// <summary>
    /// 标记为已观看 / 未观看。
    /// <para>
    /// 落地是打一次这张卡片的补丁，而不是重读整页：服务器刚把新状态告诉我们，为了移动一个对勾去重建两百张海报
    /// 的网格是荒唐的。
    /// </para>
    /// </summary>
    /// <param name="watched">
    /// 标记已看成功之后喊一声，见 <see cref="Show"/> 那一段。「标记未观看」不喊 —— 那一下不会把条目从继续观看
    /// 里挪走，也就没有那一格要补。
    /// </param>
    private static void SetWatched(
        EmbySessionScope session,
        IShellActions shell,
        CardItem card,
        bool played,
        Action<CardItem>? watched = null,
        Action? confirmed = null)
    {
        var item = card.Item;
        var identity = item.IdentityKey;
        var order = card.UserStateOrder;
        var change = order.BeginWatched(played);
        RunUserState(
            session,
            shell,
            played ? "标记已观看失败" : "标记未观看失败",
            (client, token) => played
                ? client.MarkPlayedAsync(item.Id, token)
                : client.MarkUnplayedAsync(item.Id, token),
            async data =>
            {
                var before = card.Watched;
                if (!Patch(card, identity, order, change, data)) return;
                if (played && card.Watched)
                {
                    // 标记为已看还要替服务器补报一趟播放停止（位置按用户令报 100%），好让服务器上那条通知立刻把
                    // playback.stop 转发出去（用户令 2026-10-09）。只在这一位：反过来「标记未观看」不是「看完了」。
                    // 媒体库不是一集视频，没有「播放停止」可报 —— 那一趟照发只会把一个库的 id 但当集上报。
                    if (item.Type != EmbyItemType.CollectionFolder) shell.ReportMarkedWatched(item);

                    // 那一格该换成下一集还是撤掉，页面比这一头清楚（见 Show 的 watched）。
                    watched?.Invoke(card);
                }
                if (before != card.Watched && card.Watched == played) confirmed?.Invoke();
                await RefreshConfirmedUserStateAsync(session, shell, card, identity, order, change).ConfigureAwait(true);
            },
            finished: () => order.Complete(change));
    }

    /// <summary>收藏。同上。</summary>
    private static void SetFavorite(EmbySessionScope session, IShellActions shell, CardItem card, bool favourite, Action? confirmed = null)
    {
        // 旧快捷/菜单入口也须在创建状态操作账之前拒绝；隐藏按钮不能代替执行守卫。
        // 人物是唯一的例外：它的悬浮层不长收藏键（CanFavorite 仍按 TracksUserState 收着），
        // 但人物页和右键菜单上那一行是成立的。飞牛的人物只有 person_guid，没有可收藏的媒体条目，
        // 所以那一家仍拒绝。
        var person = card.Item.Type == EmbyItemType.Person && !session.Connection.Capabilities.UsesNativeLayout;
        if ((!card.CanFavorite && !person) || !session.IsAvailable || !session.Connection.SupportsFavorites) return;

        var item = card.Item;
        var identity = item.IdentityKey;
        var order = card.UserStateOrder;
        var change = order.BeginFavorite(favourite);
        RunUserState(
            session,
            shell,
            "更新收藏失败",
            (client, token) => client.SetFavoriteAsync(item.Id, favourite, token),
            async data =>
            {
                var before = card.IsFavorite;
                if (!Patch(card, identity, order, change, data)) return;
                shell.RefreshFavorites(item);
                if (before != card.IsFavorite && card.IsFavorite == favourite) confirmed?.Invoke();
                await RefreshConfirmedUserStateAsync(session, shell, card, identity, order, change).ConfigureAwait(true);
            },
            finished: () => order.Complete(change));
    }

    /// <summary>
    /// The card the gesture landed on. Read off the element rather than passed in, because the sender is
    /// whatever container the grid recycled onto this row and its content is the only thing that says
    /// which item that is now.
    /// </summary>
    private static CardItem? Card(FrameworkElement element) => element switch
    {
        PosterCard { Card: { } card } => card,
        EpisodeRow { Card: { } row } => row,
        ContentControl { Content: PosterCard { Card: { } card } } => card,
        ContentControl { Content: EpisodeRow { Card: { } row } } => row,
        { DataContext: CardItem card } => card,
        _ => null
    };

    /// <summary>
    /// 菜单上的一行。<c>Tag</c> 上带着它是哪一条命令 —— 自检靠它认出搭出来的这一行是不是该在的那一行，见
    /// <see cref="Build"/>。
    /// </summary>
    private static MenuFlyoutItem Entry(string text, ItemCommand command, Action invoke)
    {
        var entry = new MenuFlyoutItem
        {
            Text = text,
            Icon = new FontIcon { Glyph = Glyph.Of(command) },
            Tag = command
        };

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(entry, "Item" + command);
        entry.Click += (_, _) => invoke();
        return entry;
    }

    /// <summary>Both entry points apply through the same per-item field ordering, with no whole-card reload.</summary>
    private static bool Patch(CardItem card, string identity, ItemUserStateOrder order, ItemUserStateOrder.Change change, EmbyUserData? data)
    {
        // Ask may finish off-thread before a queued UI callback observes source revocation.
        if (!card.IsCurrent || card.Item.IdentityKey != identity) return false;
        if (order.Apply(change, card.Item.UserData, data) is not { } state) return false;
        card.ApplyUserState(state, change.Watched);
        return true;
    }

    private static async Task RefreshConfirmedUserStateAsync(EmbySessionScope scope, IShellActions shell, CardItem card,
        string identity, ItemUserStateOrder order, ItemUserStateOrder.Change change)
    {
        if (!(scope.Connection.Capabilities.UsesNativeLayout || scope.Connection.Capabilities.UsesSectionCatalog && change.Watched)
            || !card.IsCurrent || card.Item.IdentityKey != identity) return;
        try
        {
            var data = await scope.ExecuteAsync((client, token) => scope.Connection.Capabilities.UsesSectionCatalog
                    ? client.GetPlexUserDataAsync(card.Item.Id, token) : client.GetFnNasUserDataAsync(card.Item.Id, token),
                CancellationToken.None).ConfigureAwait(true);
            if (!card.IsCurrent || card.Item.IdentityKey != identity || data is null) return;
            if (order.RefreshConfirmed(change, card.Item.UserData, data) is not { } state) return;
            card.ApplyUserState(state, watched: false);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception error)
        {
            if (!card.IsCurrent || card.Item.IdentityKey != identity) return;
            Log.Warn(Category, "用户状态已保存，但补充刷新失败", error);
            // Permission/authentication/protocol errors stay visible as errors; they do not roll back
            // a confirmed write. A transient server/network read failure is a refresh warning only.
            var transient = error is EmbyUnreachableException || error is EmbyApiException { StatusCode: { } status }
                && (int)status is >= 500 and <= 599;
            shell.Notify($"状态已保存，但刷新失败；请刷新列表核对：{Failure.Describe(error)}",
                transient ? InfoBarSeverity.Warning : InfoBarSeverity.Error);
        }
    }

    // Unrelated one-step server commands keep their synchronous application contract.
    private static void Run(
        EmbySessionScope session,
        IShellActions shell,
        string failure,
        Func<EmbyClient, CancellationToken, Task<EmbyUserData?>> work,
        Action<EmbyUserData?>? applied) =>
        _ = RunAsync(session, shell, failure, work, data =>
        {
            applied?.Invoke(data);
            return Task.CompletedTask;
        }, null);

    private static void RunUserState(
        EmbySessionScope session,
        IShellActions shell,
        string failure,
        Func<EmbyClient, CancellationToken, Task<EmbyUserData?>> work,
        Func<EmbyUserData?, Task>? applied,
        Action? finished = null) => _ = RunAsync(session, shell, failure, work, applied, finished);

    private static async Task RunAsync(
        EmbySessionScope session,
        IShellActions shell,
        string failure,
        Func<EmbyClient, CancellationToken, Task<EmbyUserData?>> work,
        Func<EmbyUserData?, Task>? applied,
        Action? finished)
    {
        try
        {
            var data = await AskAsync(session, work).ConfigureAwait(true);
            if (applied is not null) await applied(data).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (EmbyUnreachableException error) when (finished is not null)
        {
            Log.Warn(Category, failure, error);
            if (session.IsAvailable) shell.Notify(UiText.Translate("未能确认保存结果，请刷新后核对"), InfoBarSeverity.Warning);
        }
        catch (Exception error)
        {
            Log.Warn(Category, failure, error);
            shell.Notify($"{failure}：{Failure.Describe(error)}", InfoBarSeverity.Error);
        }
        finally
        {
            finished?.Invoke();
        }
    }

    /// <summary>Segoe Fluent codepoints; see the note in <see cref="CardItem"/> on why numbers.</summary>
    private static class Glyph
    {
        /// <summary>
        /// 菜单上这一条前面画什么。方向相反的两条（已观看／未观看、收藏／取消收藏）用同一族的两个字形。
        /// </summary>
        public static string Of(ItemCommand command) => Text(command switch
        {
            ItemCommand.Play => 0xE768,
            ItemCommand.Details => 0xE946,
            ItemCommand.Open => 0xE8B7,
            ItemCommand.MarkPlayed => 0xE73E,
            ItemCommand.MarkUnplayed => 0xE738,
            ItemCommand.Favorite => 0xE734,
            ItemCommand.Unfavorite => 0xE8D9,
            ItemCommand.HideFromResume => 0xE894,
            ItemCommand.RemoveContinueWatching => 0xE894,
            ItemCommand.RemoveFromCollection => 0xECC9,
            ItemCommand.AddToCollection => 0xE8F4,
            ItemCommand.AddToPlaylist => 0xE8F4,
            ItemCommand.Download => 0xE896,
            ItemCommand.EditMetadata => 0xE70F,
            ItemCommand.ChangeCover => 0xE91B,
            ItemCommand.Subtitles => 0xED1E,
            ItemCommand.Identify => 0xE774,
            ItemCommand.ResetMetadata => 0xE8E4,
            ItemCommand.ManageVersions => 0xE8F1,
            ItemCommand.FnNasMatch => 0xE774,
            ItemCommand.FnNasUnmatch => 0xE8D9,
            ItemCommand.RefreshMetadata => 0xE72C,
            ItemCommand.ScanLibrary => 0xE895,
            ItemCommand.ScanLibraryFiles => 0xE895,
            ItemCommand.FnNasManageEpisodes => 0xE8F1,
            ItemCommand.FnNasLibraryFiles => 0xE8B7,
            ItemCommand.FnNasLibrarySettings => 0xE713,
            ItemCommand.DownloadAll => 0xE896,
            ItemCommand.MoreMediaInfo => 0xE946,
            ItemCommand.MediaInfo => 0xE946,
            ItemCommand.Shuffle => 0xE8B1,
            ItemCommand.OpenSeries => 0xE7F4,
            ItemCommand.ViewMissingEpisodes => 0xE8FD,
            ItemCommand.ViewMissingItems => 0xE8FD,
            ItemCommand.OpenSeason => 0xE7F4,
            ItemCommand.PlayFromBeginning => 0xE892,
            ItemCommand.PlayAllFromHere => 0xE768,
            ItemCommand.PlayNext => 0xE893,
            ItemCommand.AppendToQueue => 0xE8F4,
            ItemCommand.MoviePilotVersions => 0xE721,
            ItemCommand.MoviePilotSubtitles => 0xED1E,
            ItemCommand.AniBtVersions => 0xE721,
            ItemCommand.MoviePilotReorganize => 0xE8B5,
            ItemCommand.MoviePilotReorganizeMenu => 0xE8B5,
            ItemCommand.MoviePilotMediaManagement => 0xE8F1,
            ItemCommand.MoviePilotSmartReorganize => 0xE945,
            ItemCommand.MoviePilotDeleteRecord or ItemCommand.MoviePilotDeleteSource
                or ItemCommand.MoviePilotDeleteDestination or ItemCommand.MoviePilotDeleteAll => 0xE74D,
            ItemCommand.AniBtScrape => 0xE8B5,
            ItemCommand.Delete => 0xE74D,

            // 漏登记一条不该在屏上变成一个空框：退到「更多」那三个点。
            _ => 0xE712
        });

        private static string Text(int codepoint) => char.ConvertFromUtf32(codepoint);
    }
}
