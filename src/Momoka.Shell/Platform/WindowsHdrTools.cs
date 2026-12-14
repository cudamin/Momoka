using Windows.Management.Deployment;
using Windows.System;

namespace Momoka.Shell.Platform;

/// <summary>Only explicit user actions enter these methods. No automatic installation or settings writes.</summary>
internal static class WindowsHdrTools
{
    internal static async Task<bool> OpenSettingsAsync() =>
        await Launcher.LaunchUriAsync(new Uri("ms-settings:display-advancedcolor"))
        || await Launcher.LaunchUriAsync(new Uri("ms-settings:display"));

    internal static async Task<bool> OpenCalibrationAsync()
    {
        // Microsoft Store product 9N7F2SM5D1LR. Limit the query to this user's official package.
        const string Family = "MicrosoftCorporationII.WindowsHDRCalibration_8wekyb3d8bbwe";
        var package = await Task.Run(() => new PackageManager().FindPackagesForUser(string.Empty, Family)
            .FirstOrDefault(item => !item.IsResourcePackage && !item.IsFramework));
        if (package is null) return false;
        var entry = (await package.GetAppListEntriesAsync()).FirstOrDefault();
        return entry is not null && await entry.LaunchAsync();
    }
}
