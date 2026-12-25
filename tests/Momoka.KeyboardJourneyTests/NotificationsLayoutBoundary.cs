namespace Momoka.Shell.Views
{
    internal sealed class SettingsPage
    {
        internal NotificationsPage? Notifications { get; set; }
        internal int NextCalls { get; set; }
        internal IReadOnlyList<(string Category, int Rows)> Cards { get; set; } = [];
        internal IReadOnlyList<string> Categories { get; set; } = [];
        internal string SelectedCategory { get; set; } = "主页";
        internal int VisibleRows => Cards.FirstOrDefault(card => card.Category == SelectedCategory).Rows;
        internal int Realised { get; set; }
        internal int LayoutCalls { get; private set; }
        internal Action? OnLayout { get; set; }
        internal void UpdateLayout() { LayoutCalls++; OnLayout?.Invoke(); }
    }
    internal sealed class ShellPage
    {
        internal SettingsPage? SettingsRoot { get; set; }
    }
    internal sealed class NotificationsPage
    {
        internal bool IsReady { get; set; }
        internal bool IsLoaded { get; set; } = true;
        internal double ActualWidth { get; set; } = 600;
        internal double ActualHeight { get; set; } = 700;
        internal (int Bound, int Drawn) Realised { get; set; }
        internal (bool Enabled, bool Bound) StopReport => (false, true);
        internal (bool Hidden, bool Follows) NoteState => (false, true);
        internal (bool Enabled, bool Bound, bool Visible) EmbyRealtime { get; set; }
        internal bool EmbyRealtimeNoteFollows { get; set; }
        internal NotificationsVm ViewModel { get; } = new();
        internal int LayoutCalls { get; private set; }
        internal Action? OnLayout { get; set; }
        internal void UpdateLayout() { LayoutCalls++; OnLayout?.Invoke(); }
    }
    internal sealed class NotificationsVm
    {
        internal bool CanConfirm => true;
    }
}

namespace Momoka.Shell
{
    internal static partial class ShellSelfCheck
    {
        private static int _notificationsStep;
        private static int _dashboardStep;
        private static NotificationsState? _notifications;
        private sealed record NotificationsState(bool Ready, int Bound, int Drawn, bool CanConfirm,
            bool StopReport, bool NoteHidden, bool NoteFollows,
            bool EmbyRealtime, bool EmbyRealtimeVisible, bool EmbyRealtimeNoteFollows);
        private static void OpenConsoleOrReturn(Views.SettingsPage page) { page.NextCalls++; _dashboardStep = 2; }
        private static bool VisitDashboard(Views.SettingsPage page) => false;
        internal static void BeginNotificationsFixture(Action<string> write)
        {
            _notificationsStep = 1;
            _dashboardStep = 0;
            _notificationsLayoutWaits = 0;
            _notifications = null;
            _writeNotificationsLayout = write;
            _notificationsLayoutFailure = null;
            NotificationsLayoutReadings.Clear();
            _requiredEvidenceFailed = false;
        }
        internal static bool VisitNotificationsFixture(Views.SettingsPage page)
        {
            _ticks++;
            return VisitNotifications(page);
        }
        internal static (int Bound, int Drawn)? NotificationsFixtureReading => _notifications is null ? null : (_notifications.Bound, _notifications.Drawn);
        internal static (bool Bound, bool Visible, bool Follows)? RealtimeFixtureReading => _notifications is null ? null
            : (_notifications.EmbyRealtime, _notifications.EmbyRealtimeVisible, _notifications.EmbyRealtimeNoteFollows);
        internal static int NotificationsFixtureWaits => _notificationsLayoutWaits;
        internal static void BeginSettingsWalkFixture()
        {
            _settings.Clear();
            _notificationsStep = _dashboardStep = 0;
        }
        internal static bool WalkSettingsFixture(Views.SettingsPage page) => WalkSettings(new Views.ShellPage { SettingsRoot = page });
        internal static (string Category, int Rows, int Drawn, int Expected)[] SettingsWalkFixtureReadings =>
            _settings.Select(stop => (stop.Category, stop.Rows, stop.Drawn, stop.Expected)).ToArray();
    }
}

namespace Momoka.Shell.ViewModels
{
    internal static class SettingsViewModel
    {
        internal const string FirstCardCategory = "主页";
        internal const string NotificationsCategory = "通知";
    }
}
