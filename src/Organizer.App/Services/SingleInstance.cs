using System.Runtime.InteropServices;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace Organizer.App.Services;

/// <summary>What an activation asks for: start hidden, and/or open an <c>organizer://</c> link.</summary>
public sealed record LaunchRequest(bool Minimized, string? Link)
{
    public const string MinimizedSwitch = "--minimized";
    public const string LinkScheme = "organizer://";
    private const string ProtocolSwitch = "----ms-protocol:"; // how the App SDK passes a protocol activation on the command line

    public static LaunchRequest None { get; } = new(false, null);

    /// <summary>Reads the activation this process (or the redirected one) was started with.</summary>
    public static LaunchRequest From(AppActivationArguments? args)
    {
        if (args is null)
        {
            return None;
        }

        switch (args.Kind)
        {
            case ExtendedActivationKind.Protocol when args.Data is IProtocolActivatedEventArgs protocol:
                return new LaunchRequest(false, protocol.Uri.OriginalString);
            case ExtendedActivationKind.Launch when args.Data is ILaunchActivatedEventArgs launch:
                return Parse(launch.Arguments);
            default:
                return None;
        }
    }

    /// <summary>Parses a command line (with or without the executable in front).</summary>
    public static LaunchRequest Parse(string? commandLine)
    {
        bool minimized = false;
        string? link = null;
        foreach (string token in Split(commandLine ?? ""))
        {
            if (token.Equals(MinimizedSwitch, StringComparison.OrdinalIgnoreCase))
            {
                minimized = true;
            }
            else if (token.StartsWith(LinkScheme, StringComparison.OrdinalIgnoreCase))
            {
                link ??= token;
            }
            else if (token.StartsWith(ProtocolSwitch, StringComparison.OrdinalIgnoreCase)
                && token[ProtocolSwitch.Length..].StartsWith(LinkScheme, StringComparison.OrdinalIgnoreCase))
            {
                link ??= token[ProtocolSwitch.Length..];
            }
        }

        return minimized || link is not null ? new LaunchRequest(minimized, link) : None;
    }

    /// <summary>Splits on whitespace, keeping double-quoted parts together (quotes removed).</summary>
    private static IEnumerable<string> Split(string commandLine)
    {
        var token = new System.Text.StringBuilder();
        bool quoted = false;
        bool any = false;
        foreach (char c in commandLine)
        {
            if (c == '"')
            {
                quoted = !quoted;
                any = true;
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any)
                {
                    yield return token.ToString();
                    token.Clear();
                    any = false;
                }
            }
            else
            {
                token.Append(c);
                any = true;
            }
        }

        if (any)
        {
            yield return token.ToString();
        }
    }
}

/// <summary>
/// One process per user: the first instance registers a key, later ones hand their activation
/// (command line, protocol) over to it and exit. Decided in <c>Main</c>, before XAML starts.
/// </summary>
public static class SingleInstance
{
    private const string Key = "Organizer.Main";

    /// <summary>Raised on a thread-pool thread when another launch was redirected here.</summary>
    public static event EventHandler<LaunchRequest>? Activated;

    /// <summary>The activation this process was started with.</summary>
    public static LaunchRequest CurrentRequest { get; private set; } = LaunchRequest.None;

    /// <summary>
    /// Registers this process as the instance, or forwards its activation to the running one.
    /// Returns true when the caller must exit because the activation was redirected.
    /// </summary>
    public static bool TryRedirect()
    {
        AppActivationArguments args = AppInstance.GetCurrent().GetActivatedEventArgs();
        CurrentRequest = LaunchRequest.From(args);

        AppInstance instance = AppInstance.FindOrRegisterForKey(Key);
        if (instance.IsCurrent)
        {
            instance.Activated += (_, e) => Activated?.Invoke(null, LaunchRequest.From(e));
            return false;
        }

        // Redirection is asynchronous; wait for it on this (STA) thread without blocking COM.
        nint done = NativeMethods.CreateEventW(0, true, false, null);
        try
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await instance.RedirectActivationToAsync(args);
                }
                finally
                {
                    NativeMethods.SetEvent(done);
                }
            });
            NativeMethods.CoWaitForMultipleObjects(0, 10_000, 1, [done], out _);
        }
        finally
        {
            NativeMethods.CloseHandle(done);
        }

        return true;
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern nint CreateEventW(nint lpEventAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset, [MarshalAs(UnmanagedType.Bool)] bool bInitialState, string? lpName);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetEvent(nint hEvent);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(nint hObject);

        [DllImport("ole32.dll")]
        public static extern uint CoWaitForMultipleObjects(uint dwFlags, uint dwTimeout, uint cHandles, nint[] pHandles, out uint lpdwIndex);
    }
}
