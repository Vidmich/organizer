using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.Services;
using Organizer.Core.History;
using Organizer.Core.Model;
using Organizer.Core.Storage;

namespace Organizer.App.ViewModels;

/// <summary>
/// The history of issues and tasks: "Show history" (tree menu, item page, list rows) opens
/// <see cref="Views.HistoryPage"/>, which restores a version through <see cref="RestoreVersionAsync"/>.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>True for the items that keep a history: issues, tasks and milestones (not notes).</summary>
    public static bool HasHistory(Item? item) => item is Issue or TaskItem;

    /// <summary>Context menu "Show history" of an item node.</summary>
    [RelayCommand]
    private Task ShowHistory(TreeNodeViewModel? node) =>
        node is ItemNodeVm { Model: var item } && HasHistory(item) ? ShowHistoryAsync(item) : Task.CompletedTask;

    /// <summary>Shows the history page of <paramref name="item"/>, asking about unsaved changes of the open page first.</summary>
    public Task ShowHistoryAsync(Item item) => RunAsync("Show history", async () =>
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!HasHistory(item) || item.List is null)
        {
            return;
        }

        if (_navigation.IsCurrent(new ItemHistoryTarget(item)) || await _navigation.ConfirmLeaveAsync())
        {
            _navigation.NavigateToHistory(item);
        }
    });

    /// <summary>
    /// Asks, then brings <paramref name="item"/> back to <paramref name="version"/>; the current
    /// version stays in the history. Returns true when it was restored.
    /// </summary>
    public async Task<bool> RestoreVersionAsync(Item item, HistoryEntry version)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(version);
        bool restored = false;
        await RunAsync("Restore version", async () =>
        {
            IOrganizerRepository repo = RequireRepository();
            if (!await _dialogs.ConfirmAsync(
                    $"Restore this version of '{ItemTexts.Name(item)}'?",
                    $"Its title, body and fields from {ListOptions.Exact(version.At)} replace the current ones. "
                    + "The current version stays in the history, so this can be undone the same way.",
                    "Restore"))
            {
                return;
            }

            await repo.RestoreVersionAsync(item, version);
            restored = true;
            ShowMessage(InfoBarSeverity.Success, "Version restored", $"'{ItemTexts.Name(item)}' is back as it was {ListOptions.Relative(version.At)}.");
        });
        return restored;
    }
}
