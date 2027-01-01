using System.Text;

namespace Momoka.Tests;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine("Momoka Core 测试");
            Console.WriteLine();
            foreach (var group in Groups) group.Register();
            return TestHarness.Run();
        }

        if (args[0] == "--list-groups")
        {
            if (args.Length != 1)
                return RejectArguments("--list-groups 不接受其他参数。");
            foreach (var group in Groups) Console.WriteLine(group.Name);
            return 0;
        }

        if (args[0] == "--group")
            return RunSelectedGroups(args.AsSpan(1));

        return TestFixtureCommands.TryRun(args)
            ?? RejectArguments("未知测试参数或参数数量错误；无参数运行完整套件，请按专项文档提供参数。");
    }

    private static int RunSelectedGroups(ReadOnlySpan<string> names)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (names.IsEmpty)
            return RejectArguments("--group 至少需要一个测试组名称。使用 --list-groups 查看可选组。");

        var selected = new List<Action>(names.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!GroupsByName.TryGetValue(name, out var register))
                return RejectArguments("测试组名称不在清单中。使用 --list-groups 查看可选组。");
            if (!seen.Add(name))
                return RejectArguments("同一测试组只能选择一次。");
            selected.Add(register);
        }

        foreach (var register in selected) register();
        return TestHarness.Run();
    }

    private static int RejectArguments(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }

    // 一行登记同时用于全量测试、列出组名和按组执行。全量按表中顺序登记。
    private static readonly (string Name, Action Register)[] Groups =
    [
        (nameof(TestHarnessTests), TestHarnessTests.Register),
        (nameof(TestEntryPointTests), TestEntryPointTests.Register),
        (nameof(DevelopmentStructureTests), DevelopmentStructureTests.Register),
        (nameof(MenuDocumentationTests), MenuDocumentationTests.Register),
        (nameof(StubTransportTests), StubTransportTests.Register),
        (nameof(ActivationListenerTests), ActivationListenerTests.Register),
        (nameof(PlaybackHttpTransportTests), PlaybackHttpTransportTests.Register),
        (nameof(TranscodingTests), TranscodingTests.Register),
        (nameof(PlaybackTests), PlaybackTests.Register),
        (nameof(MediaSessionTests), MediaSessionTests.Register),
        (nameof(MusicPlaybackTests), MusicPlaybackTests.Register),
        (nameof(EpisodeRemovalTests), EpisodeRemovalTests.Register),
        (nameof(MarkedWatchedSourceTests), MarkedWatchedSourceTests.Register),
        (nameof(KeywordPriorityTests), KeywordPriorityTests.Register),
        (nameof(PlaybackLifecycleTests), PlaybackLifecycleTests.Register),
        (nameof(PlaybackSourceRevocation.PlaybackSourceRevocationTests), PlaybackSourceRevocation.PlaybackSourceRevocationTests.Register),
        (nameof(RemovedScrobblingTests), RemovedScrobblingTests.Register),
        (nameof(R10ReportingTests), R10ReportingTests.Register),
        (nameof(MediaVersionDiscoveryTests), MediaVersionDiscoveryTests.Register),
        (nameof(MediaSourceSizeTests), MediaSourceSizeTests.Register),
        (nameof(BackendLifecycleTests), BackendLifecycleTests.Register),
        (nameof(MpvCustomConfigTests), MpvCustomConfigTests.Register),
        (nameof(FileOptionBatchTests), FileOptionBatchTests.Register),
        (nameof(AudioOutputTests), AudioOutputTests.Register),
        (nameof(VideoOutputTests), VideoOutputTests.Register),
        (nameof(HdrPlaybackTests), HdrPlaybackTests.Register),
        (nameof(WindowsHdrDisplayTests), WindowsHdrDisplayTests.Register),
        (nameof(HdrDisplayLeaseTests), HdrDisplayLeaseTests.Register),
        (nameof(Anime4KTests), Anime4KTests.Register),
        (nameof(ShaderTransactionTests), ShaderTransactionTests.Register),
        (nameof(PlaybackTrackStateTests), PlaybackTrackStateTests.Register),
        (nameof(MpvTrackOptionsTests), MpvTrackOptionsTests.Register),
        (nameof(ExternalSubtitleSelectionTests), ExternalSubtitleSelectionTests.Register),
        (nameof(SubtitleFileTests), SubtitleFileTests.Register),
        (nameof(SubtitleBehaviorTests), SubtitleBehaviorTests.Register),
        (nameof(SubtitleForcedOnlyTests), SubtitleForcedOnlyTests.Register),
        (nameof(SubtitleMpvConfigTests), SubtitleMpvConfigTests.Register),
        (nameof(SubtitleManagementTests), SubtitleManagementTests.Register),
        (nameof(SubtitleTargetTests), SubtitleTargetTests.Register),
        (nameof(JellyfinSubtitleUploadTests), JellyfinSubtitleUploadTests.Register),
        (nameof(SubtitleTranslation.SubtitleTranslationTests), SubtitleTranslation.SubtitleTranslationTests.Register),
        (nameof(MpvProcessTests), MpvProcessTests.Register),
        (nameof(SelfCheckTests), SelfCheckTests.Register),
        (nameof(SelfCheckOutputIsolationTests), SelfCheckOutputIsolationTests.Register),
        (nameof(UiLanguageTests), UiLanguageTests.Register),
        (nameof(SettingsTests), SettingsTests.Register),
        (nameof(LegacyLocalMediaArchiveTests), LegacyLocalMediaArchiveTests.Register),
        (nameof(RemovedLocalMediaTests), RemovedLocalMediaTests.Register),
        (nameof(SettingsLayoutTests), SettingsLayoutTests.Register),
        (nameof(ProxySettingsTests), ProxySettingsTests.Register),
        (nameof(ToolbarIconTests), ToolbarIconTests.Register),
        (nameof(StartupEntryTests), StartupEntryTests.Register),
        (nameof(NotificationTests), NotificationTests.Register),
        (nameof(ServerSettingsTests), ServerSettingsTests.Register),
        (nameof(ServerAccessTests), ServerAccessTests.Register),
        (nameof(ServerOrderingTests), ServerOrderingTests.Register),
        (nameof(ShortcutTests), ShortcutTests.Register),
        (nameof(ShortcutDocumentationTests), ShortcutDocumentationTests.Register),
        (nameof(SeekKeyTests), SeekKeyTests.Register),
        (nameof(ServiceTests), ServiceTests.Register),
        (nameof(FontTests), FontTests.Register),
        (nameof(HtmlColorTests), HtmlColorTests.Register),
        (nameof(AppearanceColorSettingsTests), AppearanceColorSettingsTests.Register),
        (nameof(SubtitlePreviewTests), SubtitlePreviewTests.Register),
        (nameof(EmbyTests), EmbyTests.Register),
        (nameof(ServerPlaylistTests), ServerPlaylistTests.Register),
        (nameof(ItemMetadataDateTests), ItemMetadataDateTests.Register),
        (nameof(EmbyMetadataEditorTests), EmbyMetadataEditorTests.Register),
        (nameof(EmbyRealtimeTests), EmbyRealtimeTests.Register),
        (nameof(FnNasProtocolTests), FnNasProtocolTests.Register),
        (nameof(FnNasErrorClassificationTests), FnNasErrorClassificationTests.Register),
        (nameof(FnNasLibraryRemovalServiceTests), FnNasLibraryRemovalServiceTests.Register),
        (nameof(FnNasLibraryInputTests), FnNasLibraryInputTests.Register),
        (nameof(FnNasUserStateWriteTests), FnNasUserStateWriteTests.Register),
        (nameof(FnMusicTests), FnMusicTests.Register),
        (nameof(FnNasMediaTests), FnNasMediaTests.Register),
        (nameof(FnNasLibraryDisplayTests), FnNasLibraryDisplayTests.Register),
        (nameof(FnNasMenuMatrixTests), FnNasMenuMatrixTests.Register),
        (nameof(FnNasManageEpisodesTests), FnNasManageEpisodesTests.Register),
        (nameof(PlexProtocolTests), PlexProtocolTests.Register),
        (nameof(PlexMediaTests), PlexMediaTests.Register),
        (nameof(JellyfinWebConsoleTests), JellyfinWebConsoleTests.Register),
        (nameof(SessionTests), SessionTests.Register),
        (nameof(IdentityRegressionTests), IdentityRegressionTests.Register),
        (nameof(HttpRedirectTests), HttpRedirectTests.Register),
        (nameof(HttpDiagnosticsTests), HttpDiagnosticsTests.Register),
        (nameof(FailurePathTests), FailurePathTests.Register),
        (nameof(ImageCacheTests), ImageCacheTests.Register),
        (nameof(BudgetCacheTests), BudgetCacheTests.Register),
        (nameof(BrowseSnapshotTests), BrowseSnapshotTests.Register),
        (nameof(DeepBrowseProtocolTests), DeepBrowseProtocolTests.Register),
        (nameof(ImageIdentityTests), ImageIdentityTests.Register),
        (nameof(BrowsingPreferencesTests), BrowsingPreferencesTests.Register),
        (nameof(LibrarySearchTests), LibrarySearchTests.Register),
        (nameof(AlphaPrefixTests), AlphaPrefixTests.Register),
        (nameof(AggregateQueryTests), AggregateQueryTests.Register),
        (nameof(LibraryBrowseTests), LibraryBrowseTests.Register),
        (nameof(JellyfinFilterTests), JellyfinFilterTests.Register),
        (nameof(LibraryRecommendedTests), LibraryRecommendedTests.Register),
        (nameof(LibraryFavoritesTests), LibraryFavoritesTests.Register),
        (nameof(LibraryUpcomingTests), LibraryUpcomingTests.Register),
        (nameof(LibraryDisplayTests), LibraryDisplayTests.Register),
        (nameof(ReviewFoundationTests), ReviewFoundationTests.RegisterCore),
        (nameof(LibraryEpisodeFolderTests), LibraryEpisodeFolderTests.Register),
        (nameof(LibraryIndexTests), LibraryIndexTests.Register),
        (nameof(MoviePilotSearchSitesTests), MoviePilotSearchSitesTests.Register),
        (nameof(MoviePilotAniBtDownloadTests), MoviePilotAniBtDownloadTests.Register),
        (nameof(MoviePilotResourceOptionsTests), MoviePilotResourceOptionsTests.Register),
        (nameof(MoviePilotResourceMotionTests), MoviePilotResourceMotionTests.Register),
        (nameof(MoviePilotAvailabilityTests), MoviePilotAvailabilityTests.Register),
        (nameof(MoviePilotMediaDetailTests), MoviePilotMediaDetailTests.Register),
        (nameof(ItemDetailTests), ItemDetailTests.Register),
        (nameof(PersonDetailTests), PersonDetailTests.Register),
        (nameof(ItemTrailerTests), ItemTrailerTests.Register),
        (nameof(ItemExtraTests), ItemExtraTests.Register),
        (nameof(EpisodeDisplayTests), EpisodeDisplayTests.Register),
        (nameof(ItemArtworkTests), ItemArtworkTests.Register),
        (nameof(ArtworkPreviewTests), ArtworkPreviewTests.Register),
        (nameof(RemoteImageSearchTests), RemoteImageSearchTests.Register),
        (nameof(ItemMenuTests), ItemMenuTests.Register),
        (nameof(JellyfinMenuMatrixTests), JellyfinMenuMatrixTests.Register),
        (nameof(JellyfinMediaInfoTests), JellyfinMediaInfoTests.Register),
        (nameof(ServerCapabilitiesProfileTests), ServerCapabilitiesProfileTests.Register),
        (nameof(MediaBackendPortsTests), MediaBackendPortsTests.Register),
        (nameof(ItemIdentifyTests), ItemIdentifyTests.Register),
        (nameof(ItemActionTests), ItemActionTests.Register),
        (nameof(ItemBatchPlaybackTests), ItemBatchPlaybackTests.Register),
        (nameof(DownloadCollisionTests), DownloadCollisionTests.Register),
        (nameof(HomeCarouselTests), HomeCarouselTests.Register),
        (nameof(CarouselAmbientTests), CarouselAmbientTests.Register),
        (nameof(HomeChromeTests), HomeChromeTests.Register),
        (nameof(PageScrollChromeTests), PageScrollChromeTests.Register),
        (nameof(ShellChromeTests), ShellChromeTests.Register),
        (nameof(HomeFoldTests), HomeFoldTests.Register),
        (nameof(BackdropBlurTests), BackdropBlurTests.Register),
        (nameof(GaussianBackdropTests), GaussianBackdropTests.Register),
        (nameof(HomeLayoutTests), HomeLayoutTests.Register),
        (nameof(DetailLayoutTests), DetailLayoutTests.Register),
        (nameof(RemovedMediaTests), RemovedMediaTests.Register),
        (nameof(HiddenWatchedMediaTests), HiddenWatchedMediaTests.Register),
        (nameof(HomeLatestTests), HomeLatestTests.Register),
        (nameof(HomeLibraryCoverTests), HomeLibraryCoverTests.Register),
        (nameof(LibraryTotalTests), LibraryTotalTests.Register),
        (nameof(HomeResumeTextTests), HomeResumeTextTests.Register),
        (nameof(HomeNextUpTextTests), HomeNextUpTextTests.Register),
        (nameof(ResumeRowTests), ResumeRowTests.Register),
        (nameof(UiLifecycleTests), UiLifecycleTests.Register),
        (nameof(StartIntentTests), StartIntentTests.Register),
        (nameof(DiagnosticsTests), DiagnosticsTests.Register),
        (nameof(LogProbeArtifactsTests), LogProbeArtifactsTests.Register),
        (nameof(NavigationTimingTests), NavigationTimingTests.Register),
        (nameof(ScreenTests), ScreenTests.Register),
        (nameof(CardStripTests), CardStripTests.Register),
        (nameof(NeutralFeedbackTests), NeutralFeedbackTests.Register),
        (nameof(InputFocusThemeTests), InputFocusThemeTests.Register),
        (nameof(CardSizeTests), CardSizeTests.Register),
        (nameof(WrapLayoutTests), WrapLayoutTests.Register),
        (nameof(StartupArgsTests), StartupArgsTests.Register),
        (nameof(MotionProbeEvidenceTests), MotionProbeEvidenceTests.Register),
        (nameof(ThemeTests), ThemeTests.Register),
        (nameof(SystemThemeSettingsTests), SystemThemeSettingsTests.Register),
        (nameof(MicaMaterialTests), MicaMaterialTests.Register),
        (nameof(DashboardConsoleTests), DashboardConsoleTests.Register),
        (nameof(InputControlThemeTests), InputControlThemeTests.Register),
        (nameof(AcrylicControlsTests), AcrylicControlsTests.Register),
        (nameof(DialogChromeTests), DialogChromeTests.Register),
        (nameof(PosterDialogStyleTests), PosterDialogStyleTests.Register),
        (nameof(PosterDialogLifetimeTests), PosterDialogLifetimeTests.Register),
        (nameof(LibraryControlsUnifyTests), LibraryControlsUnifyTests.Register),
        (nameof(XamlMotionTargetTests), XamlMotionTargetTests.Register),
        (nameof(AccountMenuTests), AccountMenuTests.Register),
        (nameof(PlayerPaletteTests), PlayerPaletteTests.Register),
        (nameof(PlayerMotionTests), PlayerMotionTests.Register),
        (nameof(PlayerInteractionTests), PlayerInteractionTests.Register),
        (nameof(CoverArtworkTests), CoverArtworkTests.Register),
        (nameof(PictureRevealTests), PictureRevealTests.Register),
        (nameof(StatusCoalescerTests), StatusCoalescerTests.Register),
        (nameof(ResizeFreezeTests), ResizeFreezeTests.Register),
        (nameof(VolumeScaleTests), VolumeScaleTests.Register),
        (nameof(TimelineScaleTests), TimelineScaleTests.Register),
        (nameof(TimelineParityTests), TimelineParityTests.Register),
        (nameof(SpeedWheelTests), SpeedWheelTests.Register),
        (nameof(SpeedScaleTests), SpeedScaleTests.Register),
        (nameof(MpvUiTests), MpvUiTests.Register),
        (nameof(MediaVersionTests), MediaVersionTests.Register),
        (nameof(ReleaseGroupTests), ReleaseGroupTests.Register),
        (nameof(InlineSwitchTests), InlineSwitchTests.Register),
        (nameof(SvpTests), SvpTests.Register),
        (nameof(SvpRuntimeTests), SvpRuntimeTests.Register),
        (nameof(WindowFormTests), WindowFormTests.Register),
        (nameof(PinIndicatorTests), PinIndicatorTests.Register),
        (nameof(AboutTests), AboutTests.Register),
        (nameof(DanmakuTests), DanmakuTests.Register),
        (nameof(DanmakuSessionTests), DanmakuSessionTests.Register),
        (nameof(PlayerDanmakuHostTests), PlayerDanmakuHostTests.Register),
        (nameof(UpdateTests), UpdateTests.Register),
        (nameof(MoviePilotTests), MoviePilotTests.Register),
        (nameof(AniBtTests), AniBtTests.Register),
        (nameof(AniBtCalendarTests), AniBtCalendarTests.Register),
        (nameof(BangumiRatingTests), BangumiRatingTests.Register),
        (nameof(AniBtSeriesIdentityTests), AniBtSeriesIdentityTests.Register),
        (nameof(AniBtPrepareConcurrencyTests), AniBtPrepareConcurrencyTests.Register),
        (nameof(AniBtIntegrationTests), AniBtIntegrationTests.Register),
        (nameof(AniBtReceiptStateTests), AniBtReceiptStateTests.Register),
        (nameof(MoviePilotSubscriptionTests), MoviePilotSubscriptionTests.Register),
        (nameof(MediaRecoveryTests), MediaRecoveryTests.Register),
        (nameof(MoviePilotLibraryArtworkTests), MoviePilotLibraryArtworkTests.Register),
        (nameof(MoviePilotSubscriptionWallTests), MoviePilotSubscriptionWallTests.Register),
        (nameof(MoviePilotPopularTests), MoviePilotPopularTests.Register),
        (nameof(MoviePilotSubscriptionExecutionTests), MoviePilotSubscriptionExecutionTests.Register),
        (nameof(MoviePilotSubscriptionLogsTests), MoviePilotSubscriptionLogsTests.Register),
        (nameof(MoviePilotSubscriptionActivityTests), MoviePilotSubscriptionActivityTests.Register),
        (nameof(MoviePilotAiRecommendTests), MoviePilotAiRecommendTests.Register),
        (nameof(MoviePilotEpisodeGroupPlaybackTests), MoviePilotEpisodeGroupPlaybackTests.Register),
        (nameof(MoviePilotAuditTests), MoviePilotAuditTests.Register),
        (nameof(MoviePilotMediaManagementTests), MoviePilotMediaManagementTests.Register),
        (nameof(MoviePilotTransferTests), MoviePilotTransferTests.Register),
        (nameof(MoviePilotSeriesTransferTests), MoviePilotSeriesTransferTests.Register),
        (nameof(MoviePilotTransferHistoryViewTests), MoviePilotTransferHistoryViewTests.Register),
        (nameof(MoviePilotTransferSubmissionTests), MoviePilotTransferSubmissionTests.Register),
        (nameof(MoviePilotVersionQueryTests), MoviePilotVersionQueryTests.Register),
        (nameof(MoviePilotEpisodePatternTests), MoviePilotEpisodePatternTests.Register),
        (nameof(SelfCheckLayoutRulesTests), SelfCheckLayoutRulesTests.Register),
        (nameof(CompositionPositionReadinessTests), CompositionPositionReadinessTests.Register),
        (nameof(CompositionProbePixelsTests), CompositionProbePixelsTests.Register),
        (nameof(ProbeEvidenceTests), ProbeEvidenceTests.Register),
        (nameof(CompactImagesProbeTests), CompactImagesProbeTests.Register),
        (nameof(PerformanceProbeRulesTests), PerformanceProbeRulesTests.Register),
        (nameof(MusicTests), MusicTests.Register),
        (nameof(MusicLyricsTests), MusicLyricsTests.Register),
        (nameof(CardPreviewPlacementTests), CardPreviewPlacementTests.Register),
        (nameof(CardPreviewTextTests), CardPreviewTextTests.Register),
        (nameof(PreviewHeadingPlacementTests), PreviewHeadingPlacementTests.Register),
        (nameof(KeyboardFocusNavigationTests), KeyboardFocusNavigationTests.Register),
        (nameof(FluentStageFiveTests), FluentStageFiveTests.Register),
        (nameof(AgreementsTests), AgreementsTests.Register),
    ];

    private static readonly Dictionary<string, Action> GroupsByName =
        Groups.ToDictionary(group => group.Name, group => group.Register, StringComparer.Ordinal);
}
