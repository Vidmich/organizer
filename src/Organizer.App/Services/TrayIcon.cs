using System.Runtime.InteropServices;

namespace Organizer.App.Services;

/// <summary>One entry of the tray menu; <see cref="Invoke"/> null with an empty text is a separator.</summary>
public sealed record TrayMenuItem(string Text, Action? Invoke, bool IsChecked = false, bool IsDefault = false)
{
    public static TrayMenuItem Separator { get; } = new("", null);

    public bool IsSeparator => Text.Length == 0 && Invoke is null;
}

/// <summary>
/// A notification area icon over <c>Shell_NotifyIcon</c>, owned by a hidden top-level window on the
/// UI thread (a message-only window would not receive the <c>TaskbarCreated</c> broadcast that asks
/// to re-add the icon after Explorer restarts). The context menu is a Win32 popup menu, so it works
/// while the main window is hidden. All members must be used on the thread that created the icon.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const uint IconId = 1;
    private const uint WM_TRAYICON = 0x8000 + 1; // WM_APP + 1
    private const uint WM_NULL = 0x0000;
    private const uint WM_CONTEXTMENU = 0x007B;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint NIN_SELECT = 0x0400;
    private const uint NIN_KEYSELECT = 0x0401;
    private const uint NOTIFYICON_VERSION_4 = 4;
    private const int MaxTooltipLength = 127;

    private static readonly uint WM_TASKBARCREATED = NativeMethods.RegisterWindowMessageW("TaskbarCreated");
    private static readonly NativeMethods.WndProc WindowProcedure = WndProc; // keeps the delegate alive for the window class
    private static readonly Dictionary<nint, TrayIcon> Instances = [];
    private static ushort _classAtom;

    private readonly nint _hwnd;
    private readonly nint _icon;
    private readonly bool _ownsIcon;
    private string _tooltip = "";
    private bool _added;
    private bool _disposed;

    /// <summary>Creates the hidden window and adds the icon.</summary>
    /// <param name="iconPath">An <c>.ico</c> file; the generic application icon is used when it cannot be loaded.</param>
    public TrayIcon(string iconPath, string tooltip)
    {
        RegisterClass();
        _hwnd = NativeMethods.CreateWindowExW(0, ClassName, "Organizer tray", 0, 0, 0, 0, 0, 0, 0, 0, 0);
        if (_hwnd == 0)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "The tray window could not be created.");
        }

        Instances[_hwnd] = this;
        (_icon, _ownsIcon) = LoadIcon(iconPath);
        _tooltip = Clip(tooltip);
        Add();
    }

    /// <summary>Left click, Enter/Space on the keyboard-selected icon, double click.</summary>
    public event EventHandler? Selected;

    /// <summary>Right click or the menu key; the handler typically calls <see cref="ShowMenu"/>.</summary>
    public event EventHandler? ContextMenuRequested;

    public string Tooltip
    {
        get => _tooltip;
        set
        {
            value = Clip(value ?? "");
            if (_tooltip == value)
            {
                return;
            }

            _tooltip = value;
            if (_added)
            {
                Notify(NativeMethods.NIM_MODIFY, NativeMethods.NIF_TIP | NativeMethods.NIF_SHOWTIP);
            }
        }
    }

    /// <summary>
    /// Shows <paramref name="items"/> as a popup menu at the cursor and runs the chosen entry. Blocks
    /// (in a nested message loop) until the menu closes.
    /// </summary>
    public void ShowMenu(IReadOnlyList<TrayMenuItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        ObjectDisposedException.ThrowIf(_disposed, this);

        nint menu = NativeMethods.CreatePopupMenu();
        if (menu == 0)
        {
            return;
        }

        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                TrayMenuItem item = items[i];
                uint id = (uint)i + 1;
                if (item.IsSeparator)
                {
                    NativeMethods.AppendMenuW(menu, NativeMethods.MF_SEPARATOR, 0, null);
                    continue;
                }

                uint flags = NativeMethods.MF_STRING
                    | (item.IsChecked ? NativeMethods.MF_CHECKED : 0)
                    | (item.Invoke is null ? NativeMethods.MF_GRAYED : 0);
                NativeMethods.AppendMenuW(menu, flags, id, item.Text);
                if (item.IsDefault)
                {
                    NativeMethods.SetMenuDefaultItem(menu, id, 0);
                }
            }

            NativeMethods.GetCursorPos(out NativeMethods.POINT cursor);
            // The popup only closes on an outside click while the owner window is in the foreground;
            // the WM_NULL afterwards is the documented nudge for the same reason.
            NativeMethods.SetForegroundWindow(_hwnd);
            uint chosen = NativeMethods.TrackPopupMenuEx(
                menu,
                NativeMethods.TPM_LEFTALIGN | NativeMethods.TPM_BOTTOMALIGN | NativeMethods.TPM_RIGHTBUTTON | NativeMethods.TPM_RETURNCMD,
                cursor.X,
                cursor.Y,
                _hwnd,
                0);
            NativeMethods.PostMessageW(_hwnd, WM_NULL, 0, 0);
            if (chosen >= 1 && chosen <= items.Count)
            {
                items[(int)chosen - 1].Invoke?.Invoke();
            }
        }
        finally
        {
            NativeMethods.DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_added)
        {
            Notify(NativeMethods.NIM_DELETE, 0);
            _added = false;
        }

        Instances.Remove(_hwnd);
        NativeMethods.DestroyWindow(_hwnd);
        if (_ownsIcon)
        {
            NativeMethods.DestroyIcon(_icon);
        }
    }

    // ----- shell calls --------------------------------------------------------------------------

    private void Add()
    {
        _added = Notify(NativeMethods.NIM_ADD, NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP | NativeMethods.NIF_SHOWTIP);
        if (!_added)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "The tray icon could not be added.");
        }

        // Version 4: clicks arrive as NIN_SELECT / WM_CONTEXTMENU with the anchor point in wParam.
        var data = NewData(0);
        data.uVersion = NOTIFYICON_VERSION_4;
        NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_SETVERSION, ref data);
    }

    private bool Notify(uint message, uint flags)
    {
        var data = NewData(flags);
        return NativeMethods.Shell_NotifyIconW(message, ref data);
    }

    private NativeMethods.NOTIFYICONDATAW NewData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NativeMethods.NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = IconId,
        uFlags = flags,
        uCallbackMessage = WM_TRAYICON,
        hIcon = _icon,
        szTip = _tooltip,
        szInfo = "",
        szInfoTitle = "",
    };

    private static string Clip(string text) => text.Length <= MaxTooltipLength ? text : text[..(MaxTooltipLength - 1)] + "…";

    private static (nint Handle, bool Owned) LoadIcon(string iconPath)
    {
        int size = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSMICON);
        if (File.Exists(iconPath))
        {
            nint icon = NativeMethods.LoadImageW(0, iconPath, NativeMethods.IMAGE_ICON, size, size, NativeMethods.LR_LOADFROMFILE);
            if (icon != 0)
            {
                return (icon, true);
            }
        }

        return (NativeMethods.LoadIconW(0, NativeMethods.IDI_APPLICATION), false);
    }

    // ----- window -------------------------------------------------------------------------------

    private const string ClassName = "Organizer.TrayWindow";

    private static void RegisterClass()
    {
        if (_classAtom != 0)
        {
            return;
        }

        var wc = new NativeMethods.WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WindowProcedure),
            hInstance = NativeMethods.GetModuleHandleW(null),
            lpszClassName = ClassName,
        };
        _classAtom = NativeMethods.RegisterClassExW(ref wc);
        if (_classAtom == 0)
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "The tray window class could not be registered.");
        }
    }

    private static nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam)
    {
        if (Instances.TryGetValue(hwnd, out TrayIcon? icon))
        {
            if (msg == WM_TRAYICON)
            {
                icon.OnCallback((uint)(lParam & 0xFFFF));
                return 0;
            }

            if (msg == WM_TASKBARCREATED && !icon._disposed)
            {
                // Explorer restarted: the icon is gone, add it again.
                icon._added = false;
                try
                {
                    icon.Add();
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    // the shell is not ready yet; the next broadcast will try again
                }

                return 0;
            }
        }

        return NativeMethods.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void OnCallback(uint notification)
    {
        switch (notification)
        {
            case NIN_SELECT:
            case NIN_KEYSELECT:
            case WM_LBUTTONDBLCLK:
                Selected?.Invoke(this, EventArgs.Empty);
                break;
            case WM_CONTEXTMENU:
                ContextMenuRequested?.Invoke(this, EventArgs.Empty);
                break;
        }
    }

    private static class NativeMethods
    {
        public const uint NIM_ADD = 0;
        public const uint NIM_MODIFY = 1;
        public const uint NIM_DELETE = 2;
        public const uint NIM_SETVERSION = 4;
        public const uint NIF_MESSAGE = 0x01;
        public const uint NIF_ICON = 0x02;
        public const uint NIF_TIP = 0x04;
        public const uint NIF_SHOWTIP = 0x80;
        public const uint MF_STRING = 0x0000;
        public const uint MF_GRAYED = 0x0001;
        public const uint MF_CHECKED = 0x0008;
        public const uint MF_SEPARATOR = 0x0800;
        public const uint TPM_LEFTALIGN = 0x0000;
        public const uint TPM_RETURNCMD = 0x0100;
        public const uint TPM_RIGHTBUTTON = 0x0002;
        public const uint TPM_BOTTOMALIGN = 0x0020;
        public const uint IMAGE_ICON = 1;
        public const uint LR_LOADFROMFILE = 0x0010;
        public const int SM_CXSMICON = 49;
        public const nint IDI_APPLICATION = 32512;

        public delegate nint WndProc(nint hwnd, uint msg, nuint wParam, nint lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public nint lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public nint hInstance;
            public nint hIcon;
            public nint hCursor;
            public nint hbrBackground;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
            public nint hIconSm;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct NOTIFYICONDATAW
        {
            public uint cbSize;
            public nint hWnd;
            public uint uID;
            public uint uFlags;
            public uint uCallbackMessage;
            public nint hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public uint dwState;
            public uint dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public uint uVersion; // union with uTimeout
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public uint dwInfoFlags;
            public Guid guidItem;
            public nint hBalloonIcon;
        }

        [DllImport("shell32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern nint CreateWindowExW(uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle, int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyWindow(nint hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern nint DefWindowProcW(nint hWnd, uint msg, nuint wParam, nint lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint RegisterWindowMessageW(string lpString);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

        [DllImport("user32.dll")]
        public static extern nint CreatePopupMenu();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyMenu(nint hMenu);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AppendMenuW(nint hMenu, uint uFlags, nuint uIDNewItem, string? lpNewItem);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetMenuDefaultItem(nint hMenu, uint uItem, uint fByPos);

        [DllImport("user32.dll")]
        public static extern uint TrackPopupMenuEx(nint hMenu, uint uFlags, int x, int y, nint hWnd, nint lptpm);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(nint hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern nint LoadImageW(nint hInst, string name, uint type, int cx, int cy, uint fuLoad);

        [DllImport("user32.dll")]
        public static extern nint LoadIconW(nint hInstance, nint lpIconName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyIcon(nint hIcon);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern nint GetModuleHandleW(string? lpModuleName);
    }
}
