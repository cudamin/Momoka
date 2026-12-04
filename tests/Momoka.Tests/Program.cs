namespace Momoka.Tests;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args is ["ui-language-fixture"])
        {
            UiLanguageTests.Register();
            return TestHarness.Run();
        }
        if (args is ["standalone-probe-contract-fixture"])
        {
            StartupArgsTests.Register();
            LogProbeArtifactsTests.Register();
            return TestHarness.Run();
        }
        if (args is ["motion-probe-fixture"])
        {
            StartupArgsTests.Register();
            ScreenTests.Register();
            MotionProbeEvidenceTests.Register();
            CompositionProbePixelsTests.Register();
            ProbeEvidenceTests.Register();
            return TestHarness.Run();
        }
        if (args is ["system-theme-fixture"])
        {
            ThemeTests.Register();
            SystemThemeSettingsTests.Register();
            InputControlThemeTests.Register();
            InputFocusThemeTests.Register();
            return TestHarness.Run();
        }
        if (args is ["local-media-layout-fixture"])
        {
            LocalMediaLayoutTests.Register();
            SettingsLayoutTests.Register();
            AgreementsTests.Register();
            return TestHarness.Run();
        }
        if (args is ["remote-image-search-fixture"])
        {
            RemoteImageSearchTests.Register();
            return TestHarness.Run();
        }
        if (args is ["hover-preview-fixture"])
        {
            CardPreviewTextTests.Register();
            CardPreviewPlacementTests.Register();
            PreviewHeadingPlacementTests.Register();
            return TestHarness.Run();
        }
        if (args is ["plex-container-fixture"])
        {
            PlexContainerTests.Register();
            return TestHarness.Run();
        }
        if (args is ["music-fixture"])
        {
            MusicTests.Register();
            MusicLyricsTests.Register();
            return TestHarness.Run();
        }
        if (args is ["fnmusic-fixture"])
        {
            FnMusicTests.Register();
            return TestHarness.Run();
        }
        if (args is ["music-playback-fixture"])
        {
            MusicPlaybackTests.Register();
            return TestHarness.Run();
        }
        if (args is ["media-session-fixture"])
        {
            MediaSessionTests.Register();
            return TestHarness.Run();
        }
        if (args is ["browse-identity-fixture"])
        {
            AggregateQueryTests.Register();
            HomeLayoutTests.Register();
            RemovedMediaTests.Register();
            HiddenWatchedMediaTests.Register();
            EpisodeRemovalTests.Register();
            return TestHarness.Run();
        }
        if (args is ["fnnas-layout-vm-fixture", var layoutShell, var layoutRoot])
            return FnNasLibraryDisplayViewTests.Run(layoutShell, layoutRoot);
        if (args is ["fnnas-layout-fixture"])
        {
            FnNasLibraryDisplayTests.Register();
            return TestHarness.Run();
        }
        if (args is ["native-menu-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            ShortcutTests.Register();
            PlaybackTests.Register();
            InlineSwitchTests.Register();
            MpvUiTests.Register();
            VideoOutputTests.Register();
            SvpTests.Register();
            return TestHarness.Run();
        }
        if (args is ["local-media-settings-fixture"])
        {
            LocalMediaSettingsTests.Register();
            return TestHarness.Run();
        }
        if (args is ["local-media-vm-fixture", var localMediaShell, var localMediaRoot])
            return LocalMediaViewModelTests.Run(localMediaShell, localMediaRoot);
        if (args is ["local-library-coordinator-fixture", var libraryShell, var libraryRoot])
            return LocalLibraryCoordinatorTests.Run(libraryShell, libraryRoot);
        if (args is ["local-media-fixture"])
        {
            LocalMediaSettingsTests.Register();
            LocalMediaTests.Register();
            LocalMediaMonitorTests.Register();
            LocalLibraryHomeTests.Register();
            LocalLibraryArtworkTests.Register();
            LocalLibraryBrowseTests.Register();
            MoviePilotLocalMediaTests.Register();
            TmdbLocalMediaTests.Register();
            return TestHarness.Run();
        }
        if (args is ["trailer-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            ItemTrailerTests.Register();
            return TestHarness.Run();
        }
        if (args is ["extras-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            ItemExtraTests.Register();
            return TestHarness.Run();
        }
        if (args is ["playback-http-native-probe", var probeDll])
            return PlaybackHttpNativeProbe.Run(probeDll);
        if (args is ["playback-http-fixture"])
        {
            PlaybackHttpTransportTests.Register();
            MpvProcessTests.Register();
            MpvCustomConfigTests.Register();
            InlineSwitchTests.Register();
            return TestHarness.Run();
        }
        if (args is ["moviepilot-subscription-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            MoviePilotSubscriptionTests.Register();
            MoviePilotLibraryArtworkTests.Register();
            MoviePilotSubscriptionWallTests.Register();
            MoviePilotPopularTests.Register();
            MoviePilotSubscriptionExecutionTests.Register();
            MoviePilotSubscriptionLogsTests.Register();
            MoviePilotSubscriptionActivityTests.Register();
            MoviePilotAiRecommendTests.Register();
            NeutralFeedbackTests.Register();
            AgreementsTests.Register();
            return TestHarness.Run();
        }
        if (args is ["moviepilot-subscription-logs-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            MoviePilotSubscriptionLogsTests.Register();
            return TestHarness.Run();
        }
        if (args is ["moviepilot-subscription-history-fixture", var historyShell, var historyRoot])
            return MoviePilotSubscriptionHistoryViewTests.Run(historyShell, historyRoot);
        if (args is ["fnnas-detail-vm-fixture", var fnNasShell, var fnNasRoot])
            return FnNasDetailViewTests.Run(fnNasShell, fnNasRoot);
        if (args is ["fnnas-detail-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            FnNasMediaTests.Register();
            return TestHarness.Run();
        }
        if (args is ["episode-display-fixture"])
        {
            EpisodeDisplayTests.Register();
            DetailLayoutTests.Register();
            return TestHarness.Run();
        }
        if (args is ["font-fill-recovery-fixture", var fontShell, var fontRoot])
            return FontFillRecoveryTests.Run(fontShell, fontRoot);
        if (args is ["external-subtitle-selection-fixture"])
        {
            ExternalSubtitleSelectionTests.Register();
            PlaybackTrackStateTests.Register();
            R10ReportingTests.Register();
            PlaybackLifecycleTests.Register();
            return TestHarness.Run();
        }
        if (args is ["review-playback-reporting-fixture"])
        {
            R10ReportingTests.Register();
            PlaybackLifecycleTests.Register();
            return TestHarness.Run();
        }
        if (args is ["review-foundation-core-fixture"])
        {
            ReviewFoundationTests.RegisterCore();
            SessionTests.Register();
            return TestHarness.Run();
        }
        if (args is ["review-foundation-vm-fixture", var foundationShell, var foundationRoot])
            return ReviewFoundationTests.RunViews(foundationShell, foundationRoot);
        if (args is ["jellyfin-latest-shelf-fixture", var latestShell, var latestRoot])
            return JellyfinLatestShelfTests.Run(latestShell, latestRoot);
        if (args is ["home-carousel-fixture"])
        {
            HomeCarouselTests.Register();
            CarouselAmbientTests.Register();
            GaussianBackdropTests.Register();
            return TestHarness.Run();
        }
        if (args is ["page-scroll-chrome-fixture"])
        {
            PageScrollChromeTests.Register();
            HomeChromeTests.Register();
            SettingsLayoutTests.Register();
            AcrylicControlsTests.Register();
            return TestHarness.Run();
        }
        if (args is ["home-chrome-fixture"])
        {
            HomeChromeTests.Register();
            return TestHarness.Run();
        }
        if (args is ["verification-harness-fixture"])
        {
            TestHarnessTests.Register();
            TestEntryPointTests.Register();
            StubTransportTests.Register();
            return TestHarness.Run();
        }
        if (args is ["signin-server-binding-fixture", var bindingShell, var bindingRoot])
            return SignInServerBindingTests.Run(bindingShell, bindingRoot);
        if (args is ["signin-server-binding-core-fixture"])
        {
            SignInServerBindingTests.RegisterCore();
            return TestHarness.Run();
        }
        if (args is ["jellyfin-subtitle-upload-fixture"])
        {
            JellyfinSubtitleUploadTests.Register();
            return TestHarness.Run();
        }
        if (args is ["subtitle-target-fixture"])
        {
            SubtitleManagementTests.Register();
            SubtitleTargetTests.Register();
            JellyfinSubtitleUploadTests.Register();
            ItemActionTests.Register();
            JellyfinProtocolTests.Register();
            return TestHarness.Run();
        }
        if (args is ["moviepilot-cookie-ownership-fixture"])
        {
            MoviePilotCookieOwnershipTests.Register();
            MoviePilotImageConcurrencyTests.Register();
            return TestHarness.Run();
        }
        if (args is ["moviepilot-boundary-fixture"])
        {
            MoviePilotSafetyTests.Register();
            AniBtIntegrationTests.Register();
            return TestHarness.Run();
        }
        if (args is ["episode-removal-fixture"])
        {
            EpisodeRemovalTests.Register();
            return TestHarness.Run();
        }
        if (args is ["detail-customization-fixture"])
        {
            MicaMaterialTests.Register();
            DetailLayoutTests.Register();
            AppearanceColorSettingsTests.Register();
            GaussianBackdropTests.Register();
            SettingsLayoutTests.Register();
            return TestHarness.Run();
        }
        if (args is ["toolbar-icon-fixture"])
        {
            ToolbarIconTests.Register();
            ShellChromeTests.Register();
            return TestHarness.Run();
        }
        if (args is ["account-menu-fixture"])
        {
            AccountMenuTests.Register();
            return TestHarness.Run();
        }
        if (args is ["media-source-size-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            MediaSourceSizeTests.Register();
            return TestHarness.Run();
        }
        if (MpvProcessTests.IsChild(args)) return MpvProcessTests.RunChildAsync(args).GetAwaiter().GetResult();
        if (args is ["selfcheck-mutex-fixture", var source, var target])
            return SelfCheckTests.RunMutexChild(source, target);
        if (args is ["test-harness-fixture", var scenario])
            return TestHarnessTests.RunChild(scenario);
        if (args is ["activation-listener-fixture", var activationScenario])
            return ActivationListenerTests.RunChild(activationScenario);
        if (args is ["artwork-preview-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            ArtworkPreviewTests.Register();
            return TestHarness.Run();
        }
        if (args is ["navigation-timing-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            NavigationTimingTests.Register();
            return TestHarness.Run();
        }
        if (args is ["performance-probe-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            StartupArgsTests.Register();
            PerformanceProbeRulesTests.Register();
            return TestHarness.Run();
        }
        if (args is ["input-focus-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            InputFocusThemeTests.Register();
            NeutralFeedbackTests.Register();
            return TestHarness.Run();
        }
        if (args is ["acrylic-controls-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            AcrylicControlsTests.Register();
            return TestHarness.Run();
        }
        if (args is ["input-theme-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            InputControlThemeTests.Register();
            return TestHarness.Run();
        }
        if (args is ["moviepilot-media-management-fixture"])
        {
            MoviePilotMediaManagementTests.Register();
            return TestHarness.Run();
        }
        if (args is ["composition-readiness-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            CompositionPositionReadinessTests.Register();
            CompositionProbePixelsTests.Register();
            ProbeEvidenceTests.Register();
            CompactImagesProbeTests.Register();
            return TestHarness.Run();
        }
        if (args is ["settings-storage-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            SettingsTests.Register();
            return TestHarness.Run();
        }
        if (args is ["scrobbling-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            ScrobblingSettingsTests.Register();
            ScrobblingServiceTests.Register();
            ScrobblingPlaybackTests.Register();
            ScrobblingBangumiTests.Register();
            MoviePilotScrobblingTests.Register();
            return TestHarness.Run();
        }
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
        if (args is ["proxy-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            ProxySettingsTests.Register();
            return TestHarness.Run();
        }
        if (args is ["device-header-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            DeviceHeaderTransmissionTests.Register();
            return TestHarness.Run();
        }
        if (args is ["danmaku-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            DanmakuTests.Register();
            return TestHarness.Run();
        }
        if (args is ["mpv-ui-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            MpvUiTests.Register();
            return TestHarness.Run();
        }
        if (args is ["selfcheck-layout-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            SelfCheckLayoutRulesTests.Register();
            return TestHarness.Run();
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
        if (args is ["home-library-cover-fixture"])
        {
            HomeLibraryCoverTests.Register();
            return TestHarness.Run();
        }
        if (args is ["detail-deferred-cards-fixture", var detailShell, var detailRoot])
            return DetailDeferredCardsTests.Run(detailShell, detailRoot);
        if (args is ["budget-cache-fixture"])
        {
            BudgetCacheTests.Register();
            return TestHarness.Run();
        }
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
        if (args is ["subtitle-forced-only-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            SubtitleForcedOnlyTests.Register();
            return TestHarness.Run();
        }
        if (args is ["player-track-readback-fixture", var trackShell, var trackRoot])
            return PlayerVolumeGestureTests.RunTracks(trackShell, trackRoot);
        if (args is ["player-volume-gesture-fixture", var volumeShell, var volumeRoot])
            return PlayerVolumeGestureTests.Run(volumeShell, volumeRoot);
        if (args is ["svp-pipe-child", var svpPipe]) return SvpRuntimeTests.RunPipeChild(svpPipe);
        if (args is ["svp-native-fixture", var svpNative]) return SvpRuntimeTests.RunNative(svpNative);
        if (args is ["svp-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            SvpTests.Register();
            SvpRuntimeTests.Register();
            return TestHarness.Run();
        }
        if (args is ["video-sync-review-fixture", var videoShell, var videoRoot])
            return SettingsApplicabilityTests.Run(videoShell, videoRoot, videoOnly: true);
        if (args is ["playback-review-fixture"])
        {
            PlaybackTests.Register();
            SubtitleBehaviorTests.Register();
            return TestHarness.Run();
        }
        if (args is ["playback-remainder-core-fixture"])
        {
            MpvCustomConfigTests.Register();
            SubtitleBehaviorTests.Register();
            FileOptionBatchTests.Register();
            return TestHarness.Run();
        }
        if (args is ["audio-output-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            AudioOutputTests.Register();
            return TestHarness.Run();
        }
        if (args is ["selfcheck-output-isolation-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            SelfCheckTests.Register();
            SelfCheckOutputIsolationTests.Register();
            return TestHarness.Run();
        }
        if (args is ["http-download-error-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            HttpDownloadErrorTests.Register();
            DownloadCollisionTests.Register();
            HttpDeadlineTests.Register();
            HttpDiagnosticsTests.Register();
            return TestHarness.Run();
        }
        if (args is ["restore-identity-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            RestoreIdentityR003Tests.Register();
            return TestHarness.Run();
        }
        if (args is ["moviepilot-calendar-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            MoviePilotCalendarTests.Register();
            return TestHarness.Run();
        }
        if (args is ["anibt-calendar-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            AniBtCalendarTests.Register();
            return TestHarness.Run();
        }
        if (args is ["bangumi-rating-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            BangumiRatingTests.Register();
            return TestHarness.Run();
        }
        if (args is ["moviepilot-client-features-fixture"])
        {
            MoviePilotTwoFactorTests.Register();
            MoviePilotSubtitleQueryTests.Register();
            return TestHarness.Run();
        }
        if (args is ["moviepilot-login-redirect-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            MoviePilotLoginRedirectTests.Register();
            return TestHarness.Run();
        }
        if (args is ["fnnas-removal-vm-fixture", var fnRemovalShell, var fnRemovalRoot])
            return FnNasRemovedFilesViewTests.Run(fnRemovalShell, fnRemovalRoot);
        if (args is ["fnnas-removal-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            FnNasProtocolTests.RegisterLibraryRemoval();
            FnNasLibraryRemovalServiceTests.Register();
            return TestHarness.Run();
        }
        if (args is ["fnnas-protocol-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            FnNasProtocolTests.Register();
            FnNasLibraryInputTests.Register();
            FnNasUserStateWriteTests.Register();
            FnNasMediaTests.Register();
            return TestHarness.Run();
        }
        if (args is ["server-playlist-fixture"])
        {
            ServerPlaylistTests.Register();
            ItemMenuTests.Register();
            return TestHarness.Run();
        }
        if (args is ["item-batch-fixture"])
        {
            ItemBatchTests.Register();
            ItemBatchPlaybackTests.Register();
            return TestHarness.Run();
        }
        if (args is ["plex-protocol-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            PlexProtocolTests.Register();
            PlexMediaTests.Register();
            return TestHarness.Run();
        }
        if (args is ["plex-library-vm-fixture", var plexLibraryShell, var plexLibraryRoot])
            return PlexLibraryViewTests.Run(plexLibraryShell, plexLibraryRoot);
        if (args is ["plex-multipart-native-fixture", var plexNative])
            return PlexMultipartNativeTests.Run(plexNative);
        if (args is ["plex-multipart-http-native-fixture", var plexHttpNative])
            return PlexMultipartHttpNativeTests.Run(plexHttpNative);
        if (args is ["deep-browse-protocol-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            DeepBrowseProtocolTests.Register();
            return TestHarness.Run();
        }
        if (args is ["plex-login-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            PlexV2LoginTests.Register();
            return TestHarness.Run();
        }
        if (args is ["realtime-handshake-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            EmbyRealtimeTests.Register();
            return TestHarness.Run();
        }
        if (args is ["emby-metadata-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            EmbyMetadataEditorTests.Register();
            DialogChromeTests.Register();
            return TestHarness.Run();
        }
        if (args is ["metadata-date-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            ItemMetadataDateTests.Register();
            return TestHarness.Run();
        }
        if (args is ["anibt-receipt-state-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            AniBtReceiptStateTests.Register();
            return TestHarness.Run();
        }
        if (args is ["detail-subject-removal-fixture", var removalShell, var removalRoot])
            return DetailSubjectRemovalTests.Run(removalShell, removalRoot);
        if (args is ["detail-action-readiness-fixture", var readinessShell, var readinessRoot])
            return DetailActionReadinessTests.Run(readinessShell, readinessRoot);
        if (args is ["local-media-info-fixture", var localInfoShell, var localInfoRoot])
            return DetailActionReadinessTests.Run(localInfoShell, localInfoRoot, localMediaInfoOnly: true);
        if (args is ["marked-watched-source-fixture"])
            return MarkedWatchedSourceTests.Run();
        if (args is ["moviepilot-episode-group-playback-fixture"])
            return MoviePilotEpisodeGroupPlaybackTests.Run();
        if (args is ["moviepilot-subscription-page-state-fixture", var subscriptionShell, var subscriptionRoot])
            return MoviePilotSubscriptionPageStateTests.Run(subscriptionShell, subscriptionRoot);
        if (args is ["moviepilot-series-transfer-fixture"])
        {
            MoviePilotSeriesTransferTests.Register();
            MoviePilotTransferHistoryViewTests.Register();
            MoviePilotTransferTests.Register();
            MoviePilotAuditTests.Register();
            MoviePilotTransferSubmissionTests.Register();
            return TestHarness.Run();
        }
        if (args is ["moviepilot-transfer-submission-fixture"])
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            MoviePilotTransferSubmissionTests.Register();
            return TestHarness.Run();
        }
        if (args.Length != 0)
        {
            Console.Error.WriteLine("未知测试参数或参数数量错误；无参数运行完整套件，请按专项文档提供参数。");
            return 2;
        }
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Console.WriteLine("Momoka Core 测试");
        Console.WriteLine();

        TestHarnessTests.Register();
        TestEntryPointTests.Register();
        StubTransportTests.Register();
        ActivationListenerTests.Register();
        PlaybackHttpTransportTests.Register();
        PlaybackTests.Register();
        MediaSessionTests.Register();
        MusicPlaybackTests.Register();
        EpisodeRemovalTests.Register();
        MarkedWatchedSourceTests.Register();
        KeywordPriorityTests.Register();
        PlaybackLifecycleTests.Register();
        PlaybackSourceRevocation.PlaybackSourceRevocationTests.Register();
        ScrobblingSettingsTests.Register();
        ScrobblingServiceTests.Register();
        ScrobblingPlaybackTests.Register();
        ScrobblingBangumiTests.Register();
        MoviePilotScrobblingTests.Register();
        R10ReportingTests.Register();
        MediaVersionDiscoveryTests.Register();
        MediaSourceSizeTests.Register();
        BackendLifecycleTests.Register();
        MpvCustomConfigTests.Register();
        FileOptionBatchTests.Register();
        AudioOutputTests.Register();
        VideoOutputTests.Register();
        Anime4KTests.Register();
        ShaderTransactionTests.Register();
        PlaybackTrackStateTests.Register();
        ExternalSubtitleSelectionTests.Register();
        SubtitleFileTests.Register();
        SubtitleBehaviorTests.Register();
        SubtitleForcedOnlyTests.Register();
        SubtitleManagementTests.Register();
        SubtitleTargetTests.Register();
        JellyfinSubtitleUploadTests.Register();
        SubtitleTranslation.SubtitleTranslationTests.Register();
        MpvProcessTests.Register();
        SelfCheckTests.Register();
        SelfCheckOutputIsolationTests.Register();
        UiLanguageTests.Register();
        SettingsTests.Register();
        SettingsLayoutTests.Register();
        ProxySettingsTests.Register();
        ToolbarIconTests.Register();
        StartupEntryTests.Register();
        NotificationTests.Register();
        ServerSettingsTests.Register();
        ServerAccessTests.Register();
        ServerOrderingTests.Register();
        ShortcutTests.Register();
        SeekKeyTests.Register();
        ServiceTests.Register();
        FontTests.Register();
        HtmlColorTests.Register();
        AppearanceColorSettingsTests.Register();
        SubtitlePreviewTests.Register();
        EmbyTests.Register();
        ServerPlaylistTests.Register();
        ItemMetadataDateTests.Register();
        EmbyMetadataEditorTests.Register();
        EmbyRealtimeTests.Register();
        FnNasProtocolTests.Register();
        FnNasErrorClassificationTests.Register();
        FnNasLibraryRemovalServiceTests.Register();
        FnNasLibraryInputTests.Register();
        FnNasUserStateWriteTests.Register();
        FnMusicTests.Register();
        FnNasMediaTests.Register();
        FnNasLibraryDisplayTests.Register();
        PlexProtocolTests.Register();
        PlexMediaTests.Register();
        JellyfinWebConsoleTests.Register();
        SessionTests.Register();
        IdentityRegressionTests.Register();
        HttpRedirectTests.Register();
        HttpDiagnosticsTests.Register();
        FailurePathTests.Register();
        ImageCacheTests.Register();
        BudgetCacheTests.Register();
        BrowseSnapshotTests.Register();
        DeepBrowseProtocolTests.Register();
        ImageIdentityTests.Register();
        BrowsingPreferencesTests.Register();
        LibrarySearchTests.Register();
        AggregateQueryTests.Register();
        LibraryBrowseTests.Register();
        LibraryRecommendedTests.Register();
        LibraryFavoritesTests.Register();
        LibraryUpcomingTests.Register();
        LibraryDisplayTests.Register();
        ReviewFoundationTests.RegisterCore();
        LibraryEpisodeFolderTests.Register();
        LibraryIndexTests.Register();
        MoviePilotSearchSitesTests.Register();
        MoviePilotAniBtDownloadTests.Register();
        MoviePilotResourceOptionsTests.Register();
        MoviePilotAvailabilityTests.Register();
        MoviePilotMediaDetailTests.Register();
        ItemDetailTests.Register();
        PersonDetailTests.Register();
        ItemTrailerTests.Register();
        ItemExtraTests.Register();
        EpisodeDisplayTests.Register();
        ItemArtworkTests.Register();
        ArtworkPreviewTests.Register();
        RemoteImageSearchTests.Register();
        ItemMenuTests.Register();
        ItemIdentifyTests.Register();
        ItemActionTests.Register();
        ItemBatchPlaybackTests.Register();
        DownloadCollisionTests.Register();
        HomeCarouselTests.Register();
        CarouselAmbientTests.Register();
        HomeChromeTests.Register();
        PageScrollChromeTests.Register();
        ShellChromeTests.Register();
        HomeFoldTests.Register();
        BackdropBlurTests.Register();
        GaussianBackdropTests.Register();
        HomeLayoutTests.Register();
        DetailLayoutTests.Register();
        RemovedMediaTests.Register();
        HiddenWatchedMediaTests.Register();
        HomeLatestTests.Register();
        HomeLibraryCoverTests.Register();
        LibraryTotalTests.Register();
        HomeResumeTextTests.Register();
        HomeNextUpTextTests.Register();
        ResumeRowTests.Register();
        UiLifecycleTests.Register();
        StartIntentTests.Register();
        DiagnosticsTests.Register();
        LogProbeArtifactsTests.Register();
        NavigationTimingTests.Register();
        ScreenTests.Register();
        CardStripTests.Register();
        NeutralFeedbackTests.Register();
        InputFocusThemeTests.Register();
        CardSizeTests.Register();
        WrapLayoutTests.Register();
        StartupArgsTests.Register();
        MotionProbeEvidenceTests.Register();
        ThemeTests.Register();
        SystemThemeSettingsTests.Register();
        MicaMaterialTests.Register();
        InputControlThemeTests.Register();
        AcrylicControlsTests.Register();
        DialogChromeTests.Register();
        AccountMenuTests.Register();
        PlayerPaletteTests.Register();
        PlayerMotionTests.Register();
        PlayerInteractionTests.Register();
        CoverArtworkTests.Register();
        PictureRevealTests.Register();
        StatusCoalescerTests.Register();
        ResizeFreezeTests.Register();
        VolumeScaleTests.Register();
        TimelineScaleTests.Register();
        TimelineParityTests.Register();
        SpeedWheelTests.Register();
        MpvUiTests.Register();
        MediaVersionTests.Register();
        ReleaseGroupTests.Register();
        InlineSwitchTests.Register();
        SvpTests.Register();
        SvpRuntimeTests.Register();
        WindowFormTests.Register();
        PinIndicatorTests.Register();
        AboutTests.Register();
        DanmakuTests.Register();
        UpdateTests.Register();
        MoviePilotTests.Register();
        LocalMediaSettingsTests.Register();
        LocalMediaTests.Register();
        LocalMediaMonitorTests.Register();
        LocalLibraryHomeTests.Register();
        LocalLibraryArtworkTests.Register();
        LocalLibraryBrowseTests.Register();
        MoviePilotLocalMediaTests.Register();
        TmdbLocalMediaTests.Register();
        AniBtTests.Register();
        AniBtCalendarTests.Register();
        BangumiRatingTests.Register();
        AniBtSeriesIdentityTests.Register();
        AniBtPrepareConcurrencyTests.Register();
        AniBtIntegrationTests.Register();
        AniBtReceiptStateTests.Register();
        MoviePilotSubscriptionTests.Register();
        MediaRecoveryTests.Register();
        MoviePilotLibraryArtworkTests.Register();
        MoviePilotSubscriptionWallTests.Register();
        MoviePilotPopularTests.Register();
        MoviePilotSubscriptionExecutionTests.Register();
        MoviePilotSubscriptionLogsTests.Register();
        MoviePilotSubscriptionActivityTests.Register();
        MoviePilotAiRecommendTests.Register();
        MoviePilotEpisodeGroupPlaybackTests.Register();
        MoviePilotAuditTests.Register();
        MoviePilotMediaManagementTests.Register();
        MoviePilotTransferTests.Register();
        MoviePilotSeriesTransferTests.Register();
        MoviePilotTransferHistoryViewTests.Register();
        MoviePilotTransferSubmissionTests.Register();
        MoviePilotVersionQueryTests.Register();
        MoviePilotEpisodePatternTests.Register();
        SelfCheckLayoutRulesTests.Register();
        CompositionPositionReadinessTests.Register();
        CompositionProbePixelsTests.Register();
        ProbeEvidenceTests.Register();
        CompactImagesProbeTests.Register();
        PerformanceProbeRulesTests.Register();
        MusicTests.Register();
        MusicLyricsTests.Register();
        CardPreviewPlacementTests.Register();
        CardPreviewTextTests.Register();
        PreviewHeadingPlacementTests.Register();
        KeyboardFocusNavigationTests.Register();
        FluentStageFiveTests.Register();
        AgreementsTests.Register();

        return TestHarness.Run();
    }
}
