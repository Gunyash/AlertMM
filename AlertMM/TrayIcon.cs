using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace AlertMM;

internal sealed class TrayIcon : IDisposable
{
    private const uint AddIcon = 0;
    private const uint DeleteIcon = 2;
    private const uint SetIconFocus = 3;
    private const uint SetIconVersion = 4;
    private const uint IconVersion = 4;
    private const uint IconId = 1;
    private const uint NotifyWithMessage = 0x1;
    private const uint NotifyWithIcon = 0x2;
    private const uint NotifyWithTooltip = 0x4;
    private const uint ShowStandardTooltip = 0x80;
    private const uint WindowDestroyed = 0x0082;
    private const uint ContextMenuRequested = 0x007B;
    private const uint LeftButtonUp = 0x0202;
    private const uint RightButtonUp = 0x0205;
    private const uint IconSelected = 0x0400;
    private const uint IconKeyboardSelected = 0x0401;
    private const uint OpenCommand = 1;
    private const uint ExitCommand = 2;

    private readonly nint _window;
    private readonly Action _open;
    private readonly Action _exit;
    private readonly DispatcherQueue _dispatcher;
    private readonly WindowSubclass _subclass;
    private uint _notifyMessage;
    private uint _taskbarCreated;
    private nint _icon;
    private bool _ownsIcon;
    private bool _subclassInstalled;
    private bool _shown;
    private bool _usesVersion4;
    private bool _menuOpen;
    private bool _disposed;

    public TrayIcon(nint window, Action open, Action exit)
    {
        _window = window;
        _open = open;
        _exit = exit;
        _dispatcher = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("The tray icon must be created on the window's UI thread.");
        _subclass = OnWindowMessage;
    }

    public bool TryShow()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_shown) return true;

        if (!_subclassInstalled)
        {
            _notifyMessage = RegisterWindowMessageW("AlertMM.TrayIcon.Notify");
            _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            _subclassInstalled = _notifyMessage != 0 && _taskbarCreated != 0 &&
                SetWindowSubclass(_window, _subclass, 1, 0);
            if (!_subclassInstalled) return false;
        }

        if (_icon == 0) LoadTrayIcon();
        if (_icon == 0) return false;

        var data = CreateIconData();
        data.Flags = NotifyWithMessage | NotifyWithIcon | NotifyWithTooltip | ShowStandardTooltip;
        data.CallbackMessage = _notifyMessage;
        data.Icon = _icon;
        data.Tooltip = "AlertMM";
        if (!Shell_NotifyIconW(AddIcon, ref data)) return false;

        _shown = true;
        data.Version = IconVersion;
        _usesVersion4 = Shell_NotifyIconW(SetIconVersion, ref data);
        return true;
    }

    public void Hide()
    {
        if (!_shown) return;
        _shown = false;
        var data = CreateIconData();
        Shell_NotifyIconW(DeleteIcon, ref data);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Hide();
        if (_subclassInstalled)
        {
            RemoveWindowSubclass(_window, _subclass, 1);
            _subclassInstalled = false;
        }

        if (_ownsIcon) DestroyIcon(_icon);
        _icon = 0;
    }

    private nint OnWindowMessage(nint window, uint message, nuint wParam, nint lParam, nuint subclassId, nuint reference)
    {
        if (message == WindowDestroyed)
        {
            Dispose();
        }
        else if (message == _taskbarCreated && _shown)
        {
            // Explorer drops notification-area icons when it restarts.
            _shown = false;
            if (!TryShow()) _dispatcher.TryEnqueue(() => _open());
        }
        else if (message == _notifyMessage && _shown)
        {
            uint icon = _usesVersion4 ? (uint)((nuint)lParam >> 16) & 0xffff : (uint)wParam;
            if (icon == IconId)
            {
                uint interaction = (uint)lParam & 0xffff;
                if (interaction is LeftButtonUp or IconSelected or IconKeyboardSelected)
                {
                    _dispatcher.TryEnqueue(() =>
                    {
                        if (_shown && !_menuOpen) _open();
                    });
                }
                else if (interaction == ContextMenuRequested || (!_usesVersion4 && interaction == RightButtonUp))
                {
                    _dispatcher.TryEnqueue(ShowMenu);
                }

                return 0;
            }
        }

        return DefSubclassProc(window, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        if (!_shown || _menuOpen) return;

        nint menu = CreatePopupMenu();
        if (menu == 0) return;
        _menuOpen = true;
        uint selected;
        try
        {
            if (!AppendMenuW(menu, 0, OpenCommand, "Открыть AlertMM") ||
                !AppendMenuW(menu, 0, ExitCommand, "Выход")) return;

            SetMenuDefaultItem(menu, OpenCommand, false);
            if (!TryGetMenuAnchor(out var anchor)) return;

            const uint menuRightButton = 0x0002;
            const uint menuReturnCommand = 0x0100;
            const uint menuNoNotify = 0x0080;
            SetForegroundWindow(_window);
            selected = TrackPopupMenuEx(menu, menuRightButton | menuReturnCommand | menuNoNotify,
                anchor.X, anchor.Y, _window, 0);
            // Let Explorer finish the foreground-menu transition before the next invocation.
            PostMessageW(_window, 0, 0, 0);
        }
        finally
        {
            _menuOpen = false;
            DestroyMenu(menu);
        }

        if (!_shown) return;
        if (selected == OpenCommand) _open();
        else if (selected == ExitCommand) _exit();
        else
        {
            var data = CreateIconData();
            Shell_NotifyIconW(SetIconFocus, ref data);
        }
    }

    private bool TryGetMenuAnchor(out Point point)
    {
        var identifier = new IconIdentifier
        {
            Size = (uint)Marshal.SizeOf<IconIdentifier>(), Window = _window, Id = IconId
        };
        if (Shell_NotifyIconGetRect(ref identifier, out var bounds) == 0)
        {
            point = new Point { X = (bounds.Left + bounds.Right) / 2, Y = (bounds.Top + bounds.Bottom) / 2 };
            return true;
        }

        return GetCursorPos(out point);
    }

    private void LoadTrayIcon()
    {
        try
        {
            var png = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "Square44x44Logo.png"));
            int pixels = Math.Max(16, (int)Math.Round(16 * NativeWindow.GetWindowDpi(_window) / 96.0));
            _icon = CreateIconFromResourceEx(png, (uint)png.Length, true, 0x00030000, pixels, pixels, 0);
            _ownsIcon = _icon != 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A direct developer launch can have no package assets on disk.
        }

        if (_icon == 0) _icon = LoadIconW(0, (nint)32512); // IDI_APPLICATION, a shared handle.
    }

    private IconData CreateIconData() => new()
    {
        Size = (uint)Marshal.SizeOf<IconData>(), Window = _window, Id = IconId,
        Tooltip = string.Empty, Info = string.Empty, InfoTitle = string.Empty
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tooltip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconIdentifier
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public Guid Guid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rectangle { public int Left, Top, Right, Bottom; }

    private delegate nint WindowSubclass(nint window, uint message, nuint wParam, nint lParam, nuint subclassId, nuint reference);

    [DllImport("shell32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint message, ref IconData data);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int Shell_NotifyIconGetRect(ref IconIdentifier identifier, out Rectangle bounds);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, WindowSubclass subclass, nuint id, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, WindowSubclass subclass, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(nint menu, uint flags, nuint command, string label);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMenuDefaultItem(nint menu, uint command, [MarshalAs(UnmanagedType.Bool)] bool byPosition);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CreateIconFromResourceEx(byte[] bits, uint size, [MarshalAs(UnmanagedType.Bool)] bool icon,
        uint version, int width, int height, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint LoadIconW(nint instance, nint name);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);
}
