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

    /// <summary>Opens a text file with its default application, or in Notepad when the type has none (e.g. <c>.md</c>).</summary>
    public static void OpenTextFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
        }
    }

    /// <summary>Opens a web or mail link in the default browser / mail client. Other schemes are refused.</summary>
    public static void OpenUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.Scheme is not ("http" or "https" or "mailto"))
        {
            throw new ArgumentException($"Links of type '{url.Scheme}:' are not opened.", nameof(url));
        }

        Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
    }

    public static void CopyText(string text)
    {
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }
}
