using System.Collections.Specialized;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;
using Organizer.App.Services;
using Organizer.App.Views;
using Organizer.Core.Model;

namespace Organizer.App.ViewModels;

/// <summary>
/// Change tracking (dirty state, autosave) and saving the item, with the conflict and
/// rename handling around it.
/// </summary>
public sealed partial class ItemPageViewModel
{
    // ----- change tracking ----------------------------------------------------------------------

    partial void OnTitleChanged(string value)
    {
        MarkChanged();
        UpdateTitleBar();
    }

    partial void OnBodyChanged(string value)
    {
        MarkChanged();
        if (!_loading)
        {
            SchedulePreview();
        }
    }

    /// <summary>
    /// A change typed in the hybrid editor: the body follows it like the text box would. Leaving the
    /// edited block (<see cref="HybridEdit.Commit"/>) renders at once so the block is back in shape
    /// before the next click; keystrokes in between take the usual debounced path.
    /// </summary>
    public void ApplyHybridEdit(HybridEdit edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        if (_disposed || !IsEditable)
        {
            return;
        }

        _bodyFromEditor = true;
        try
        {
            Body = edit.Text;
            if (edit.Commit)
            {
                RenderPreviewNow();
            }
        }
        finally
        {
            _bodyFromEditor = false;
        }
    }

    partial void OnStatusChanged(StatusOption value) => MarkChanged();

    partial void OnPriorityChanged(PriorityOption value) => MarkChanged();

    partial void OnDoneChanged(bool value) => MarkChanged();

    partial void OnDueChanged(DateTimeOffset? value) => MarkChanged();

    partial void OnIsMilestoneChanged(bool value) => MarkChanged();

    partial void OnParentChanged(ParentOption? value) => MarkChanged();

    private void OnChipsChanged(object? sender, NotifyCollectionChangedEventArgs e) => MarkChanged();

    partial void OnViewModeChanged(EditorViewMode value)
    {
        _lastViewMode = value;
        if (IsPreviewVisible && _previewStale)
        {
            RenderPreviewNow();
        }
    }

    partial void OnIsDirtyChanged(bool value) => UpdateTitleBar();

    partial void OnAutosaveChanged(bool value)
    {
        if (_syncingSettings || _settings.Current.Autosave == value)
        {
            return;
        }

        _ = RunAsync("Change autosave setting", () => _settings.UpdateAsync(s => s.Autosave = value));
        if (value && IsDirty)
        {
            ScheduleAutosave();
        }
        else if (!value)
        {
            CancelAutosave();
        }
    }

    private void MarkChanged()
    {
        if (_loading)
        {
            return;
        }

        IsDirty = ComputeDirty();
        if (IsDirty && Autosave && !IsDeleted)
        {
            ScheduleAutosave();
        }
        else if (!IsDirty)
        {
            CancelAutosave();
        }
    }

    private bool ComputeDirty()
    {
        if (Title.Trim() != Model.Title || NormalizedBody != Model.Body || !Tags.SequenceEqual(Model.Tags, StringComparer.Ordinal))
        {
            return true;
        }

        return Model switch
        {
            Issue issue => Status.Value != issue.Status || Priority.Value != issue.Priority || !Labels.SequenceEqual(issue.Labels, StringComparer.Ordinal),
            TaskItem task => Done != task.Done || ToDateOnly(Due) != task.Due || Priority.Value != task.Priority
                || IsMilestone != task.IsMilestone || (IsMilestone ? task.ParentId is not null : Parent?.Id != task.ParentId),
            _ => false,
        };
    }

    private string NormalizedBody => Body.ReplaceLineEndings("\n");

    private void ApplyToModel()
    {
        string title = Title.Trim();
        Model.Title = title.Length == 0 ? "Untitled" : title;
        Model.Body = NormalizedBody;
        Model.Tags = Tags.ToList();
        switch (Model)
        {
            case Issue issue:
                issue.Status = Status.Value;
                issue.Priority = Priority.Value;
                issue.Labels = Labels.ToList();
                break;
            case TaskItem task:
                task.Done = Done;
                task.Due = ToDateOnly(Due);
                task.Priority = Priority.Value;
                task.IsMilestone = IsMilestone;
                task.ParentId = IsMilestone ? null : Parent?.Id;
                break;
        }
    }

    private void UpdateTitleBar() => _owner.SetEditorState(Title.Trim(), IsDirty);

    private static DateTimeOffset? ToDateTimeOffset(DateOnly? date) =>
        date is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)) : null;

    private static DateOnly? ToDateOnly(DateTimeOffset? value) =>
        value is { } v ? DateOnly.FromDateTime(v.LocalDateTime) : null;

    // ----- save ---------------------------------------------------------------------------------

    private void ScheduleAutosave()
    {
        _autosaveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _autosaveCts = cts;
        _ = AutosaveLaterAsync(cts.Token);
    }

    private void CancelAutosave()
    {
        _autosaveCts?.Cancel();
        _autosaveCts = null;
    }

    private async Task AutosaveLaterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(AutosaveDelayMs, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!ct.IsCancellationRequested && CanSave && !HasExternalChange)
        {
            await SaveAsync();
        }
    }

    /// <summary>
    /// The Save button / Ctrl+S: writes the item and, when that worked, closes the editor by showing
    /// the item's list. Autosave and the "Save changes?" prompt use <see cref="SaveAsync"/> directly
    /// and leave the page where it is.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        if (await SaveAsync() && Model.List is not null)
        {
            _owner.ShowLocation(Model); // the folder's page for a note in a folder, else the list's
        }
    }

    /// <summary>
    /// Writes the editor's fields to the file (a draft is created in its list first, see
    /// <see cref="MainViewModel.CommitDraftAsync"/>). Returns true when the item is clean afterwards.
    /// </summary>
    public async Task<bool> SaveAsync()
    {
        if (!CanSave || _repository is null)
        {
            return !IsDirty;
        }

        CancelAutosave();
        var completion = new TaskCompletionSource<bool>();
        _saveInFlight = completion.Task;
        IsSaving = true;
        _saving = true;
        bool clean = false;
        try
        {
            ApplyToModel();
            if (_draftList is { } draftList)
            {
                string defaultTitle = DefaultTitle(Model, draftList.NextId);
                await _owner.CommitDraftAsync(draftList, Model);
                _draftList = null;
                IsDraft = false;
                if (Model.Title == defaultTitle && Model.Title != DefaultTitle(Model, Model.Id))
                {
                    // Someone else took the id the default title was made for; keep it truthful.
                    Model.Title = DefaultTitle(Model, Model.Id);
                    await _repository.SaveItemAsync(Model);
                }
            }
            else
            {
                await _repository.SaveItemAsync(Model);
            }

            HasExternalChange = false;
            _replacement = null;
            RefreshInfo();
            if (Title.Trim() != Model.Title)
            {
                // Blank titles are saved as "Untitled"; show what was written.
                _loading = true;
                Title = Model.Title;
                _loading = false;
            }

            FollowDerivedDone(); // a milestone with tasks keeps the Done its tasks dictate
            RefreshMilestoneTasks(); // the item may have become a milestone, or stopped being one
            clean = true;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Saving {Item} failed", Model);
            _owner.ShowMessage(InfoBarSeverity.Error, "Save failed", ex.Message);
            return false;
        }
        finally
        {
            _saving = false;
            IsSaving = false;
            _saveInFlight = null;
            completion.SetResult(clean);
        }
    }

    /// <summary>Navigation guard: offers to save unsaved changes. False means "stay here".</summary>
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (_saveInFlight is { } saving)
        {
            // A save (Ctrl+S, autosave, a draft being created) is writing right now: judge the
            // state it leaves behind instead of asking about changes on their way to disk.
            await saving;
        }

        if (!IsDirty || IsDeleted)
        {
            return true;
        }

        string name = Title.Trim().Length == 0 ? $"#{Model.Id}" : Title.Trim();
        (string question, string detail) = IsDraft
            ? ($"Create '{name}'?", $"The new {Noun} has not been saved yet.")
            : ($"Save changes to '{name}'?", $"The {Noun} has unsaved changes.");
        switch (await _dialogs.AskSaveAsync(question, detail))
        {
            case SaveChoice.Save:
                return await SaveAsync();
            case SaveChoice.Discard:
                IsDirty = false;
                return true;
            default:
                return false;
        }
    }
}
