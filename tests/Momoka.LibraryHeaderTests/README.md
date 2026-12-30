# Library header contract

This fixture extracts the current LibraryPage header methods at build time and runs them with value-only WinUI boundaries. It checks that only Emby/Jellyfin Resume keeps the compact title and 28 DIP gap; media-library detail pages (including their favorites and upcoming sections) hide the in-page title row because the shell title bar carries the library name, while Resume, folder drill-down and search keep their page title and rows keep their earlier spacing rules. It also covers page-kind restoration, initialization guards and the audio colon resource.

Build this project in Release, then run it with --no-build. Seven AgreementsTests overlap the main suite and must not be counted twice. Real layout and screenshots are covered by the offline inspect entry InspectHeaderPolish, with 1132/760/600 DIP widths and a deliberate 128 DIP gap that must fail the assertion. Source-linked tests do not prove rendered layout. No real accounts, server writes or playback are used.

The title-search tests link ShellPage.Search.cs, TitleSearchBar.cs and LibraryPage.Header.cs. They exercise single navigation, width changes, localized labels, and removal of the entire selector and its padding when MoviePilot is disabled. Native focus, hit testing and rendered geometry are checked by the anonymous title-search probe.
