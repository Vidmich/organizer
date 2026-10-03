using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Controls;

namespace Organizer.App.ViewModels;

/// <summary>
/// Runs what the user started (a command, a drop, a save) and reports a failure instead of letting
/// it escape: logged as an error and shown in the message bar as "<c>{action} failed</c>" with the
/// exception's message. The view models' <c>RunAsync</c> / <c>Run</c> forward here.
/// </summary>
internal sealed class ActionReporter(ILogger logger, Action<InfoBarSeverity, string, string> showMessage, Func<string>? where = null)
{
    public async Task RunAsync(string action, Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception ex)
        {
            Report(action, ex);
        }
    }

    public void Run(string action, Action work)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            Report(action, ex);
        }
    }

    private void Report(string action, Exception ex)
    {
        if (where is null)
        {
            logger.LogError(ex, "{Action} failed", action);
        }
        else
        {
            logger.LogError(ex, "{Action} failed in {Where}", action, where());
        }

        showMessage(InfoBarSeverity.Error, $"{action} failed", ex.Message);
    }
}
