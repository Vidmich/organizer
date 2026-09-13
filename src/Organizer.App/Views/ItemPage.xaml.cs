using CommunityToolkit.WinUI.Controls;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Organizer.App.Services;
using Organizer.App.ViewModels;
using Organizer.Core.Model;
using Windows.System;

namespace Organizer.App.Views;

/// <summary>
/// The item editor. Navigated to with the <see cref="Item"/> (or an <see cref="ItemDraft"/> for a
/// new item) as parameter; the <see cref="ItemPageViewModel"/> lives as long as the page is on
/// screen and vetoes leaving while it has unsaved changes (<see cref="INavigationGuard"/>).
/// </summary>
public sealed partial class ItemPage : Page, INavigationGuard
{
    private ItemPageViewModel? _viewModel;
    private ILogger<ItemPage>? _logger;

    public ItemPage()
    {
        InitializeComponent();
        foreach (KeyboardAccelerator accelerator in BodyBox.KeyboardAccelerators)
        {
            accelerator.ScopeOwner = BodyBox; // Ctrl+B / Ctrl+I only while the body has focus
        }
    }

    /// <summary>Set in <see cref="OnNavigatedTo"/>, before the bindings run; x:Bind tolerates the null before that.</summary>
    public ItemPageViewModel ViewModel => _viewModel!;

    public Task<bool> ConfirmLeaveAsync() => _viewModel?.ConfirmLeaveAsync() ?? Task.FromResult(true);

    public bool HasUnsavedChanges => _viewModel is { IsDirty: true, IsDeleted: false };

    public bool IsShowing(object target) => _viewModel is not null && target switch
    {
        Item item => _viewModel.IsSameItem(item),
        ItemDraft draft => _viewModel.IsSameItem(draft.Template),
        _ => false,
    };

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _logger = App.Current.Services.GetRequiredService<ILogger<ItemPage>>();
        _viewModel = e.Parameter switch
        {
            Item item => ActivatorUtilities.CreateInstance<ItemPageViewModel>(App.Current.Services, item),
            ItemDraft draft => ActivatorUtilities.CreateInstance<ItemPageViewModel>(App.Current.Services, draft),
            _ => throw new ArgumentException("ItemPage needs an Item or an ItemDraft as navigation parameter.", nameof(e)),
        };

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.EditorFocusRequested += OnEditorFocusRequested;
        Owner.ContentFocusRequested += OnContentFocusRequested;
        Bindings.Update();
        ApplyViewMode();
        Loaded += OnFirstLoaded;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        Owner.ContentFocusRequested -= OnContentFocusRequested;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.EditorFocusRequested -= OnEditorFocusRequested;
            _viewModel.Dispose();
        }
    }

    private static MainViewModel Owner => App.Current.Services.GetRequiredService<MainViewModel>();

    private void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoaded;
        // Enter / double-click asked for the editor; plain tree navigation (arrow keys) keeps its focus.
        if (Owner.TakeContentFocusRequest())
        {
            ViewModel.FocusEditor();
        }
    }

    /// <summary>Enter on the tree node of the item that is already open: focus the editor now.</summary>
    private void OnContentFocusRequested(object? sender, object? target)
    {
        if (IsLoaded && target is not null && IsShowing(target) && Owner.TakeContentFocusRequest())
        {
            ViewModel.FocusEditor();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ItemPageViewModel.ViewMode))
        {
            ApplyViewMode();
        }
    }

    private void OnEditorFocusRequested(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        if (ViewModel.IsEditorVisible)
        {
            BodyBox.Focus(FocusState.Programmatic);
        }
        else if (ViewModel.IsHybrid)
        {
            Preview.FocusEditor();
        }
        else
        {
            TitleBox.Focus(FocusState.Programmatic);
        }
    });

    // ----- layout -------------------------------------------------------------------------------

    /// <summary>Star columns keep their share even when their content is collapsed, so the widths are set explicitly.</summary>
    private void ApplyViewMode()
    {
        switch (ViewModel.ViewMode)
        {
            case EditorViewMode.Edit:
                EditorColumn.Width = new GridLength(1, GridUnitType.Star);
                PreviewColumn.Width = new GridLength(0);
                break;
            case EditorViewMode.Preview:
            case EditorViewMode.Hybrid:
                EditorColumn.Width = new GridLength(0);
                PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
                break;
            default:
                EditorColumn.Width = new GridLength(1, GridUnitType.Star);
                PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
                break;
        }
    }

    // ----- keyboard -----------------------------------------------------------------------------

    private void SaveAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (ViewModel.SaveCommand.CanExecute(null))
        {
            ViewModel.SaveCommand.Execute(null);
        }
    }

    private void TitleBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            // Enter in the title moves on to the body instead of doing nothing.
            e.Handled = true;
            if (ViewModel.IsHybrid)
            {
                Preview.FocusEditor();
            }
            else
            {
                BodyBox.Focus(FocusState.Keyboard);
            }
        }
    }

    private void BodyBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Tab || IsDown(VirtualKey.Shift) || IsDown(VirtualKey.Control) || BodyBox.IsReadOnly)
        {
            return; // Shift+Tab keeps moving the focus backwards
        }

        e.Handled = true;
        if (BodyBox.SelectionLength > 0 && BodyBox.SelectedText.Contains('\r'))
        {
            IndentSelection(BodyBox, "  ");
        }
        else
        {
            InsertText(BodyBox, "  ");
        }
    }

    private void BoldAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        WrapSelection(BodyBox, "**");
    }

    private void ItalicAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        WrapSelection(BodyBox, "_");
    }

    private static bool IsDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <summary>Replaces the selection with <paramref name="text"/> and puts the caret after it (undoable like typing).</summary>
    private static void InsertText(TextBox box, string text)
    {
        int start = box.SelectionStart;
        box.SelectedText = text;
        box.SelectionStart = start + text.Length;
        box.SelectionLength = 0;
    }

    /// <summary>Prefixes every line of a multi-line selection with <paramref name="indent"/> and keeps the lines selected.</summary>
    private static void IndentSelection(TextBox box, string indent)
    {
        int start = box.SelectionStart;
        string selected = box.SelectedText;
        string indented = indent + selected.Replace("\r", "\r" + indent, StringComparison.Ordinal);
        box.SelectedText = indented;
        box.SelectionStart = start;
        box.SelectionLength = indented.Length;
    }

    /// <summary>Surrounds the selection with <paramref name="marker"/>, or removes it when already there; keeps the text selected.</summary>
    private static void WrapSelection(TextBox box, string marker)
    {
        int start = box.SelectionStart;
        string selected = box.SelectedText;
        if (selected.Length >= 2 * marker.Length && selected.StartsWith(marker, StringComparison.Ordinal) && selected.EndsWith(marker, StringComparison.Ordinal))
        {
            string inner = selected[marker.Length..^marker.Length];
            box.SelectedText = inner;
            box.SelectionStart = start;
            box.SelectionLength = inner.Length;
            return;
        }

        box.SelectedText = marker + selected + marker;
        box.SelectionStart = start + marker.Length;
        box.SelectionLength = selected.Length;
    }

    // ----- chips --------------------------------------------------------------------------------

    // The sender is the inner AutoSuggestBox of the token control.
    private void LabelsBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            LabelsBox.SuggestedItemsSource = ViewModel.SuggestLabels(sender.Text);
        }
    }

    private void TagsBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            TagsBox.SuggestedItemsSource = ViewModel.SuggestTags(sender.Text);
        }
    }

    /// <summary>Trims typed tokens and refuses blanks and duplicates (case-insensitive).</summary>
    private void ChipsBox_TokenItemAdding(TokenizingTextBox sender, TokenItemAddingEventArgs args)
    {
        string text = (args.Item as string ?? args.TokenText ?? "").Trim();
        if (text.Length == 0)
        {
            args.Cancel = true;
            return;
        }

        if (sender.ItemsSource is IEnumerable<string> existing && existing.Contains(text, StringComparer.OrdinalIgnoreCase))
        {
            args.Cancel = true;
            return;
        }

        args.Item = text;
    }

    // ----- hybrid editor ------------------------------------------------------------------------

    private void Preview_SourceEdited(object? sender, HybridEdit edit) => ViewModel.ApplyHybridEdit(edit);

    private void Preview_SaveRequested(object? sender, EventArgs e)
    {
        if (ViewModel.SaveCommand.CanExecute(null))
        {
            ViewModel.SaveCommand.Execute(null);
        }
    }

    // ----- preview links ------------------------------------------------------------------------

    /// <summary>A click (or Enter) on a row of the milestone's tasks opens that task; the checkbox handles its own clicks.</summary>
    private void MilestoneTasksView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MilestoneTaskVm row)
        {
            ViewModel.OpenMilestoneTaskCommand.Execute(row);
        }
    }

    private void Preview_LinkActivated(object? sender, string href)
    {
        try
        {
            if (ViewModel.OpenOrganizerLink(href))
            {
                return;
            }

            if (Uri.TryCreate(href, UriKind.Absolute, out Uri? absolute) && !absolute.Host.Equals(MarkdownPreview.VirtualHost, StringComparison.OrdinalIgnoreCase))
            {
                ShellLauncher.OpenUrl(absolute);
                return;
            }

            // Relative link (or one already resolved against the virtual host): a file next to the item.
            string relative = absolute is null ? href : absolute.AbsolutePath.TrimStart('/');
            string path = Path.GetFullPath(Path.Combine(ViewModel.BaseFolder, Uri.UnescapeDataString(relative.Split('#', '?')[0])));
            if (File.Exists(path))
            {
                ShellLauncher.OpenFile(path);
            }
            else if (Directory.Exists(path))
            {
                ShellLauncher.OpenFolder(path);
            }
            else
            {
                App.Current.Services.GetRequiredService<MainViewModel>().ShowMessage(InfoBarSeverity.Warning, "Link target not found", path);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Opening link {Href} failed", href);
            App.Current.Services.GetRequiredService<MainViewModel>().ShowMessage(InfoBarSeverity.Error, "Cannot open link", ex.Message);
        }
    }
}
