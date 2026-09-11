using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Organizer.App.Services;

/// <summary>
/// "Run at Windows startup" through <c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>.
/// The registry is the source of truth (no copy in settings.json), so a moved or uninstalled
/// executable is detected: an entry that points elsewhere counts as not enabled.
/// </summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Organizer";

    /// <summary>
    /// The command the entry must hold for this installation. The MSIX install (task 14) uses the
    /// app execution alias from the manifest: the real executable sits in a per-version folder
    /// under WindowsApps that changes with every update and cannot be started directly.
    /// </summary>
    public static string Command => $"\"{ExecutablePath}\"";

    private static string ExecutablePath => IsPackaged
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "Organizer.exe")
        : Environment.ProcessPath ?? throw new InvalidOperationException("The executable path is unknown.");

    /// <summary>True when the process runs with package identity (installed from the MSIX).</summary>
    public static bool IsPackaged
    {
        get
        {
            int length = 0;
            return NativeMethods.GetCurrentPackageFullName(ref length, null) != NativeMethods.AppModelErrorNoPackage;
        }
    }

    public static bool IsEnabled()
    {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
        return key?.GetValue(ValueName) is string command && string.Equals(command, Command, StringComparison.OrdinalIgnoreCase);
    }

    public static void SetEnabled(bool enabled)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true)
            ?? throw new InvalidOperationException("The Run key could not be opened.");
        if (enabled)
        {
            key.SetValue(ValueName, Command, RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    private static class NativeMethods
    {
        public const int AppModelErrorNoPackage = 15700;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern int GetCurrentPackageFullName(ref int packageFullNameLength, char[]? packageFullName);
    }
}
