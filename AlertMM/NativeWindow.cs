using System.Runtime.InteropServices;

namespace AlertMM;

internal static class NativeWindow
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;
    private const uint NoMoveOrSize = 0x0003;
    private static readonly nint Topmost = new(-1);

    public static bool SetKeepAwake(bool enabled) =>
        SetThreadExecutionState(Continuous | (enabled ? SystemRequired : 0)) != 0;

    public static uint GetWindowDpi(nint window) => GetDpiForWindow(window);

    public static void ShowTopmost(nint window)
    {
        SetWindowPos(window, Topmost, 0, 0, 0, 0, NoMoveOrSize);
        SetForegroundWindow(window);
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
}
