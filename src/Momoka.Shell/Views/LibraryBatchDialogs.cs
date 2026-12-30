using Momoka.Diagnostics;
using Momoka.Emby;
using Momoka.Shell.Localization;

namespace Momoka.Shell.Views;

/// <summary>Native parameter dialogs; the caller owns server reads, identity and writes.</summary>
internal static class LibraryBatchDialogs
{
    internal static async Task<ItemBatchOptions?> PlaylistAsync(FrameworkElement owner, int count,
        IReadOnlyList<EmbyItem> playlists, CancellationToken cancellationToken)
    {
        var list = new ComboBox
        {
            Name = "BatchPlaylist",
            Header = "播放列表",
            DisplayMemberPath = "Name",
            ItemsSource = playlists,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var name = new TextBox { Name = "BatchPlaylistName", Header = "新建播放列表", PlaceholderText = "输入名称以新建" };
        var duplicates = new CheckBox { Name = "BatchPlaylistSkipDuplicates", Content = "跳过重复条目", IsChecked = true };
        var panel = new StackPanel { Spacing = (double)Application.Current.Resources["EgSpaceM"] };
        DialogControls.Apply(panel);
        panel.Children.Add(new TextBlock { Text = $"将所选 {count} 项添加到已有播放列表，或新建播放列表。", Style = (Style)Application.Current.Resources["EgPanelHintStyle"] });
        if (playlists.Count > 0) panel.Children.Add(list);
        panel.Children.Add(name);
        panel.Children.Add(duplicates);
        var dialog = Create(owner, "添加到播放列表", "添加", panel);
        var updating = false;
        void Validate()
        {
            duplicates.Visibility = Show(string.IsNullOrWhiteSpace(name.Text));
            dialog.IsPrimaryButtonEnabled = list.SelectedItem is EmbyItem || !string.IsNullOrWhiteSpace(name.Text);
        }
        list.SelectionChanged += (_, _) =>
        {
            if (updating) return;
            updating = true;
            if (list.SelectedItem is not null) name.Text = "";
            updating = false;
            Validate();
        };
        name.TextChanged += (_, _) =>
        {
            if (updating) return;
            updating = true;
            if (!string.IsNullOrWhiteSpace(name.Text)) list.SelectedItem = null;
            updating = false;
            Validate();
        };
        Validate();
        using var registration = CancelDialog(owner, dialog, cancellationToken);
        if (cancellationToken.IsCancellationRequested || await dialog.ShowAsync() != ContentDialogResult.Primary
            || cancellationToken.IsCancellationRequested) return null;
        return list.SelectedItem is EmbyItem chosen
            ? new(PlaylistId: chosen.Id, SkipPlaylistDuplicates: duplicates.IsChecked == true)
            : new(NewPlaylistName: name.Text.Trim());
    }

    internal static async Task<EmbyConversionSelection?> ConvertAsync(FrameworkElement owner, int count,
        EmbyConversionOptions initial, Func<string, CancellationToken, Task<EmbyConversionOptions>> read,
        CancellationToken cancellationToken)
    {
        var targets = Picker("BatchConversionTarget", "转换为");
        var profiles = Picker("BatchConversionProfile", "配置");
        var qualities = Picker("BatchConversionQuality", "质量");
        targets.ItemsSource = initial.Targets;
        var container = Choices("BatchConversionContainer", "容器", "mkv", "mp4", "ts");
        var video = Choices("BatchConversionVideo", "视频编码", "h264", "hevc", "h264,hevc", "hevc,h264");
        var audio = Choices("BatchConversionAudio", "音频编码", "aac", "mp3", "aac,mp3", "aac,mp3,ac3");
        var bitrate = new NumberBox
        {
            Name = "BatchConversionBitrate",
            Header = UiText.Translate("码率（Mbps）"),
            Minimum = 0.1,
            Maximum = 2000,
            SmallChange = 0.1,
            Value = 8
        };
        var limit = new NumberBox
        {
            Name = "BatchConversionLimit",
            Header = UiText.Translate("项目限制"),
            PlaceholderText = UiText.Translate("留空表示不限"),
            Minimum = 1,
            Maximum = int.MaxValue,
            SmallChange = 1
        };
        var unwatched = new CheckBox
        {
            Name = "BatchConversionUnwatched",
            Content = UiText.Translate("仅转换未观看的视频")
        };
        var newContent = new ToggleSwitch
        {
            Name = "BatchConversionNewContent",
            Header = UiText.Translate("自动转换新内容"),
            OnContent = "",
            OffContent = ""
        };
        var newContentHint = Hint("添加到此文件夹的新内容将会被自动转换。");
        var limitHint = Hint("可选。设置将要转换的项目数量限制。");
        var description = Hint("");
        description.Name = "BatchConversionProfileDescription";
        var qualityDescription = Hint("");
        qualityDescription.Name = "BatchConversionQualityDescription";
        var status = Hint("");
        status.Name = "BatchConversionStatus";
        AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var retry = new Button
        {
            Name = "BatchConversionRetry",
            Content = UiText.Translate("重试"),
            Visibility = Visibility.Collapsed
        };
        var custom = new StackPanel { Spacing = (double)Application.Current.Resources["EgSpaceM"] };
        foreach (var control in new[] { container, video, audio }) custom.Children.Add(control);
        var panel = new StackPanel { Spacing = (double)Application.Current.Resources["EgSpaceM"] };
        DialogControls.Apply(panel);
        panel.Children.Add(Hint(UiText.Format("为所选 {0} 项创建转换任务，由服务器在后台处理。", count)));
        foreach (var control in new FrameworkElement[]
                 { targets, profiles, description, custom, qualities, qualityDescription, bitrate, unwatched,
                     newContent, newContentHint, limit, limitHint, status, retry })
            panel.Children.Add(control);
        // The bare label “转换” names the server's Conversions section. Use the menu verb here.
        var convert = UiText.Translate("转换…").TrimEnd('…');
        var dialog = Create(owner, convert, convert, panel);
        AutomationProperties.SetAutomationId(dialog, "ItemConversionDialog");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var registration = CancelDialog(owner, dialog, cancellationToken);
        CancellationTokenSource? targetRead = null;
        EmbyConversionOptions? options = null;
        EmbyConversionSelection? selection = null;
        string? loadedTarget = null;
        var loading = false;
        var loadFailed = false;
        var generation = 0;
        var closed = false;

        bool TrySelection(out EmbyConversionSelection? value)
        {
            value = null;
            if (loading || options is null || targets.SelectedItem is not EmbyConversionTarget target
                || loadedTarget != target.Id
                || bitrate.Visibility == Visibility.Visible && (!double.IsFinite(bitrate.Value)
                    || bitrate.Value < bitrate.Minimum || bitrate.Value > bitrate.Maximum)
                || limit.Visibility == Visibility.Visible && !double.IsNaN(limit.Value)
                    && (!double.IsFinite(limit.Value) || limit.Value < 1 || limit.Value > int.MaxValue
                        || limit.Value != Math.Floor(limit.Value))) return false;
            var candidate = new EmbyConversionSelection(target.Id,
                profiles.Visibility == Visibility.Visible ? (profiles.SelectedItem as EmbyConversionProfile)?.Id : null,
                qualities.Visibility == Visibility.Visible ? (qualities.SelectedItem as EmbyConversionQuality)?.Id : null,
                bitrate.Visibility == Visibility.Visible ? checked((int)(bitrate.Value * 1_000_000)) : null,
                custom.Visibility == Visibility.Visible ? container.SelectedItem as string : null,
                custom.Visibility == Visibility.Visible ? video.SelectedItem as string : null,
                custom.Visibility == Visibility.Visible ? audio.SelectedItem as string : null,
                unwatched.Visibility == Visibility.Visible ? unwatched.IsChecked == true : null,
                newContent.Visibility == Visibility.Visible ? newContent.IsOn : null,
                limit.Visibility == Visibility.Visible && !double.IsNaN(limit.Value) ? checked((int)limit.Value) : null);
            try { EmbyConversion.Validate(options, candidate); }
            catch (InvalidOperationException)
            {
                // Selection changes can leave an incomplete form; only complete server choices enable submission.
                return false;
            }
            value = candidate;
            return true;
        }

        void Update()
        {
            var profile = profiles.SelectedItem as EmbyConversionProfile;
            var quality = qualities.SelectedItem as EmbyConversionQuality;
            bool Offers(string option) => options?.Options.Contains(option, StringComparer.Ordinal) == true;
            profiles.Visibility = Show(Offers("Profile") && options!.ProfileOptions.Count > 0);
            profiles.IsEnabled = !loading;
            custom.Visibility = Show(profiles.Visibility == Visibility.Visible && profile?.Id == "custom");
            qualities.Visibility = Show(Offers("Quality") && options!.QualityOptions.Count > 0
                && (profiles.Visibility == Visibility.Collapsed || profile?.EnableQualityOptions == true));
            qualities.IsEnabled = !loading;
            bitrate.Visibility = Show(qualities.Visibility == Visibility.Visible && quality?.Id == "custom");
            unwatched.Visibility = Show(Offers("UnwatchedOnly"));
            newContentHint.Visibility = newContent.Visibility = Show(Offers("SyncNewContent"));
            limitHint.Visibility = limit.Visibility = Show(Offers("ItemLimit"));
            description.Text = profile?.Description ?? "";
            description.Visibility = Show(profiles.Visibility == Visibility.Visible && description.Text.Length > 0);
            qualityDescription.Text = quality?.Description ?? "";
            qualityDescription.Visibility = Show(qualities.Visibility == Visibility.Visible && qualityDescription.Text.Length > 0);
            status.Visibility = Show(status.Text.Length > 0);
            retry.Visibility = Show(loadFailed);
            retry.IsEnabled = !loading && targets.SelectedItem is EmbyConversionTarget;
            dialog.IsPrimaryButtonEnabled = TrySelection(out _);
        }

        async Task LoadTargetAsync()
        {
            if (closed || lifetime.IsCancellationRequested) return;
            var version = ++generation;
            targetRead?.Cancel();
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            targetRead = request;
            options = null;
            loadedTarget = null;
            loading = false;
            loadFailed = false;
            profiles.ItemsSource = null;
            qualities.ItemsSource = null;
            if (targets.SelectedItem is not EmbyConversionTarget target) { targetRead = null; Update(); return; }
            loading = true;
            status.Text = UiText.Translate("正在读取转换选项…");
            Update();
            try
            {
                var loaded = await read(target.Id, request.Token).ConfigureAwait(true);
                if (closed || request.IsCancellationRequested || version != generation) return;
                options = loaded;
                loadedTarget = target.Id;
                profiles.ItemsSource = loaded.ProfileOptions;
                profiles.SelectedItem = loaded.ProfileOptions.FirstOrDefault(item => item.IsDefault == true)
                    ?? loaded.ProfileOptions.FirstOrDefault();
                qualities.ItemsSource = loaded.QualityOptions;
                qualities.SelectedItem = loaded.QualityOptions.FirstOrDefault(item => item.IsDefault == true)
                    ?? loaded.QualityOptions.FirstOrDefault();
                loading = false;
                status.Text = "";
                Update();
            }
            catch (OperationCanceledException) when (closed || request.IsCancellationRequested || version != generation)
            {
                // Closing the form or choosing another target makes the previous read irrelevant.
            }
            catch (Exception error)
            {
                if (closed || lifetime.IsCancellationRequested || version != generation) return;
                Log.Warn("ui", "读取转换选项失败", error);
                options = null;
                loading = false;
                loadFailed = true;
                status.Text = UiText.Translate("读取转换选项失败，请重试。");
                Update();
            }
            finally
            {
                if (ReferenceEquals(targetRead, request)) targetRead = null;
            }
        }

        targets.SelectionChanged += async (_, _) => await LoadTargetAsync();
        retry.Click += async (_, _) => await LoadTargetAsync();
        profiles.SelectionChanged += (_, _) => Update();
        qualities.SelectionChanged += (_, _) => Update();
        bitrate.ValueChanged += (_, _) => Update();
        limit.ValueChanged += (_, _) => Update();
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (TrySelection(out selection)) { dialog.IsPrimaryButtonEnabled = false; return; }
            args.Cancel = true;
            status.Text = UiText.Translate("请核对转换选项后重试。");
            Update();
        };
        dialog.Opened += (_, _) =>
        {
            if (lifetime.IsCancellationRequested) { dialog.Hide(); return; }
            targets.SelectedIndex = initial.Targets.Count == 0 ? -1 : 0;
        };
        dialog.Closed += (_, _) => { closed = true; lifetime.Cancel(); };
        status.Text = initial.Targets.Count == 0 ? UiText.Translate("服务器没有提供可用的转换目标。") : "";
        Update();
        try
        {
            if (cancellationToken.IsCancellationRequested || await dialog.ShowAsync() != ContentDialogResult.Primary
                || cancellationToken.IsCancellationRequested) return null;
            return selection;
        }
        finally
        {
            closed = true;
            lifetime.Cancel();
        }
    }

    private static ContentDialog Create(FrameworkElement owner, string title, string primary, FrameworkElement content)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = owner.XamlRoot,
            Title = title,
            PrimaryButtonText = primary,
            CloseButtonText = UiText.Translate("取消"),
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = ThemeHost.Current.IsDark ? ElementTheme.Dark : ElementTheme.Light,
            Style = (Style)Application.Current.Resources["EgPosterDialogStyle"],
            Content = new ScrollViewer
            {
                Padding = DialogControls.ScrollBarLane,
                Content = content,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                MaxHeight = 480
            }
        };
        dialog.Resources["ContentDialogMaxWidth"] = 520d;
        return dialog;
    }

    private static TextBlock Hint(string text) => new()
    {
        Text = UiText.Translate(text),
        Style = (Style)Application.Current.Resources["EgPanelHintStyle"]
    };

    private static ComboBox Picker(string name, string header) => new()
    {
        Name = name,
        Header = UiText.Translate(header),
        DisplayMemberPath = "Name",
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private static ComboBox Choices(string name, string header, params string[] choices) => new()
    {
        Name = name,
        Header = UiText.Translate(header),
        ItemsSource = choices,
        SelectedIndex = 0,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    internal static CancellationTokenRegistration CancelDialog(FrameworkElement owner, ContentDialog dialog, CancellationToken token)
    {
        var dispatcher = owner.DispatcherQueue;
        return token.Register(() =>
        {
            if (dispatcher.HasThreadAccess) dialog.Hide();
            else dispatcher.TryEnqueue(() => dialog.Hide());
        });
    }
}
