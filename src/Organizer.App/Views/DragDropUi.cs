using Microsoft.UI.Xaml;
using Organizer.App.ViewModels;
using Windows.ApplicationModel.DataTransfer;

namespace Organizer.App.Views;

/// <summary>Shared bits of the drag &amp; drop handlers of the tree and the list page.</summary>
internal static class DragDropUi
{
    /// <summary>
    /// The operation reported for drops of tree nodes. <see cref="DataPackageOperation.Move"/> would
    /// make the TreeView's own drop handler re-parent the dragged node inside its collections (it does
    /// that whenever a tree drag ends with Move, even with CanReorderItems off), so those drops are
    /// accepted as Link; the caption says what really happens.
    /// </summary>
    public const DataPackageOperation TreeNodeOperation = DataPackageOperation.Link;

    /// <summary>Reports <paramref name="plan"/> on the drag visual: <paramref name="operation"/> with a caption, or None (with the reason, if any).</summary>
    public static void Describe(DragEventArgs e, DropPlan? plan, DataPackageOperation operation = DataPackageOperation.Move)
    {
        if (plan is { IsAllowed: true })
        {
            e.AcceptedOperation = operation;
            e.DragUIOverride.Caption = plan.Caption;
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsGlyphVisible = operation == DataPackageOperation.Move;
            e.DragUIOverride.IsContentVisible = true;
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
            e.DragUIOverride.Caption = plan?.Caption ?? "";
            e.DragUIOverride.IsCaptionVisible = plan is { Caption.Length: > 0 };
        }
    }

    /// <summary>Runs the plan of a completed drop; the plan's own error handling reports failures.</summary>
    public static void Execute(DragEventArgs e, DropPlan? plan, DataPackageOperation operation = DataPackageOperation.Move)
    {
        if (plan is { IsAllowed: true })
        {
            e.AcceptedOperation = operation;
            _ = plan.Execute!();
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
    }
}
