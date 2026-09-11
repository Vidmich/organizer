using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Organizer.App.Services;

namespace Organizer.App;

/// <summary>
/// Entry point (the XAML-generated one is disabled in the project file): decides single-instance
/// redirection before the XAML application starts, then runs it like the generated code would.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (SingleInstance.TryRedirect())
        {
            return 0; // another instance took over this activation
        }

        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }
}
