using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;

namespace Organizer.App.Services;

/// <summary><see cref="IDialogService"/> over <see cref="ContentDialog"/>. <see cref="XamlRoot"/> is set by the main window once its content is loaded.</summary>
public sealed class DialogService : IDialogService
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Root the dialogs are shown in; null until the window content exists.</summary>
    public XamlRoot? XamlRoot { get; set; }

    public async Task<bool> ConfirmAsync(string title, string message, string primaryText = "OK", bool destructive = false, string closeText = "Cancel")
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primaryText,
            CloseButtonText = closeText,
            DefaultButton = destructive ? ContentDialogButton.Close : ContentDialogButton.Primary,
        };

        if (destructive && Application.Current.Resources.TryGetValue("AccentButtonStyle", out object? style))
        {
            dialog.PrimaryButtonStyle = (Style)style;
        }

        return await ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    public async Task<string?> PromptAsync(string title, string label, string? initialValue = null, string primaryText = "OK", Func<string, string?>? validate = null)
    {
        var input = new TextBox { Text = initialValue ?? "", Header = label, MinWidth = 320 };
        var error = new TextBlock
        {
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        var panel = new StackPanel();
        panel.Children.Add(input);
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = primaryText,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };

        void Validate()
        {
            string? message = validate?.Invoke(input.Text);
            error.Text = message ?? "";
            error.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
            dialog.IsPrimaryButtonEnabled = message is null;
        }

        input.TextChanged += (_, _) => Validate();
        input.Loaded += (_, _) =>
        {
            input.Focus(FocusState.Programmatic);
            input.SelectAll();
        };
        Validate();

        return await ShowAsync(dialog) == ContentDialogResult.Primary ? input.Text : null;
    }

    public async Task<SaveChoice> AskSaveAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Don't save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };

        return await ShowAsync(dialog) switch
        {
            ContentDialogResult.Primary => SaveChoice.Save,
            ContentDialogResult.Secondary => SaveChoice.Discard,
            _ => SaveChoice.Cancel,
        };
    }

    public async Task<string?> PickFolderAsync(string? initialFolder = null)
    {
        XamlRoot root = XamlRoot ?? throw new InvalidOperationException("No window to show the picker for.");
        var picker = new FolderPicker(root.ContentIslandEnvironment.AppWindowId)
        {
            ViewMode = PickerViewMode.List,
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
        };
        if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
        {
            picker.SuggestedFolder = initialFolder;
        }

        PickFolderResult? result = await picker.PickSingleFolderAsync();
        return string.IsNullOrEmpty(result?.Path) ? null : result.Path;
    }

    public async Task ShowErrorAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        await ShowAsync(dialog);
    }

    private async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        XamlRoot root = XamlRoot ?? throw new InvalidOperationException("No window to show the dialog in.");
        dialog.XamlRoot = root;
        dialog.RequestedTheme = root.Content is FrameworkElement fe ? fe.ActualTheme : ElementTheme.Default;

        await _gate.WaitAsync();
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            _gate.Release();
        }
    }
}
