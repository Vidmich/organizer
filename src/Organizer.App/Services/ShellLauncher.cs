using System.Diagnostics;
using Windows.ApplicationModel.DataTransfer;

namespace Organizer.App.Services;

/// <summary>Hands paths and text to the Windows shell.</summary>
public static class ShellLauncher
{
    /// <summary>Opens a folder in Explorer.</summary>
    public static void OpenFolder(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    /// <summary>Opens Explorer with <paramref name="path"/> selected.</summary>
    public static void RevealInExplorer(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    /// <summary>Opens a file with its default application.</summary>
    public static void OpenFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    public static void CopyText(string text)
    {
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }
}
