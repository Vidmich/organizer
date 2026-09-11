using Microsoft.VisualBasic.FileIO;

namespace Organizer.Core.Storage;

/// <summary>Strategy for removing files and folders; lets tests avoid the Recycle Bin.</summary>
public interface IFileDeleter
{
    void DeleteFile(string path);

    void DeleteDirectory(string path);
}

/// <summary>Sends files and folders to the Windows Recycle Bin. Falls back to a permanent delete on other platforms.</summary>
public sealed class RecycleBinFileDeleter : IFileDeleter
{
    public static RecycleBinFileDeleter Instance { get; } = new();

    public void DeleteFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        }
        else
        {
            File.Delete(path);
        }
    }

    public void DeleteDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        }
        else
        {
            Directory.Delete(path, recursive: true);
        }
    }
}

/// <summary>Deletes permanently. Used by tests.</summary>
public sealed class PermanentFileDeleter : IFileDeleter
{
    public static PermanentFileDeleter Instance { get; } = new();

    public void DeleteFile(string path) => File.Delete(path);

    public void DeleteDirectory(string path) => Directory.Delete(path, recursive: true);
}
