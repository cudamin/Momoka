using System.Text.Json.Nodes;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;
using Momoka.FnNas;
using Momoka.Shell.Views;
using Momoka.Theming;

namespace Momoka.Shell;

internal sealed partial class ShellNavigationProbe
{
    // 同一套实屏与命中判据也要能发现相邻表单的问题。只替换服务边界，不创建会话或发送请求。
    private async Task FnNasSiblingFieldsAsync(bool person)
    {
        const string draft = "保留草稿";
        var calls = 0;
        var submitted = false;
        var detail = new JsonObject { ["name"] = "匿名演员", ["biography"] = "锁定简介", ["biography_locked"] = true };
        var original = detail.ToJsonString();
        ContentDialog dialog = person ? new FnNasPersonEditDialog(detail, body =>
        {
            calls++;
            submitted = body["name"]?.GetValue<string>() == draft && body["biography"]?.GetValue<string>() == "锁定简介";
            return Task.FromException(new IOException("匿名保存拒绝"));
        }) : new FnNasMatchDialog("匿名", (source, term, token) =>
        {
            calls++;
            submitted = term == draft && source == FnNasItemActions.SearchByTitle && !token.IsCancellationRequested;
            return Task.FromResult<IReadOnlyList<FnNasScrapResult>>([]);
        });
        dialog.XamlRoot = _root.XamlRoot;
        var shown = dialog.ShowAsync().AsTask();
        try
        {
            await LayoutAsync(dialog);
            var field = Get<TextBox>(dialog, person ? "NameBox" : "KeywordBox");
            var problem = Get<InfoBar>(dialog, "Problem");
            Require(field.Focus(FocusState.Keyboard) && !problem.IsOpen && calls == 0, "飞牛初始焦点、反馈或请求数错误");
            field.SelectAll();
            field.SelectedText = draft;
            await UntilAsync(() => field.Text == draft && ReferenceEquals(FocusManager.GetFocusedElement(field.XamlRoot), field));
            var editing = await CaptureFnNasFieldAsync(dialog, "editing");
            var before = field.ActualWidth;
            var submit = person ? MetadataButton(dialog, "PrimaryButton") : Get<Button>(dialog, "SearchButton");
            MetadataInvoke(submit);
            await UntilAsync(() => calls == 1 && problem.IsOpen && submit.IsEnabled);
            var feedback = await CaptureFnNasFieldAsync(dialog, person ? "failed" : "empty");
            var after = field.ActualWidth;
            Require(submitted && !shown.IsCompleted && problem.IsOpen && problem.Message.Length > 0 && field.Text == draft
                && dialog.IsPrimaryButtonEnabled == person && detail.ToJsonString() == original,
                "飞牛出错后丢失输入、反馈或改变了提交状态");
            Require(DialogDismiss.TryDismissFromBackdrop(dialog), "飞牛弹窗未接受遮罩取消");
            Require(await shown == ContentDialogResult.None && calls == 1 && detail.ToJsonString() == original
                && dialog is not FnNasPersonEditDialog { Changed: true } && dialog is not FnNasMatchDialog { Selected: not null },
                "飞牛取消错误发布了草稿、选中了候选或重复调用服务");
            Require(editing && feedback && before > 0 && Math.Abs(after - before) <= 1,
                $"飞牛输入框清除键错位、裁切、失焦或随提示变宽，编辑 {editing}/{before}、反馈 {feedback}/{after}");
        }
        finally
        {
            if (!shown.IsCompleted) dialog.Hide();
            await shown;
        }
    }

    // 保存失败会展开提示，重试又收起。保留两个渲染时点、两次受守卫保护的实屏和各自的命中，
    // 既能找出布局暂态，也能区分模板部件位置和最终像素。只记录匿名字段状态，不记录输入内容。
    private async Task<bool> CaptureFnNasFieldAsync(ContentDialog dialog, string stage)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var family = dialog switch
        {
            FnNasMetadataDialog => "metadata",
            FnNasPersonEditDialog => "person",
            FnNasMatchDialog => "match",
            _ => throw new InvalidOperationException("未登记的飞牛表单")
        };
        var field = Get<TextBox>(dialog, family == "match" ? "KeywordBox" : "NameBox");
        await WaitForDiagnosticsFrameAsync();
        field.ApplyTemplate();
        var frame = PanelPart<Border>(field, "BorderElement");
        var clear = PanelPart<Button>(field, "DeleteButton");
        clear.ApplyTemplate();
        var glyph = PanelPart<TextBlock>(clear, "GlyphElement");
        var prefix = $"fnnas-{family}-{stage}";
        var samples = new List<object>();
        await WaitForDiagnosticsFrameAsync();
        Sample(null);
        await WaitForDiagnosticsFrameAsync();
        Sample(null);
        var initial = await TakeAsync(prefix + "-screen.png");
        var settled = await TakeAsync(prefix + "-settled-screen.png");
        var fit = true;
        if (stage is "failed" or "empty")
        {
            var width = (int)Math.Round(_root.ActualWidth);
            var height = (int)Math.Round(_root.ActualHeight);
            try
            {
                foreach (var narrow in new[] { 540, 380 })
                {
                    await LayoutAtClientSizeAsync(_root, narrow, 680);
                    fit &= await TakeAsync($"{prefix}-{narrow}-screen.png");
                    fit &= Math.Abs(_root.ActualWidth - narrow) <= 1 && Get<InfoBar>(dialog, "Problem").IsOpen;
                }
            }
            finally { await LayoutAtClientSizeAsync(_root, width, height); }
            fit &= await TakeAsync(prefix + "-returned-screen.png");
        }
        await WritePerformanceEvidenceAsync(prefix + "-field.json", new
        {
            family,
            stage,
            samples,
            scale = _root.XamlRoot.RasterizationScale,
            physicalPointer = false
        });
        return initial && settled && fit;

        async Task<bool> TakeAsync(string file)
        {
            await SaveProbeScreenAsync(file, PopupContaining(dialog));
            return Sample(file);
        }

        bool Sample(string? file)
        {
            var box = Bounds(frame, _root);
            var button = Bounds(clear, _root);
            var mark = Bounds(glyph, _root);
            var gap = box.Right - button.Right;
            var surface = Bounds(DialogDismiss.Surface(dialog) ?? throw new InvalidOperationException("飞牛表面未加载"), _root);
            var save = Bounds(MetadataButton(dialog, "PrimaryButton"), _root);
            var cancel = Bounds(MetadataButton(dialog, "CloseButton"), _root);
            var fits = surface.Left >= -1 && surface.Right <= _root.ActualWidth + 1 && surface.Top >= -1
                && surface.Bottom <= _root.ActualHeight + 1 && box.Left >= surface.Left && box.Right <= surface.Right
                && box.Width >= (family == "match" ? 72 : 260) && save.Width > 0 && save.Right <= cancel.Left + 1 && cancel.Width > 0
                && save.Bottom <= surface.Bottom + 1 && cancel.Bottom <= surface.Bottom + 1;
            if (dialog is FnNasMatchDialog)
            {
                var source = Bounds(Get<ComboBox>(dialog, "SourceBox"), _root);
                var search = Bounds(Get<Button>(dialog, "SearchButton"), _root);
                fits &= source.Left >= surface.Left && source.Width > 0 && source.Right <= box.Left + 1
                    && box.Right <= search.Left + 1 && search.Width > 0 && search.Right <= surface.Right;
            }
            var center = new Windows.Foundation.Point(mark.X + mark.Width / 2, mark.Y + mark.Height / 2);
            var hit = VisualTreeHelper.FindElementsInHostCoordinates(center, dialog).FirstOrDefault();
            var glyphHit = hit is not null && Inside(hit, clear);
            var focused = ReferenceEquals(FocusManager.GetFocusedElement(field.XamlRoot), field);
            var visible = PanelVisible(clear) && PanelVisible(glyph)
                && VisibleArea(glyph, dialog) >= mark.Width * mark.Height - 0.5;
            var aligned = field.IsLoaded && field.IsEnabled && !field.IsReadOnly && field.Text.Length > 0
                && focused && visible && clear.IsEnabled && glyphHit && gap is >= -1 and <= 12
                && button.Left >= box.Left && button.Top >= box.Top - 1 && button.Bottom <= box.Bottom + 1
                && button.Contains(center) && fits;
            samples.Add(new
            {
                file,
                ms = watch.Elapsed.TotalMilliseconds,
                focused,
                field.IsReadOnly,
                field.IsEnabled,
                empty = field.Text.Length == 0,
                visible,
                glyphHit,
                gap,
                aligned,
                frame = Box(box),
                clear = Box(button),
                glyph = Box(mark),
                fits,
                surface = Box(surface),
                save = Box(save),
                cancel = Box(cancel),
                clientWidth = _root.ActualWidth,
                clientHeight = _root.ActualHeight
            });
            return aligned;
        }

        static object Box(Windows.Foundation.Rect box) => new { x = box.X, y = box.Y, width = box.Width, height = box.Height };
    }

    private static T PanelToken<T>(string key) => (T)Application.Current.Resources[key];
    private static bool NativePanelContrast => new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
    private static string PanelThemeTag => NativePanelContrast ? "hc-system" : ThemeHost.Current.IsDark ? "dark" : "light";
    private static double PanelRowHeight => PanelToken<double>("EgPickerRowHeight");

    private static T PanelPart<T>(DependencyObject control, string name) where T : FrameworkElement =>
        Descendants(control).OfType<T>().FirstOrDefault(part => part.Name == name)
        ?? throw new InvalidOperationException($"{control.GetType().Name} 缺少模板部件 {name}，实际 "
            + string.Join(", ", Descendants(control).OfType<FrameworkElement>().Take(12).Select(part => $"{part.GetType().Name}/{part.Name}")));

    // App.xaml 固定请求深色。SDK 自带的按钮和提示条资源不随 ThemeHost 重绘，必须按控件实际主题取值。
    private static Brush PanelSdkBrush(FrameworkElement control, string key)
    {
        var platform = Application.Current.Resources.MergedDictionaries.OfType<XamlControlsResources>().Single();
        var theme = NativePanelContrast ? "HighContrast" : control.ActualTheme == ElementTheme.Light ? "Light" : "Default";
        var dictionary = (ResourceDictionary)platform.ThemeDictionaries[theme];
        dictionary.TryGetValue(key, out var value);
        return value switch
        {
            Brush ink => ink,
            // ToggleButtonForegroundCheckedDisabled 在普通主题中引用 Color，模板将它转换为画刷。
            Windows.UI.Color color => new SolidColorBrush(color),
            _ => throw new InvalidOperationException($"{control.Name} 未找到 WinUI 的 {theme}/{key}")
        };
    }

    private static bool PanelVisible(FrameworkElement element)
    {
        if (element.ActualHeight <= 0 || element.ActualWidth <= 0) return false;
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }

    // 原生文本框、列表、选择器和 ContentDialog 模板还有自己的滚动宿主，安全带只属于正文。
    private static bool IsBodyScroll(ScrollViewer scroll) =>
        scroll.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled
        && scroll.Name is not ("ContentScrollViewer" or "ScrollViewer" or "ContentElement")
        && scroll.Content is FrameworkElement and not (ItemsPresenter or RichTextBlock or TextBlock { Name: "PlaceholderTextContentPresenter" });

    private static void RequireBodyLane(Control body)
    {
        var lane = PanelToken<Thickness>("EgScrollBarLane");
        Require(body.Padding == lane, $"{body.GetType().Name}/{body.Name} 安全带为 {body.Padding}，应为 {lane}");
    }

    private static bool PanelItemsReady(FrameworkElement root, string name) =>
        Descendants(root).OfType<ItemsView>().Any(view => view.Name == name && PanelVisible(view)
            && Descendants(view).OfType<ItemContainer>().Any(item => PanelVisible(item) && item.Child is FrameworkElement child && PanelVisible(child)));

    // ItemsView 将 Padding 传到内部重复器。空结果也要保留安全带，已加载的卡片再检查实际悬停层。
    private static void RequirePanelItems(ItemsView view, List<string> parts)
    {
        RequireBodyLane(view);
        var repeater = PanelPart<ItemsRepeater>(view, "PART_ItemsRepeater");
        Require(repeater.Margin == view.Padding, $"{view.Name} 的安全带未传到卡片布局");
        if (view.Name is not ("Results" or "AnimeResults" or "ResourceList")) return;
        var radius = PanelToken<CornerRadius>(view.Name == "ResourceList" ? "EgSmallSurfaceCornerRadius" : "EgPosterCornerRadius");
        var fill = BrushColor(PanelToken<Brush>(view.Name == "Results" ? "EgSurfaceAltBrush" : "CardBackgroundFillColorDefaultBrush"));
        foreach (var item in Descendants(repeater).OfType<ItemContainer>().Where(PanelVisible))
        {
            var root = PanelPart<Grid>(item, "PART_ContainerRoot");
            Require(PanelVisible(root) && item.CornerRadius == radius && root.CornerRadius == radius,
                $"{view.Name} 容器与模板的圆角 {item.CornerRadius}/{root.CornerRadius} 应为 {radius}");
            if (view.Name == "AnimeResults")
            {
                Require(item.Name == "OpenAnimeResources" && item.Child is Border card && PanelVisible(card)
                    && card.CornerRadius == radius && BrushColor(card.Background) == fill
                    && card.BorderThickness == PanelToken<Thickness>("EgCardBorderThickness")
                    && BrushColor(card.BorderBrush) == BrushColor(PanelToken<Brush>("EgCardStrokeBrush")), "番剧卡片缺少共享表面和描边");
            }
            else
            {
                var expectedName = view.Name == "Results" ? "MediaPoster" : "ResourceCard";
                Require(item.Child is Grid card && card.Name == expectedName && PanelVisible(card)
                    && card.CornerRadius == radius && BrushColor(card.Background) == fill, $"{expectedName} 卡面与模板不一致");
            }
            parts.Add($"ItemContainer/{view.Name}={item.ActualWidth:0.#}×{item.ActualHeight:0.#}");
        }
    }

    private static void RequirePanelInput(Control input, FrameworkElement frame, Brush background, Brush border,
        Thickness stroke, CornerRadius radius, bool highContrast, bool multiline = false)
    {
        var label = $"{input.GetType().Name}/{input.Name}";
        var height = PanelRowHeight;
        var tolerance = 1 / input.XamlRoot.RasterizationScale;
        Require(frame.ActualWidth > 0 && frame.ActualHeight >= height - tolerance
            && (multiline || frame.ActualHeight <= Math.Max(height, input.MinHeight) + tolerance),
            $"{label} 输入区域 {frame.ActualWidth:0.##}×{frame.ActualHeight:0.##}，基准 {height}");
        Require(input.CornerRadius == PanelToken<CornerRadius>("EgSearchCornerRadius") && radius == input.CornerRadius,
            $"{label} 模板圆角 {radius}，外层 {input.CornerRadius}");
        var focused = input is TextBox && PanelTextFocused(frame);
        // 系统高对比度下 WinUI 为聚焦文字框提供独立的加粗描边。资源回放沿用桌面的真实模板。
        var key = focused && highContrast && NativePanelContrast
            ? "TextControlBorderThemeThicknessFocused" : "EgCardBorderThickness";
        Require(stroke == PanelToken<Thickness>(key), $"{label} 模板描边 {stroke} 未采用 {key}");
        if (!input.IsEnabled) return; // 禁用态的前/背景由原生模板处理。
        var theme = ThemeHost.Current;
        if (highContrast)
        {
            Require(background is SolidColorBrush { Color.A: 255 } && border is SolidColorBrush { Color.A: 255 }
                && BrushColor(background) != BrushColor(border), $"{label} 高对比度输入需要实色底与可见边线");
            return;
        }
        var state = PanelInputState(frame);
        var fillKey = state switch
        {
            "PointerOver" => "EgControlFillSecondaryBrush",
            "Pressed" => "EgControlFillTertiaryBrush",
            _ => "EgControlFillBrush"
        };
        var lineKey = state is "PointerOver" or "Pressed" ? "EgControlStrokeSecondaryBrush" : "EgControlStrokeBrush";
        var fill = focused ? ThemeHost.ToColor(theme.Colors.Window) : BrushColor(PanelToken<Brush>(fillKey));
        var strong = ThemeHost.ToColor(theme.Colors.BorderStrong);
        var outline = focused ? strong : BrushColor(PanelToken<Brush>(lineKey));
        Require(background is SolidColorBrush face && face.Color == fill,
            $"{label}/{state} 模板底色 {background?.GetType().Name}/{BrushColor(background)}，应为 {fill}");
        Require(border is SolidColorBrush edge && (edge.Color == outline || input is ComboBox && edge.Color == strong),
            $"{label}/{state} 模板边线 {BrushColor(border)}，应为 {outline}");
    }

    // 对话框打开时 FocusState 可能已变为 Pointer，模板仍在 Normal。独立的键盘路径另等实际焦点与视觉状态一致。
    private static string? PanelInputState(FrameworkElement frame)
    {
        var root = (FrameworkElement)VisualTreeHelper.GetParent(frame);
        return VisualStateManager.GetVisualStateGroups(root).SingleOrDefault(group => group.Name == "CommonStates")?.CurrentState?.Name;
    }

    private static bool PanelTextFocused(FrameworkElement frame)
    {
        var state = PanelInputState(frame);
        Require(state is "Normal" or "PointerOver" or "Focused" or "Disabled", $"文字框缺少原生视觉状态 {state}");
        return state == "Focused";
    }

    private static void RequirePanelText(TextBox text, bool highContrast, bool multiline = false)
    {
        var frame = PanelPart<Border>(text, "BorderElement");
        RequirePanelInput(text, frame, frame.Background, frame.BorderBrush, frame.BorderThickness,
            frame.CornerRadius, highContrast, multiline || text.AcceptsReturn || text.TextWrapping != TextWrapping.NoWrap);
    }

    // 可编辑下拉的输入框按需创建。外框沿用表单控件面，内层才消费文字框焦点和选区资源。
    private async Task RequireEditablePathAsync(ComboBox combo, string tag)
    {
        Require(combo.Focus(FocusState.Keyboard), "字幕保存路径无法聚焦");
        await UntilAsync(() => Descendants(combo).OfType<TextBox>().Any(t => t.Name == "EditableText" && PanelVisible(t)));
        var editor = PanelPart<TextBox>(combo, "EditableText");
        var frame = PanelPart<Border>(editor, "BorderElement");
        Require(editor.Focus(FocusState.Keyboard), "可编辑下拉未把键盘焦点交给输入区域");
        await UntilAsync(() => PanelTextFocused(frame) && editor.Text == "/offline/other");
        editor.SelectAll();
        await LayoutAsync(editor);
        var highContrast = tag.StartsWith("hc-", StringComparison.Ordinal);
        // EditableText 控件本身的描边是透明的。键盘焦点进入内框后，SDK 的 Focused 状态
        // 会单独写入 BorderElement 的描边和底色。两个轮廓必须重合，避免画出第二圈。
        var outer = PanelPart<Border>(combo, "Background");
        var origin = frame.TransformToVisual(outer).TransformPoint(new(0, 0));
        var systemFocus = NativePanelContrast;
        var expectedStroke = PanelToken<Thickness>(systemFocus ? "TextControlBorderThemeThicknessFocused" : "EgCardBorderThickness");
        var focusStroke = systemFocus ? BrushColor(PanelSdkBrush(editor, "TextControlBorderBrushFocused"))
            : ThemeHost.ToColor(ThemeHost.Current.Colors.BorderStrong);
        var focus = FocusManager.GetFocusedElement(combo.XamlRoot);
        var tolerance = 1 / combo.XamlRoot.RasterizationScale;
        var measurements = $"{tag} 外 {outer.ActualWidth}×{outer.ActualHeight}/{outer.Visibility}/{combo.FocusState}/{outer.CornerRadius}/{outer.BorderThickness}/{BrushColor(outer.BorderBrush)}，"
            + $"内 {frame.ActualWidth}×{frame.ActualHeight}/{frame.Visibility}/{editor.FocusState}/{frame.CornerRadius}/{frame.BorderThickness}/{BrushColor(frame.BorderBrush)}，"
            + $"偏移 {origin}，聚焦 {focus?.GetType().Name}，选中 {editor.SelectionLength}/{editor.Text.Length}，"
            + $"选区 {BrushColor(editor.SelectionHighlightColor)}，缩放 {combo.XamlRoot.RasterizationScale}";
        File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "poster-path.txt"), measurements + Environment.NewLine);
        Require(PanelVisible(outer) && PanelVisible(frame) && PanelTextFocused(frame)
            && (ReferenceEquals(focus, editor) || ReferenceEquals(focus, combo))
            && Math.Abs(outer.ActualHeight - frame.ActualHeight) <= tolerance
            && Math.Abs(outer.ActualWidth - frame.ActualWidth) <= tolerance
            && Math.Abs(origin.X) < tolerance && Math.Abs(origin.Y) < tolerance
            && frame.CornerRadius == outer.CornerRadius && frame.BorderThickness == expectedStroke,
            "可编辑路径没有焦点或内外框不对齐，" + measurements);
        Require(editor.BorderBrush is SolidColorBrush { Color.A: 0 }, $"{tag} 可编辑路径模板丢失透明内框");
        CheckEdges(outer.BorderBrush, frame.BorderBrush);
        // 在同一次布局内交换实测画刷做反例，避免写入本地值破坏模板绑定或焦点动画。
        RejectEdges(editor.BorderBrush, frame.BorderBrush, "缺少外框");
        RejectEdges(outer.BorderBrush, editor.BorderBrush, "聚焦时仍使用透明内框");
        var focusFill = NativePanelContrast ? BrushColor(PanelSdkBrush(editor, "TextControlBackgroundFocused"))
            : ThemeHost.ToColor(ThemeHost.Current.Colors.Window);
        Require(frame.Background is SolidColorBrush { Color.A: 255 } && BrushColor(frame.Background) == focusFill,
            $"{tag} 可编辑路径聚焦底色 {BrushColor(frame.Background)}，应为 {focusFill}");
        Require(editor.CornerRadius == combo.CornerRadius && editor.SelectionLength == editor.Text.Length
            && editor.SelectionStart == 0 && editor.Text == combo.Text && editor.Text.Length > 0,
            $"{tag} 可编辑路径的内框、选中范围或文本同步不符");
        var ink = systemFocus ? PanelSdkBrush(editor, "TextControlSelectionHighlightColor") : PanelToken<Brush>("EgPanelSelectionBrush");
        Require(BrushColor(editor.SelectionHighlightColor) == BrushColor(ink),
            $"{tag} 可编辑路径选区底色 {BrushColor(editor.SelectionHighlightColor)} 应为 {BrushColor(ink)}");

        void CheckEdges(Brush outline, Brush inset)
        {
            RequirePanelInput(combo, outer, outer.Background, outline, outer.BorderThickness, outer.CornerRadius, highContrast);
            Require(inset is SolidColorBrush { Color.A: 255 } && BrushColor(inset) == focusStroke,
                $"{tag} 可编辑路径焦点描边 {BrushColor(inset)} 应为 {focusStroke}");
        }

        void RejectEdges(Brush outline, Brush inset, string reason)
        {
            try { CheckEdges(outline, inset); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException($"{tag} 可编辑路径误收反例，{reason}");
        }
    }

    private static void RequirePanelSurface(ContentDialog dialog, bool highContrast, bool keepDark, List<string> parts)
    {
        var theme = keepDark && !ThemeHost.Current.IsDark
            ? UiThemes.Compose(UiThemes.DefaultId, UiThemes.ModeDark, true) : ThemeHost.Current;
        var surface = PanelPart<Border>(dialog, "BackgroundElement");
        var body = (Grid)PanelPart<ScrollViewer>(dialog, "ContentScrollViewer").Content;
        var footer = PanelPart<Grid>(dialog, "CommandSpace");
        var color = BrushColor(surface.Background);
        Require(dialog.CornerRadius == PanelToken<CornerRadius>("EgCardCornerRadius") && surface.CornerRadius == dialog.CornerRadius
            && dialog.BorderThickness == PanelToken<Thickness>("EgCardBorderThickness") && surface.BorderThickness == dialog.BorderThickness
            && BrushColor(dialog.BorderBrush) == BrushColor(surface.BorderBrush), "弹窗的表面、描边或圆角未传入模板");
        Require(color == BrushColor(dialog.Background) && color == BrushColor(body.Background) && color == BrushColor(footer.Background),
            $"{dialog.GetType().Name} 模板、正文与底栏底色不一致（{color}/{BrushColor(body.Background)}/{BrushColor(footer.Background)}）");
        // 播放信息在普通桌面强制深色，不应取资源回放的浅色窗口描边。
        if (!highContrast || !keepDark || NativePanelContrast)
            Require(surface.BorderBrush is SolidColorBrush && BrushColor(surface.BorderBrush) == BrushColor(PanelToken<Brush>("EgCardStrokeBrush")),
                $"{dialog.GetType().Name} 边线没有使用共享卡片描边");
        if (highContrast && (!keepDark || NativePanelContrast))
            Require(surface.Background is SolidColorBrush { Color.A: 255 } && surface.BorderBrush is SolidColorBrush { Color.A: 255 }
                && color != BrushColor(surface.BorderBrush), "高对比度弹窗边线不可见");
        else
            Require(color == ThemeHost.ToColor(theme.Colors.Surface) && dialog.ActualTheme == (theme.IsDark ? ElementTheme.Dark : ElementTheme.Light),
                $"{dialog.GetType().Name} 弹窗主题 {dialog.ActualTheme} 或表面 {color} 不符");
        Require(PanelVisible(surface), "弹窗外框未完成布局");
        parts.Add($"Border/BackgroundElement={surface.ActualWidth:0.#}×{surface.ActualHeight:0.#}");
        var buttons = Descendants(footer).OfType<Button>().Where(PanelVisible).ToArray();
        RequirePanelSlots(dialog, buttons);
        RequireSingleDefaultAction(dialog, buttons, highContrast);
        foreach (var button in buttons)
        {
            RequireDialogActionRadius(button);
            if (button.Name == "PrimaryButton" && dialog.PrimaryButtonStyle == PanelToken<Style>("EgDialogDangerButtonStyle")
                || button.Name == "SecondaryButton" && dialog.SecondaryButtonStyle == PanelToken<Style>("EgDialogDangerButtonStyle"))
                RequireDangerAppearance(button, false);
            Require(button.Padding == PanelToken<Thickness>("EgDialogButtonPadding") && button.MinHeight == PanelRowHeight
                && button.ActualHeight >= button.MinHeight, $"{button.Name} 底栏按键没有使用统一内距和高度");
            // 平台的默认按键可能基于通用角色临时派生样式，按实际槽位记录，不能只匹配样式引用。
            parts.Add($"Button/{button.Name}={button.ActualWidth:0.#}×{button.ActualHeight:0.#}");
        }
    }

    private static void RequirePanelSlots(ContentDialog dialog, Button[] visible)
    {
        // 确认表面出现时会清空外层按钮文字，其他时候非空槽必须恰有一个可见按键。
        Check("PrimaryButton", dialog.PrimaryButtonText);
        Check("SecondaryButton", dialog.SecondaryButtonText);
        Check("CloseButton", dialog.CloseButtonText);

        void Check(string name, string? label)
        {
            var count = visible.Count(b => b.Name == name);
            Require(count == (string.IsNullOrEmpty(label) ? 0 : 1), $"{dialog.GetType().Name} 底栏 {name} 声明与可见数量 {count} 不符");
        }
    }

    private static void RequireSingleDefaultAction(ContentDialog dialog, Button[] buttons, bool highContrast)
    {
        if (dialog.DefaultButton is not (ContentDialogButton.Close or ContentDialogButton.Secondary)) return;
        var main = buttons.SingleOrDefault(b => b.Name == "PrimaryButton");
        var other = buttons.SingleOrDefault(b => b.Name == dialog.DefaultButton + "Button");
        if (main is null || other is null) return;
        Require(dialog.PrimaryButtonStyle == PanelToken<Style>("EgDialogDangerButtonStyle")
            || dialog.PrimaryButtonStyle.BasedOn == PanelToken<Style>("EgDialogSecondaryButtonStyle"),
            $"{dialog.Title} 取消或返回是默认键，主槽重复强调");
        if (highContrast || !main.IsEnabled || !other.IsEnabled) return;
        var primary = PanelPart<ContentPresenter>(main, "ContentPresenter");
        var selected = PanelPart<ContentPresenter>(other, "ContentPresenter");
        Require(BrushColor(primary.Background) != BrushColor(selected.Background),
            $"{dialog.Title} 主键和默认键的模板同时使用 {BrushColor(primary.Background)}");
    }

    private static void RequirePanelLabels(FrameworkElement root, List<string> parts)
    {
        var heading = PanelToken<Style>("EgPanelGroupHeadingStyle");
        var field = PanelToken<Style>("EgPanelFieldLabelStyle");
        var switchLabel = PanelToken<Style>("EgPanelSwitchLabelStyle");
        var profile = ThemeHost.CurrentProfile;
        foreach (var text in Descendants(root).OfType<TextBlock>().Where(PanelVisible))
        {
            var style = text.Style;
            if (style is null) continue;
            var group = style == heading || style.BasedOn == heading;
            var primary = style == switchLabel;
            if (!group && !primary && style != field && style.BasedOn != field) continue;
            var size = PanelToken<double>(group ? "EgSubheadFontSize" : primary ? "EgBodyFontSize" : "EgCaptionFontSize");
            var color = PanelToken<Brush>(group || primary ? "EgTextBrush" : "EgTextDimBrush");
            Require(InterfaceTypography.GetEnabled(text) && Math.Abs(text.FontSize - profile.Scale(size)) < 0.01
                && BrushColor(text.Foreground) == BrushColor(color)
                && (!group || text.FontWeight.Weight >= 600), $"{text.Name} 分组标题或标签的字阶与颜色不符（{text.FontSize}/{BrushColor(text.Foreground)}）");
            parts.Add($"{(group ? "heading" : primary ? "switch-label" : "label")}/{text.Name}={text.FontSize:0.##}");
        }
    }

    private static void RequirePanelRadio(RadioButton radio, bool highContrast)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(radio);
        Require(peer?.GetAutomationControlType() == AutomationControlType.RadioButton && peer.IsEnabled() == radio.IsEnabled
            && peer.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider selection && selection.IsSelected == radio.IsChecked,
            $"{radio.Name} 读屏角色、可用性或选择与当前单选项不符");
        var face = PanelPart<ContentPresenter>(radio, "ContentPresenter");
        var radius = PanelToken<CornerRadius>("EgPill36CornerRadius");
        Require(radio.Style == PanelToken<Style>("EgFilterChoiceStyle") && radio.UseSystemFocusVisuals
            && radio.ActualHeight == 2 * radius.TopLeft && face.ActualHeight == radio.ActualHeight
            && face.CornerRadius == radius && face.BorderThickness == PanelToken<Thickness>("EgCardBorderThickness"),
            $"{radio.Name} 单选项实际高度 {radio.ActualHeight}/{face.ActualHeight}、圆角 {face.CornerRadius} 或边线有误");
        var state = VisualStateManager.GetVisualStateGroups(face).Single(group => group.Name == "CommonStates").CurrentState?.Name;
        if (!radio.IsEnabled)
        {
            // 剧集移出确认层接管输入时，下面的已选和未选页签仍在树中，沿用平台的禁用色。
            var disabled = radio.IsChecked == true ? "CheckedDisabled" : "Disabled";
            Require(state == disabled && BrushColor(face.Background) == BrushColor(PanelSdkBrush(radio, "ToggleButtonBackground" + disabled))
                && BrushColor(face.BorderBrush) == BrushColor(PanelSdkBrush(radio, "ToggleButtonBorderBrush" + disabled))
                && BrushColor(face.Foreground) == BrushColor(PanelSdkBrush(radio, "ToggleButtonForeground" + disabled)),
                $"{radio.Name} 禁用模板错误 {state}，预期 {disabled}，底色 {BrushColor(face.Background)}，边线 {BrushColor(face.BorderBrush)}，前景 {BrushColor(face.Foreground)}");
            return;
        }
        if (radio.IsChecked == true)
        {
            RequirePanelChoice(radio, highContrast && !NativePanelContrast ? "hc-resources" : PanelThemeTag);
            return;
        }
        Require(state is "Normal" or "PointerOver" or "Pressed", $"{radio.Name} 未选中时的模板状态错误 {state}");
        if (state == "Normal")
            Require(face.Background is SolidColorBrush { Color.A: 0 }
                && BrushColor(face.BorderBrush) == BrushColor(PanelToken<Brush>("EgBorderBrush"))
                && BrushColor(face.Foreground) == BrushColor(PanelToken<Brush>("EgTextBrush")), $"{radio.Name} 静止底色、描边或文字不符");
    }

    private static void RequirePanelCheck(CheckBox check, bool highContrast)
    {
        var box = PanelPart<Rectangle>(check, "NormalRectangle");
        var glyph = PanelPart<AnimatedIcon>(check, "CheckGlyph");
        Require(PanelVisible(box) && box.Fill is not null && box.Stroke is not null && box.StrokeThickness > 0
            && box.RadiusX == check.CornerRadius.TopLeft && box.RadiusY == check.CornerRadius.BottomRight,
            $"复选框 {check.Name} 缺少勾选区域、圆角或边线");
        if (check.IsChecked != true || !check.IsEnabled) return;
        // HighContrast 未覆盖 CheckBox，真实系统主题下由 WinUI 选择高亮色，不能拿浅色回放替代该判断。
        if (highContrast && !NativePanelContrast) return;
        var state = VisualStateManager.GetVisualStateGroups(PanelPart<Grid>(check, "RootGrid"))
            .FirstOrDefault(group => group.Name == "CombinedStates")?.CurrentState?.Name;
        var suffix = state switch { "CheckedPointerOver" => "PointerOver", "CheckedPressed" => "Pressed", _ => "" };
        var fill = PanelToken<Brush>(highContrast ? "CheckBoxCheckBackgroundFillChecked" + suffix
            : suffix == "Pressed" ? "EgAccentMutedBrush" : "EgAccentSoftBrush");
        var mark = PanelToken<Brush>(highContrast ? "CheckBoxCheckGlyphForegroundChecked" + suffix : "EgAccentBrush");
        var outline = PanelToken<Brush>(highContrast ? "CheckBoxCheckBackgroundStrokeChecked" + suffix
            : suffix.Length == 0 ? "EgAccentMutedBrush" : "EgAccentBrush");
        var stroke = BrushColor(box.Stroke);
        Require(BrushColor(box.Fill) == BrushColor(fill) && BrushColor(glyph.Foreground) == BrushColor(mark)
            && (stroke == BrushColor(outline) || VisualTreeHelper.GetParent(box) is Border edge && BrushColor(edge.BorderBrush) == BrushColor(outline)),
            $"复选框 {check.Name} 选中态 {state} {BrushColor(box.Fill)}/{BrushColor(glyph.Foreground)}/{stroke}，预期 {BrushColor(fill)}/{BrushColor(mark)}/{BrushColor(outline)}");
    }

    private static void RequirePanelMessage(InfoBar bar, CornerRadius radius)
    {
        var message = PanelPart<Border>(bar, "ContentRoot");
        var level = VisualStateManager.GetVisualStateGroups(message).Single(group => group.Name == "SeverityLevels").CurrentState?.Name;
        var fill = PanelSdkBrush(bar, $"InfoBar{bar.Severity}SeverityBackgroundBrush");
        Require(level == bar.Severity.ToString() && message.Background is not null && BrushColor(message.Background) == BrushColor(fill)
            && message.CornerRadius == radius && message.BorderThickness == bar.BorderThickness
            && BrushColor(message.BorderBrush) == BrushColor(bar.BorderBrush),
            $"{bar.Name}/{level} 提示条的底色、描边或圆角不符，{BrushColor(message.Background)} 应为 {BrushColor(fill)}");
    }

    private static void RequirePanelSwitch(ToggleSwitch toggle, bool highContrast)
    {
        if (toggle.Header is null || toggle.Style == PanelToken<Style>("EgPanelCompactLabeledSwitchStyle"))
        {
            var automationName = AutomationProperties.GetName(toggle);
            var parent = VisualTreeHelper.GetParent(toggle);
            var hasVisibleLabel = parent is DependencyObject p && Descendants(p).OfType<TextBlock>().Any(label => PanelVisible(label) && !string.IsNullOrWhiteSpace(label.Text));
            Require(!string.IsNullOrWhiteSpace(automationName) || hasVisibleLabel, $"{toggle.Name} 缺少读屏名或可见字段标签");
            Require(toggle.MinWidth == 0, $"{toggle.Name} 紧凑开关最小宽度为 {toggle.MinWidth}");
            // WinUI 可能把样式中的空字符串投影为 null。还要验证屏上两个模板宿主都没有留出文字宽度。
            var onText = PanelPart<ContentPresenter>(toggle, "OnContentPresenter");
            var offText = PanelPart<ContentPresenter>(toggle, "OffContentPresenter");
            Require(toggle.OnContent is null or "" && toggle.OffContent is null or ""
                && onText.DesiredSize.Width == 0 && offText.DesiredSize.Width == 0,
                $"{toggle.Name} 多出状态文字，开 {toggle.OnContent}/{onText.DesiredSize.Width}，关 {toggle.OffContent}/{offText.DesiredSize.Width}");
        }
        var off = PanelPart<Rectangle>(toggle, "OuterBorder");
        var on = PanelPart<Rectangle>(toggle, "SwitchKnobBounds");
        var knob = PanelPart<Border>(toggle, "SwitchKnobOn");
        Require(toggle.MinHeight == PanelRowHeight && PanelVisible(PanelPart<Grid>(toggle, "SwitchAreaGrid"))
            && PanelPart<Thumb>(toggle, "SwitchThumb").IsLoaded && off.Fill is not null && off.Stroke is not null
            && off.RadiusX > 0 && off.RadiusX == on.RadiusX && off.RadiusY == on.RadiusY && on.Fill is not null,
            $"{toggle.Name} 未使用原生开关模板或边线");
        if (!toggle.IsOn || !toggle.IsEnabled) return;
        var root = (FrameworkElement)VisualTreeHelper.GetChild(toggle, 0);
        var state = VisualStateManager.GetVisualStateGroups(root).Single(group => group.Name == "CommonStates").CurrentState?.Name;
        Require(state is "Normal" or "PointerOver" or "Pressed" && BrushColor(on.Fill) != BrushColor(knob.Background),
            $"{toggle.Name}/{state} 开关轨道与滑块无法区分");
        // 高对比度资源回放不替换系统开关。原生高对比则直接核对系统交互色。
        if (highContrast && !NativePanelContrast) return;
        var suffix = state == "Normal" ? "" : state;
        Brush Role(string key) => highContrast ? PanelSdkBrush(toggle, key + suffix) : PanelToken<Brush>(key + suffix);
        Require(BrushColor(on.Fill) == BrushColor(Role("ToggleSwitchFillOn"))
            && BrushColor(on.Stroke) == BrushColor(Role("ToggleSwitchStrokeOn"))
            && BrushColor(knob.Background) == BrushColor(Role("ToggleSwitchKnobFillOn")),
            $"{toggle.Name}/{state} 开关底色、边线或滑块与配色不符 {BrushColor(on.Fill)}/{BrushColor(on.Stroke)}/{BrushColor(knob.Background)}");
    }

    private static void RequirePanelClose(Button close)
    {
        var size = PanelToken<double>("EgSpace2XL");
        Require(close.Style == PanelToken<Style>("EgPanelCloseButtonStyle") && close.IsTabStop
            && close.Width == size && close.Height == size && close.Padding == new Thickness(0)
            && close.ActualWidth == size && close.ActualHeight == size,
            $"{close.Name} 关闭键尺寸或键盘焦点不符 {close.ActualWidth}×{close.ActualHeight}");
        RequireDialogActionRadius(close);
    }

    // DefaultButtonStyle 的悬停、按下和禁用直接改变 ContentPresenter，控件属性仍保留静止颜色。
    private static string RequireDangerAppearance(Button action, bool link, string? expected = null)
    {
        var face = PanelPart<ContentPresenter>(action, "ContentPresenter");
        var state = VisualStateManager.GetVisualStateGroups(face).Single(group => group.Name == "CommonStates").CurrentState?.Name;
        Require((state is "Normal" or "PointerOver" or "Pressed" or "Disabled") && (expected is null || state == expected),
            $"{action.Name} 危险操作状态 {state}，期望 {expected}");
        var normal = PanelToken<Brush>(link ? "EgPanelDangerTextBrush" : "EgPanelDangerActionTextBrush");
        var ink = state == "Normal" ? normal : PanelSdkBrush(action, "ButtonForeground" + state);
        if (link) Require(action.Background is SolidColorBrush { Color.A: 0 }, $"{action.Name} 危险链接底色不透明");
        var fill = link && state == "Normal" ? action.Background : PanelSdkBrush(action, "ButtonBackground" + (state == "Normal" ? "" : state));
        var colors = $"{state}={BrushColor(face.Foreground)}/{BrushColor(face.Background)}";
        Require(BrushColor(action.Foreground) == BrushColor(normal) && BrushColor(face.Foreground) == BrushColor(ink)
            && BrushColor(face.Background) == BrushColor(fill),
            $"{action.Name} 危险操作 {colors}，预期 {BrushColor(ink)}/{BrushColor(fill)}，静止 {BrushColor(action.Foreground)}/{BrushColor(normal)}");
        return colors;
    }

    private async Task CheckDangerStatesAsync(Button action, string id)
    {
        Require(PanelVisible(action) && action.IsEnabled, $"{id} 缺少可用的删除确认按钮");
        var states = new List<string>();
        try
        {
            foreach (var state in new[] { "Normal", "PointerOver", "Pressed", "Disabled" })
            {
                if (state == "Disabled") action.IsEnabled = false;
                else Require(VisualStateManager.GoToState(action, state, false), $"{id} 缺少 {state}");
                await LayoutAsync(action);
                states.Add(RequireDangerAppearance(action, false, state));
            }
            File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "poster-danger.txt"), id + " " + string.Join(' ', states) + Environment.NewLine);
        }
        finally
        {
            action.IsEnabled = true;
            VisualStateManager.GoToState(action, "Normal", false);
        }
    }

    private static void RequirePanelIcon(ButtonBase action)
    {
        var toolbar = action.Style == PanelToken<Style>("EgPanelToolbarIconStyle");
        Require(toolbar || action.Style == PanelToken<Style>("EgPanelIconButtonStyle")
            || action.Style == PanelToken<Style>("EgPanelIconLinkStyle") || action.Style == PanelToken<Style>("EgPanelLockStyle"),
            $"{action.Name} 未采用面板图标操作样式");
        RequireDialogActionRadius(action, toolbar ? "EgSearchCornerRadius" : "EgSmallSurfaceCornerRadius");
        Require(action.ActualHeight == PanelRowHeight && action.ActualWidth == PanelToken<double>("EgSpace2XL")
            && action.Padding == new Thickness(0), $"{action.Name} 图标按钮尺寸或内距有误 {action.ActualWidth}×{action.ActualHeight}");
    }

    private static void RequireConfirmationCover(Border cover)
    {
        var fill = BrushColor(PanelToken<Brush>("EgSurfaceBrush"));
        Require(cover.CornerRadius == default && cover.Background is SolidColorBrush { Color.A: 255 }
            && BrushColor(cover.Background) == fill, "整面确认层圆角处会露出下方列表");
        Require(cover.Child is Border card && card.Style == PanelToken<Style>("EgPanelSurfaceStyle")
            && card.ActualWidth == cover.ActualWidth && card.ActualHeight == cover.ActualHeight
            && card.CornerRadius == PanelToken<CornerRadius>("EgCardCornerRadius")
            && card.BorderThickness == PanelToken<Thickness>("EgCardBorderThickness")
            && BrushColor(card.BorderBrush) == BrushColor(PanelToken<Brush>("EgCardStrokeBrush"))
            && BrushColor(card.Background) == fill && card.Padding == PanelToken<Thickness>("EgPanelPadding"),
            "确认卡没有铺满正文或未使用表面的描边、圆角和内距");
    }

    // 探针只量真正展开并参与布局的控件。NumberBox、AutoSuggestBox 的输入走内层文本框，不能只看宿主。
    private void RequirePosterControls(FrameworkElement root, string sample, bool highContrast = false, bool keepDark = false)
    {
        highContrast |= NativePanelContrast;
        var parts = new List<string>();
        var row = PanelToken<CornerRadius>("EgListRowCornerRadius");
        var small = PanelToken<CornerRadius>("EgSmallSurfaceCornerRadius");
        var inputRadius = PanelToken<CornerRadius>("EgSearchCornerRadius");
        var items = Descendants(root).OfType<Control>().Where(PanelVisible).ToArray();
        try
        {
            Require(PanelVisible(root), "窗体没有真实布局");
            if (root is ContentDialog dialog) RequirePanelSurface(dialog, highContrast, keepDark, parts);
            RequirePanelLabels(root, parts);
            foreach (var cover in Descendants(root).OfType<Border>().Where(b => b.Name == "ConfirmPanel" && PanelVisible(b)))
            {
                RequireConfirmationCover(cover);
                parts.Add("ConfirmPanel");
            }
            foreach (var card in Descendants(root).OfType<Border>().Where(b => b.Name is "DeleteConfirmation" or "ConfirmationPanel" or "RemoveConfirmation" && PanelVisible(b)))
            {
                var compact = card.Name == "RemoveConfirmation";
                Require(card.Style == PanelToken<Style>(compact ? "EgPanelCompactConfirmationStyle" : "EgPanelConfirmationStyle") && card.Background is not null
                    && BrushColor(card.Background) == BrushColor(PanelToken<Brush>("CardBackgroundFillColorDefaultBrush"))
                    && card.CornerRadius == PanelToken<CornerRadius>("EgCardCornerRadius")
                    && card.Padding == PanelToken<Thickness>(compact ? "EgDialogButtonPadding" : "EgPanelGroupPadding")
                    && card.BorderThickness == PanelToken<Thickness>("EgCardBorderThickness")
                    && BrushColor(card.BorderBrush) == BrushColor(PanelToken<Brush>("EgBorderBrush")), $"{card.Name} 确认区未使用共享内距、边线与圆角");
                parts.Add(card.Name);
            }
            foreach (var control in items)
            {
                switch (control)
                {
                    case TextBox text when text.Name is not ("InputBox" or "EditableText" or "TextBox"):
                        RequirePanelText(text, highContrast);
                        break;
                    case NumberBox or AutoSuggestBox:
                        var input = PanelPart<TextBox>(control, control is NumberBox ? "InputBox" : "TextBox");
                        Require(control.CornerRadius == inputRadius, "组合输入外层圆角不一致");
                        RequirePanelText(input, highContrast, control is AutoSuggestBox);
                        break;
                    case ComboBox or CalendarDatePicker:
                        var frame = PanelPart<Border>(control, "Background");
                        // AniBT 识别结果同时展示译名和原名，不能把真实的两行选项压到单行高度。
                        var twoTitles = control is ComboBox { Name: "AnimeChoice", SelectedItem: not null }
                            && Descendants(control).OfType<StackPanel>().Any(panel => panel.Orientation == Orientation.Vertical
                                && panel.Children.OfType<TextBlock>().Count(PanelVisible) == 2);
                        // 三颗番剧筛选按产品约定保留输入玻璃且不吃表单单选面，单独核对玻璃、描边与共享几何。
                        var filterGlass = !highContrast && control is ComboBox { Style: { } filterStyle }
                            && ReferenceEquals(filterStyle, PanelToken<Style>("EgResourceFilterStyle"));
                        if (filterGlass)
                        {
                            var tolerance = 1 / control.XamlRoot.RasterizationScale;
                            var glass = PanelToken<Brush>("EgInputGlassBrush");
                            var line = BrushColor(PanelToken<Brush>("EgBorderBrush"));
                            var strong = BrushColor(PanelToken<Brush>("EgBorderStrongBrush"));
                            Require(frame.ActualWidth > 0 && frame.ActualHeight >= PanelRowHeight - tolerance
                                && control.CornerRadius == inputRadius && frame.CornerRadius == inputRadius
                                && frame.BorderThickness == PanelToken<Thickness>("EgCardBorderThickness")
                                && frame.Background is AcrylicBrush glassFace && glassFace.TintColor == BrushColor(glass)
                                && frame.BorderBrush is SolidColorBrush edge
                                && (BrushColor(edge) == line || BrushColor(edge) == strong),
                                $"{control.GetType().Name}/{control.Name} 番剧筛选未保留输入玻璃、中性描边或共享尺寸");
                        }
                        else
                        {
                            RequirePanelInput(control, frame, frame.Background, frame.BorderBrush, frame.BorderThickness,
                                frame.CornerRadius, highContrast, twoTitles);
                        }
                        if (control is ComboBox combo)
                            Require(ReferenceEquals(combo.ItemContainerStyle, PanelToken<Style>("EgSelectionItemStyle")),
                                $"{control.Name} 下拉项未走 EgSelectionItemStyle");
                        break;
                    case TimePicker time:
                        var picker = PanelPart<Button>(time, "FlyoutButton");
                        var presenter = PanelPart<ContentPresenter>(picker, "ContentPresenter");
                        Require(VisualTreeHelper.GetParent(presenter) is not Grid { Background: not null },
                            "时间按钮外层重复绘制底色，圆角外会留下矩形");
                        Require(picker.CornerRadius == time.CornerRadius && presenter.CornerRadius == picker.CornerRadius,
                            $"时间选择器外壳、按钮或面板的圆角不一致 {time.CornerRadius}/{picker.CornerRadius}/{presenter.CornerRadius}，高 {presenter.ActualHeight}");
                        RequirePanelInput(time, presenter, presenter.Background, presenter.BorderBrush,
                            presenter.BorderThickness, presenter.CornerRadius, highContrast);
                        break;
                    case RadioButton radio:
                        RequirePanelRadio(radio, highContrast);
                        parts.Add($"RadioState/{radio.Name}={(radio.IsChecked == true ? "Checked" : "Unchecked")}/{(radio.IsEnabled ? "Enabled" : "Disabled")}");
                        break;
                    case CheckBox check:
                        RequirePanelCheck(check, highContrast);
                        break;
                    case ToggleSwitch toggle:
                        RequirePanelSwitch(toggle, highContrast);
                        break;
                    case Expander expander:
                        var header = PanelPart<ToggleButton>(expander, "ExpanderHeader");
                        var content = PanelPart<Border>(expander, "ExpanderContent");
                        var outline = PanelPart<Grid>(header, "ToggleButtonGrid").BorderBrush;
                        if (!highContrast)
                            Require(BrushColor(outline) == BrushColor(PanelToken<Brush>("EgBorderBrush"))
                                || BrushColor(outline) == BrushColor(PanelToken<Brush>("EgBorderStrongBrush")),
                                $"{expander.Name} 展开组的标题边线未使用应用资源 {BrushColor(outline)}");
                        // 向下展开后标题下沿与正文相接，原生模板只保留外侧的两个角。
                        var cap = expander.IsExpanded ? new CornerRadius(small.TopLeft, small.TopRight, 0, 0) : small;
                        Require(expander.CornerRadius == small && header.CornerRadius == cap && header.Background is not null
                            && content.CornerRadius == new CornerRadius(0, 0, small.BottomRight, small.BottomLeft)
                            && content.BorderBrush is not null && content.Background is not null
                            && BrushColor(content.Background) == BrushColor(expander.Background)
                            && BrushColor(content.BorderBrush) == BrushColor(expander.BorderBrush),
                            $"{control.Name} 分组标题与正文没有同步圆角（{header.CornerRadius}/{content.CornerRadius}，展开 {expander.IsExpanded}）");
                        break;
                    case InfoBar { IsOpen: true } bar:
                        RequirePanelMessage(bar, small);
                        break;
                    case ScrollViewer scroll when IsBodyScroll(scroll):
                        RequireBodyLane(scroll);
                        break;
                    // 分段控件借用 ListView 的选择模型，内部是横向按钮组，不承担正文的纵向滚动。
                    case CommunityToolkit.WinUI.Controls.Segmented modes:
                        Require(Descendants(modes).OfType<CommunityToolkit.WinUI.Controls.SegmentedItem>().Any(PanelVisible),
                            $"{modes.Name} 分段按钮尚未呈现");
                        break;
                    case CommunityToolkit.WinUI.Controls.SegmentedItem:
                        continue;
                    case ListViewBase list when ScrollViewer.GetVerticalScrollMode(list) != ScrollMode.Disabled:
                        RequireBodyLane(list);
                        break;
                    // SelectorBar 的内置水平页签也用 ItemsView，四周内距由原生页签模板管理。
                    case ItemsView view when view.Name != "PART_ItemsView":
                        RequirePanelItems(view, parts);
                        break;
                    case ListViewItem or GridViewItem:
                        var element = PanelPart<ListViewItemPresenter>(control, "Root");
                        Require(element.CornerRadius == row && control.UseSystemFocusVisuals,
                            $"{control.GetType().Name} 行模板实际圆角 {element.CornerRadius} 或键盘焦点不符");
                        break;
                    case ButtonBase action when action.Style == PanelToken<Style>("EgPanelIconButtonStyle")
                        || action.Style == PanelToken<Style>("EgPanelIconLinkStyle")
                        || action.Style == PanelToken<Style>("EgPanelLockStyle") || action.Style == PanelToken<Style>("EgPanelToolbarIconStyle"):
                        RequirePanelIcon(action);
                        break;
                    case Button close when close.Style == PanelToken<Style>("EgPanelCloseButtonStyle"):
                        RequirePanelClose(close);
                        break;
                    case ToggleButton toggle when toggle.Style == PanelToken<Style>("EgPanelTogglePickerStyle"):
                        var face = PanelPart<ContentPresenter>(toggle, "ContentPresenter");
                        Require(face.CornerRadius == inputRadius && toggle.CornerRadius == inputRadius
                            && face.BorderThickness == PanelToken<Thickness>("EgCardBorderThickness") && toggle.MinHeight == PanelRowHeight
                            && toggle.ActualHeight >= PanelRowHeight && face.Background is not null && face.BorderBrush is not null,
                            $"{toggle.Name} 展开选择器没有沿用输入几何");
                        break;
                    case Button action when action.Style == PanelToken<Style>("EgPanelToolbarButtonStyle")
                        || action.Style == PanelToken<Style>("EgPanelPickerButtonStyle") || action.Style == PanelToken<Style>("EgResourceButtonStyle"):
                        RequireDialogActionRadius(action, "EgSearchCornerRadius");
                        Require(action.MinHeight == PanelRowHeight && action.ActualHeight >= PanelRowHeight, $"{action.Name} 工具栏按钮过矮");
                        break;
                    case DropDownButton drop when drop.Style == PanelToken<Style>("EgPanelDropDownButtonStyle")
                        || drop.Style == PanelToken<Style>("EgPanelFacetButtonStyle"):
                        var inner = PanelPart<Grid>(drop, "RootGrid");
                        Require(inner.CornerRadius == drop.CornerRadius && drop.MinHeight == PanelRowHeight
                            && inner.ActualHeight >= PanelRowHeight && drop.ActualHeight >= PanelRowHeight,
                            $"{drop.Name} 下拉按钮没有使用共享高度与圆角");
                        break;
                    case Button link when link.Style == PanelToken<Style>("EgPanelLinkButtonStyle")
                        || link.Style == PanelToken<Style>("EgPanelDangerLinkStyle"):
                        RequireDialogActionRadius(link);
                        if (link.Style == PanelToken<Style>("EgPanelDangerLinkStyle")) RequireDangerAppearance(link, true);
                        Require(link.MinHeight == PanelRowHeight && link.BorderThickness == new Thickness(0),
                            $"{link.Name} 文字操作未沿用共享尺寸");
                        break;
                    case Button action when action.Style == PanelToken<Style>("EgDialogSecondaryButtonStyle")
                        || action.Style == PanelToken<Style>("EgDialogDangerButtonStyle")
                        || action.Style == PanelToken<Style>("EgDialogPrimaryButtonStyle"):
                        RequireDialogActionRadius(action);
                        if (action.Style == PanelToken<Style>("EgDialogDangerButtonStyle")) RequireDangerAppearance(action, false);
                        Require(action.MinHeight == PanelRowHeight && action.Padding == PanelToken<Thickness>("EgDialogButtonPadding"),
                            $"{action.Name} 正文操作未沿用共享尺寸");
                        break;
                    default: continue;
                }
                if (root is ContentDialog && control is Button { Name: "PrimaryButton" or "SecondaryButton" or "CloseButton" }) continue;
                parts.Add($"{control.GetType().Name}/{control.Name}={control.ActualWidth:0.#}×{control.ActualHeight:0.#}");
            }
        }
        catch (InvalidOperationException error)
        {
            throw new InvalidOperationException($"{sample} · {error.Message}", error);
        }
        File.AppendAllText(Path.Combine(_options.Paths.LogDirectory, "poster-controls.txt"),
            $"{sample} {root.ActualTheme} HC={highContrast} scale={root.XamlRoot.RasterizationScale} {string.Join(' ', parts)}\n");
    }
}
