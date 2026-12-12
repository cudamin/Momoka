namespace Momoka.Tests;

/// <summary>保留既有专项入口、兼容参数，以及需要传入程序集、路径或原生环境的命令。</summary>
internal static class TestFixtureCommands
{
    internal static int? TryRun(string[] args)
    {
        if (args is [var name] && RegistrationFixtures.TryGetValue(name, out var fixture))
        {
            if (fixture.Utf8) Console.OutputEncoding = System.Text.Encoding.UTF8;
            foreach (var register in fixture.Register) register();
            return TestHarness.Run();
        }

        if (args is ["fnnas-layout-vm-fixture", var layoutShell, var layoutRoot])
            return FnNasLibraryDisplayViewTests.Run(layoutShell, layoutRoot);
        if (args is ["playback-http-native-probe", var probeDll])
            return PlaybackHttpNativeProbe.Run(probeDll);
        if (args is ["moviepilot-subscription-history-fixture", var historyShell, var historyRoot])
            return MoviePilotSubscriptionHistoryViewTests.Run(historyShell, historyRoot);
        if (args is ["fnnas-detail-vm-fixture", var fnNasShell, var fnNasRoot])
            return FnNasDetailViewTests.Run(fnNasShell, fnNasRoot);
        if (args is ["font-fill-recovery-fixture", var fontShell, var fontRoot])
            return FontFillRecoveryTests.Run(fontShell, fontRoot);
        if (args is ["review-foundation-vm-fixture", var foundationShell, var foundationRoot])
            return ReviewFoundationTests.RunViews(foundationShell, foundationRoot);
        if (args is ["jellyfin-latest-shelf-fixture", var latestShell, var latestRoot])
            return JellyfinLatestShelfTests.Run(latestShell, latestRoot);
        if (args is ["signin-server-binding-fixture", var bindingShell, var bindingRoot])
            return SignInServerBindingTests.Run(bindingShell, bindingRoot);
        if (MpvProcessTests.IsChild(args)) return MpvProcessTests.RunChildAsync(args).GetAwaiter().GetResult();
        if (args is ["selfcheck-mutex-fixture", var source, var target])
            return SelfCheckTests.RunMutexChild(source, target);
        if (args is ["test-harness-fixture", var scenario])
            return TestHarnessTests.RunChild(scenario);
        if (args is ["activation-listener-fixture", var activationScenario])
            return ActivationListenerTests.RunChild(activationScenario);
        if (args is ["scrobbling-dom-scripts", var output])
        {
            File.WriteAllText(output, System.Text.Json.JsonSerializer.Serialize(new
            {
                LoginState = Momoka.Scrobbling.DoubanProtocol.LoginStateScript,
                Metadata = Momoka.Scrobbling.DoubanProtocol.PrepareScript(8, "fixture-nonce"),
                Search = Momoka.Scrobbling.DoubanProtocol.SearchScript("测试作品", "fixture-nonce"),
                CompleteSearch = Momoka.Scrobbling.DoubanProtocol.SearchScript("测试作品", "fixture-nonce", requireComplete: true),
                PrepareDoing = Momoka.Scrobbling.DoubanProtocol.PrepareMarkScript(8, false, "fixture-nonce"),
                PrepareDone = Momoka.Scrobbling.DoubanProtocol.PrepareMarkScript(8, true, "fixture-nonce"),
                Commit = Momoka.Scrobbling.DoubanProtocol.CommitScript("fixture-nonce")
            }));
            return 0;
        }
        if (args is ["startup-state-contract-fixture", var startupShell, var startupRoot])
            return StartupStateContractTests.Run(startupShell, startupRoot);
        if (args is ["startup-state-contract-fixture", var startupCompatShell, var startupCompatRoot, "desired-invariants"])
            return StartupStateContractTests.Run(startupCompatShell, startupCompatRoot);
        if (args is ["startup-reapply-notice-fixture", var reapplyShell, var reapplyRoot])
            return StartupReapplyNoticeTests.Run(reapplyShell, reapplyRoot);
        if (args is ["startup-reapply-notice-fixture", var reapplyCompatShell, var reapplyCompatRoot, "desired-invariants"])
            return StartupReapplyNoticeTests.Run(reapplyCompatShell, reapplyCompatRoot);
        if (args is ["settings-search-fixture", var searchShell, var searchRoot])
            return SettingsSearchTests.Run(searchShell, searchRoot);
        if (args is ["settings-page-state-fixture", var shellAssembly, var sourceRoot])
            return SettingsPageStateTests.Run(shellAssembly, sourceRoot);
        if (args is ["settings-applicability-fixture", var applicabilityShell, var applicabilityRoot])
            return SettingsApplicabilityTests.Run(applicabilityShell, applicabilityRoot);
        if (args is ["library-resume-paging-fixture", var resumeShell, var resumeRoot])
            return LibraryResumePagingTests.Run(resumeShell, resumeRoot);
        if (args is ["library-deep-return-fixture", var deepShell, var deepRoot])
            return LibraryDeepReturnTests.Run(deepShell, deepRoot);
        if (args is ["home-performance-fixture", var homeShell, var homeRoot])
            return HomePerformanceTests.Run(homeShell, homeRoot);
        if (args is ["home-library-cover-fixture", var coverShell, var coverRoot])
            return HomeLibraryCoverTests.Run(coverShell, coverRoot);
        if (args is ["detail-deferred-cards-fixture", var detailShell, var detailRoot])
            return DetailDeferredCardsTests.Run(detailShell, detailRoot);
        if (args is ["library-favorite-source-fixture", var favoriteShell, var favoriteRoot])
            return LibraryFavoriteSourceTests.Run(favoriteShell, favoriteRoot);
        if (args is ["settings-screenshot-restore-fixture", var screenshotShell, var screenshotRoot])
            return SettingsScreenshotRestoreTests.Run(screenshotShell, screenshotRoot);
        if (args is ["settings-screenshot-restore-fixture", var screenshotCompatShell, var screenshotCompatRoot, "desired-invariants"])
            return SettingsScreenshotRestoreTests.Run(screenshotCompatShell, screenshotCompatRoot);
        if (args is ["fnnas-library-editor-fixture", var editorShell, var editorRoot])
            return FnNasLibraryEditorTests.Run(editorShell, editorRoot);
        if (args is ["fnnas-user-state-fixture", var stateShell, var stateRoot])
            return FnNasUserStateWriteTests.Run(stateShell, stateRoot);
        if (args is ["player-track-readback-fixture", var trackShell, var trackRoot])
            return PlayerVolumeGestureTests.RunTracks(trackShell, trackRoot);
        if (args is ["player-volume-gesture-fixture", var volumeShell, var volumeRoot])
            return PlayerVolumeGestureTests.Run(volumeShell, volumeRoot);
        if (args is ["svp-pipe-child", var svpPipe]) return SvpRuntimeTests.RunPipeChild(svpPipe);
        if (args is ["svp-native-fixture", var svpNative]) return SvpRuntimeTests.RunNative(svpNative);
        if (args is ["video-sync-review-fixture", var videoShell, var videoRoot])
            return SettingsApplicabilityTests.Run(videoShell, videoRoot, videoOnly: true);
        if (args is ["fnnas-removal-vm-fixture", var fnRemovalShell, var fnRemovalRoot])
            return FnNasRemovedFilesViewTests.Run(fnRemovalShell, fnRemovalRoot);
        if (args is ["plex-library-vm-fixture", var plexLibraryShell, var plexLibraryRoot])
            return PlexLibraryViewTests.Run(plexLibraryShell, plexLibraryRoot);
        if (args is ["plex-multipart-native-fixture", var plexNative])
            return PlexMultipartNativeTests.Run(plexNative);
        if (args is ["plex-multipart-http-native-fixture", var plexHttpNative])
            return PlexMultipartHttpNativeTests.Run(plexHttpNative);
        if (args is ["detail-subject-removal-fixture", var removalShell, var removalRoot])
            return DetailSubjectRemovalTests.Run(removalShell, removalRoot);
        if (args is ["detail-action-readiness-fixture", var readinessShell, var readinessRoot])
            return DetailActionReadinessTests.Run(readinessShell, readinessRoot);
        if (args is ["marked-watched-source-fixture"])
            return MarkedWatchedSourceTests.Run();
        if (args is ["moviepilot-episode-group-playback-fixture"])
            return MoviePilotEpisodeGroupPlaybackTests.Run();
        if (args is ["moviepilot-subscription-page-state-fixture", var subscriptionShell, var subscriptionRoot])
            return MoviePilotSubscriptionPageStateTests.Run(subscriptionShell, subscriptionRoot);
        return null;
    }

    // 保留这些别名原有的组顺序和输出编码。
    private static readonly Dictionary<string, (bool Utf8, Action[] Register)> RegistrationFixtures = new(StringComparer.Ordinal)
    {
        ["update-check-fixture"] = (Utf8: false, Register: [UpdateTests.Register]),
        ["timeline-fixture"] = (Utf8: true, Register: [TimelineParityTests.Register, AgreementsTests.Register]),
        ["legacy-local-media-archive-fixture"] = (Utf8: false, Register: [LegacyLocalMediaArchiveTests.Register]),
        ["removed-local-media-fixture"] = (Utf8: false, Register: [RemovedLocalMediaTests.Register]),
        ["ui-language-fixture"] = (Utf8: false, Register: [UiLanguageTests.Register]),
        ["standalone-probe-contract-fixture"] = (Utf8: false, Register: [StartupArgsTests.Register, LogProbeArtifactsTests.Register]),
        ["motion-probe-fixture"] = (Utf8: false, Register:
        [
            StartupArgsTests.Register,
            ScreenTests.Register,
            MotionProbeEvidenceTests.Register,
            CompositionProbePixelsTests.Register,
            ProbeEvidenceTests.Register,
        ]),
        ["system-theme-fixture"] = (Utf8: false, Register:
        [
            ThemeTests.Register,
            SystemThemeSettingsTests.Register,
            InputControlThemeTests.Register,
            InputFocusThemeTests.Register,
        ]),
        ["remote-image-search-fixture"] = (Utf8: false, Register: [RemoteImageSearchTests.Register]),
        ["hover-preview-fixture"] = (Utf8: false, Register:
        [
            CardPreviewTextTests.Register,
            CardPreviewPlacementTests.Register,
            PreviewHeadingPlacementTests.Register,
        ]),
        ["plex-container-fixture"] = (Utf8: false, Register: [PlexContainerTests.Register]),
        ["music-fixture"] = (Utf8: false, Register: [MusicTests.Register, MusicLyricsTests.Register]),
        ["music-volume-fixture"] = (Utf8: false, Register: [MusicTests.Register, MusicPlaybackTests.Register]),
        ["fnmusic-fixture"] = (Utf8: false, Register: [FnMusicTests.Register]),
        ["music-playback-fixture"] = (Utf8: false, Register: [MusicPlaybackTests.Register]),
        ["media-session-fixture"] = (Utf8: false, Register: [MediaSessionTests.Register]),
        ["browse-identity-fixture"] = (Utf8: false, Register:
        [
            AggregateQueryTests.Register,
            HomeLayoutTests.Register,
            RemovedMediaTests.Register,
            HiddenWatchedMediaTests.Register,
            EpisodeRemovalTests.Register,
        ]),
        ["fnnas-layout-fixture"] = (Utf8: false, Register: [FnNasLibraryDisplayTests.Register]),
        ["native-menu-fixture"] = (Utf8: true, Register:
        [
            ShortcutTests.Register,
            PlaybackTests.Register,
            InlineSwitchTests.Register,
            MpvUiTests.Register,
            VideoOutputTests.Register,
            SvpTests.Register,
        ]),
        ["trailer-fixture"] = (Utf8: true, Register: [ItemTrailerTests.Register]),
        ["extras-fixture"] = (Utf8: true, Register: [ItemExtraTests.Register]),
        ["playback-http-fixture"] = (Utf8: false, Register:
        [
            PlaybackHttpTransportTests.Register,
            MpvProcessTests.Register,
            MpvCustomConfigTests.Register,
            InlineSwitchTests.Register,
        ]),
        ["moviepilot-subscription-fixture"] = (Utf8: true, Register:
        [
            MoviePilotSubscriptionTests.Register,
            MoviePilotLibraryArtworkTests.Register,
            MoviePilotSubscriptionWallTests.Register,
            MoviePilotPopularTests.Register,
            MoviePilotSubscriptionExecutionTests.Register,
            MoviePilotSubscriptionLogsTests.Register,
            MoviePilotSubscriptionActivityTests.Register,
            MoviePilotAiRecommendTests.Register,
            NeutralFeedbackTests.Register,
            AgreementsTests.Register,
        ]),
        ["moviepilot-subscription-logs-fixture"] = (Utf8: true, Register: [MoviePilotSubscriptionLogsTests.Register]),
        ["fnnas-detail-fixture"] = (Utf8: true, Register: [FnNasMediaTests.Register]),
        ["episode-display-fixture"] = (Utf8: false, Register: [EpisodeDisplayTests.Register, DetailLayoutTests.Register]),
        ["external-subtitle-selection-fixture"] = (Utf8: false, Register:
        [
            ExternalSubtitleSelectionTests.Register,
            PlaybackTrackStateTests.Register,
            R10ReportingTests.Register,
            PlaybackLifecycleTests.Register,
        ]),
        ["review-playback-reporting-fixture"] = (Utf8: false, Register: [R10ReportingTests.Register, PlaybackLifecycleTests.Register]),
        ["review-foundation-core-fixture"] = (Utf8: false, Register: [ReviewFoundationTests.RegisterCore, SessionTests.Register]),
        ["home-carousel-fixture"] = (Utf8: false, Register: [HomeCarouselTests.Register, CarouselAmbientTests.Register, GaussianBackdropTests.Register]),
        ["page-scroll-chrome-fixture"] = (Utf8: false, Register:
        [
            PageScrollChromeTests.Register,
            HomeChromeTests.Register,
            SettingsLayoutTests.Register,
            AcrylicControlsTests.Register,
        ]),
        ["home-chrome-fixture"] = (Utf8: false, Register: [HomeChromeTests.Register]),
        ["verification-harness-fixture"] = (Utf8: false, Register: [TestHarnessTests.Register, TestEntryPointTests.Register, StubTransportTests.Register]),
        ["signin-server-binding-core-fixture"] = (Utf8: false, Register: [SignInServerBindingTests.RegisterCore]),
        ["jellyfin-subtitle-upload-fixture"] = (Utf8: false, Register: [JellyfinSubtitleUploadTests.Register]),
        ["subtitle-target-fixture"] = (Utf8: false, Register:
        [
            SubtitleManagementTests.Register,
            SubtitleTargetTests.Register,
            JellyfinSubtitleUploadTests.Register,
            ItemActionTests.Register,
            JellyfinProtocolTests.Register,
        ]),
        ["moviepilot-cookie-ownership-fixture"] = (Utf8: false, Register:
        [
            MoviePilotCookieOwnershipTests.Register,
            MoviePilotImageConcurrencyTests.Register,
        ]),
        ["moviepilot-boundary-fixture"] = (Utf8: false, Register: [MoviePilotSafetyTests.Register, AniBtIntegrationTests.Register]),
        ["episode-removal-fixture"] = (Utf8: false, Register: [EpisodeRemovalTests.Register]),
        ["detail-customization-fixture"] = (Utf8: false, Register:
        [
            MicaMaterialTests.Register,
            DetailLayoutTests.Register,
            AppearanceColorSettingsTests.Register,
            GaussianBackdropTests.Register,
            SettingsLayoutTests.Register,
        ]),
        ["toolbar-icon-fixture"] = (Utf8: false, Register: [ToolbarIconTests.Register, ShellChromeTests.Register]),
        ["account-menu-fixture"] = (Utf8: false, Register: [AccountMenuTests.Register]),
        ["media-source-size-fixture"] = (Utf8: true, Register: [MediaSourceSizeTests.Register]),
        ["artwork-preview-fixture"] = (Utf8: true, Register: [ArtworkPreviewTests.Register]),
        ["navigation-timing-fixture"] = (Utf8: true, Register: [NavigationTimingTests.Register]),
        ["performance-probe-fixture"] = (Utf8: true, Register: [StartupArgsTests.Register, PerformanceProbeRulesTests.Register]),
        ["input-focus-fixture"] = (Utf8: true, Register: [InputFocusThemeTests.Register, NeutralFeedbackTests.Register]),
        ["acrylic-controls-fixture"] = (Utf8: true, Register: [AcrylicControlsTests.Register]),
        ["input-theme-fixture"] = (Utf8: true, Register: [InputControlThemeTests.Register]),
        ["moviepilot-media-management-fixture"] = (Utf8: false, Register: [MoviePilotMediaManagementTests.Register]),
        ["composition-readiness-fixture"] = (Utf8: true, Register:
        [
            CompositionPositionReadinessTests.Register,
            CompositionProbePixelsTests.Register,
            ProbeEvidenceTests.Register,
            CompactImagesProbeTests.Register,
        ]),
        ["settings-storage-fixture"] = (Utf8: true, Register:
        [
            SettingsTests.Register,
            LegacyLocalMediaArchiveTests.Register,
            RemovedLocalMediaTests.Register,
        ]),
        ["scrobbling-fixture"] = (Utf8: true, Register:
        [
            ScrobblingSettingsTests.Register,
            ScrobblingServiceTests.Register,
            ScrobblingPlaybackTests.Register,
            ScrobblingBangumiTests.Register,
            MoviePilotScrobblingTests.Register,
        ]),
        ["proxy-fixture"] = (Utf8: true, Register: [ProxySettingsTests.Register]),
        ["device-header-fixture"] = (Utf8: true, Register: [DeviceHeaderTransmissionTests.Register]),
        ["danmaku-fixture"] = (Utf8: true, Register: [DanmakuTests.Register]),
        ["mpv-ui-fixture"] = (Utf8: true, Register: [MpvUiTests.Register]),
        ["selfcheck-layout-fixture"] = (Utf8: true, Register: [SelfCheckLayoutRulesTests.Register]),
        ["home-library-cover-fixture"] = (Utf8: false, Register: [HomeLibraryCoverTests.Register]),
        ["budget-cache-fixture"] = (Utf8: false, Register: [BudgetCacheTests.Register]),
        ["subtitle-forced-only-fixture"] = (Utf8: true, Register: [SubtitleForcedOnlyTests.Register]),
        ["svp-fixture"] = (Utf8: true, Register: [SvpTests.Register, SvpRuntimeTests.Register]),
        ["playback-review-fixture"] = (Utf8: false, Register: [PlaybackTests.Register, SubtitleBehaviorTests.Register]),
        ["playback-remainder-core-fixture"] = (Utf8: false, Register:
        [
            MpvCustomConfigTests.Register,
            SubtitleBehaviorTests.Register,
            FileOptionBatchTests.Register,
        ]),
        ["audio-output-fixture"] = (Utf8: true, Register: [AudioOutputTests.Register]),
        ["selfcheck-output-isolation-fixture"] = (Utf8: true, Register: [SelfCheckTests.Register, SelfCheckOutputIsolationTests.Register]),
        ["http-download-error-fixture"] = (Utf8: true, Register:
        [
            HttpDownloadErrorTests.Register,
            DownloadCollisionTests.Register,
            HttpDeadlineTests.Register,
            HttpDiagnosticsTests.Register,
        ]),
        ["restore-identity-fixture"] = (Utf8: true, Register: [RestoreIdentityR003Tests.Register]),
        ["moviepilot-calendar-fixture"] = (Utf8: true, Register: [MoviePilotCalendarTests.Register]),
        ["anibt-calendar-fixture"] = (Utf8: true, Register: [AniBtCalendarTests.Register]),
        ["bangumi-rating-fixture"] = (Utf8: true, Register: [BangumiRatingTests.Register]),
        ["moviepilot-client-features-fixture"] = (Utf8: false, Register: [MoviePilotTwoFactorTests.Register, MoviePilotSubtitleQueryTests.Register]),
        ["moviepilot-login-redirect-fixture"] = (Utf8: true, Register: [MoviePilotLoginRedirectTests.Register]),
        ["fnnas-removal-fixture"] = (Utf8: true, Register: [FnNasProtocolTests.RegisterLibraryRemoval, FnNasLibraryRemovalServiceTests.Register]),
        ["fnnas-protocol-fixture"] = (Utf8: true, Register:
        [
            FnNasProtocolTests.Register,
            FnNasLibraryInputTests.Register,
            FnNasUserStateWriteTests.Register,
            FnNasMediaTests.Register,
        ]),
        ["server-playlist-fixture"] = (Utf8: false, Register: [ServerPlaylistTests.Register, ItemMenuTests.Register]),
        ["item-batch-fixture"] = (Utf8: false, Register: [ItemBatchTests.Register, ItemBatchPlaybackTests.Register]),
        ["plex-protocol-fixture"] = (Utf8: true, Register: [PlexProtocolTests.Register, PlexMediaTests.Register]),
        ["deep-browse-protocol-fixture"] = (Utf8: true, Register: [DeepBrowseProtocolTests.Register]),
        ["plex-login-fixture"] = (Utf8: true, Register: [PlexV2LoginTests.Register]),
        ["realtime-handshake-fixture"] = (Utf8: true, Register: [EmbyRealtimeTests.Register]),
        ["emby-metadata-fixture"] = (Utf8: true, Register: [EmbyMetadataEditorTests.Register, DialogChromeTests.Register]),
        ["metadata-date-fixture"] = (Utf8: true, Register: [ItemMetadataDateTests.Register]),
        ["anibt-receipt-state-fixture"] = (Utf8: true, Register: [AniBtReceiptStateTests.Register]),
        ["moviepilot-series-transfer-fixture"] = (Utf8: false, Register:
        [
            MoviePilotSeriesTransferTests.Register,
            MoviePilotTransferHistoryViewTests.Register,
            MoviePilotTransferTests.Register,
            MoviePilotAuditTests.Register,
            MoviePilotTransferSubmissionTests.Register,
        ]),
        ["moviepilot-transfer-submission-fixture"] = (Utf8: true, Register: [MoviePilotTransferSubmissionTests.Register]),
    };
}
