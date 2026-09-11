using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Controls;

namespace Organizer.App.ViewModels;

/// <summary>One non-modal message shown as an <see cref="InfoBar"/> above the status bar.</summary>
public sealed partial class InfoMessage : ObservableObject
{
    [ObservableProperty]
    public partial bool IsOpen { get; set; } = true;

    public InfoMessage(InfoBarSeverity severity, string title, string message)
    {
        Severity = severity;
        Title = title;
        Message = message;
    }

    public InfoBarSeverity Severity { get; }

    public string Title { get; }

    public string Message { get; }
}

/// <summary>Parameter of <see cref="MainViewModel.MoveItemCommand"/>.</summary>
public sealed record MoveItemRequest(ItemNodeVm Item, ListNodeVm Target);
