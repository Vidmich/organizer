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

    /// <summary>The command the entry must hold for this installation.</summary>
    public static string Command => $"\"{Environment.ProcessPath ?? throw new InvalidOperationException("The executable path is unknown.")}\"";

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
}
