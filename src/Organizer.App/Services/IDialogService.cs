namespace Organizer.App.Services;

/// <summary>Answer to <see cref="IDialogService.AskSaveAsync"/>.</summary>
public enum SaveChoice
{
    Save,
    Discard,
    Cancel,
}

/// <summary>Modal dialogs hosted in the main window. One dialog is shown at a time.</summary>
public interface IDialogService
{
    /// <summary>Yes/no question. <paramref name="destructive"/> styles the primary button as dangerous.</summary>
    Task<bool> ConfirmAsync(string title, string message, string primaryText = "OK", bool destructive = false, string closeText = "Cancel");

    /// <summary>
    /// Asks for a single line of text. <paramref name="validate"/> returns an error message (shown
    /// inline, disables the primary button) or null. Returns null when cancelled.
    /// </summary>
    Task<string?> PromptAsync(string title, string label, string? initialValue = null, string primaryText = "OK", Func<string, string?>? validate = null);

    /// <summary>"Save changes?" with Save / Don't save / Cancel.</summary>
    Task<SaveChoice> AskSaveAsync(string title, string message);

    /// <summary>System folder picker. Returns the chosen folder's path, or null when cancelled.</summary>
    Task<string?> PickFolderAsync(string? initialFolder = null);

    Task ShowErrorAsync(string title, string message);
}
