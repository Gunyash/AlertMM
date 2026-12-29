using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using AlertMM.Core;

namespace AlertMM;

internal sealed class PhysicalMonitorBrightness(nint logicalMonitor, string devicePath,
    PhysicalMonitorBrightness.NativeBrightness initial)
{
    private const uint DefaultToPrimary = 1;
    private const uint BrightnessCapability = 0x00000002;
    private const uint ActiveDisplayDevice = 1;
    private const uint GetDeviceInterfaceName = 1;

    public static DisplayBrightness? Find()
    {
        nint logical = MonitorFromPoint(default, DefaultToPrimary);
        string? path = GetDisplayIdentity(logical);
        if (path is null || OpenSinglePhysicalMonitor(logical) is not { } monitor) return null;

        try
        {
            if (!GetMonitorCapabilities(monitor.Handle, out uint capabilities, out _) ||
                (capabilities & BrightnessCapability) == 0 || !TryRead(monitor.Handle, out var brightness))
            {
                return null;
            }

            var controller = new PhysicalMonitorBrightness(logical, path, brightness);
            string description = string.IsNullOrWhiteSpace(monitor.Description)
                ? "Основной монитор" : monitor.Description.Trim();
            return new DisplayBrightness(brightness.Percent, 0, 100, description,
                controller.SetBrightness, new QuickBrightness(brightness.Minimum,
                    controller.ReadBrightness, controller.WriteBrightness), controller.RestoreBrightness);
        }
        finally
        {
            DestroyPhysicalMonitor(monitor.Handle);
        }
    }

    private int SetBrightness(int percent) => WriteBrightness(initial.FromPercent(Math.Clamp(percent, 0, 100)));

    private int RestoreBrightness() => WriteBrightness(initial.Level);

    private (uint, int) ReadBrightness()
    {
        var current = AccessBrightness(null);
        return (current.Level, current.Percent);
    }

    private int WriteBrightness(uint level) => AccessBrightness(level).Percent;

    private NativeBrightness AccessBrightness(uint? requested)
    {
        if (OpenSinglePhysicalMonitor(logicalMonitor) is not { } monitor)
        {
            throw new InvalidOperationException("Выбранный монитор недоступен.");
        }

        try
        {
            if (!string.Equals(devicePath, GetDisplayIdentity(logicalMonitor), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Подключение монитора изменилось. Откройте AlertMM заново для выбора экрана.");
            }

            if (!TryRead(monitor.Handle, out var current) || current.Minimum != initial.Minimum ||
                current.Maximum != initial.Maximum)
            {
                throw new InvalidOperationException("Не удалось подтвердить диапазон яркости выбранного монитора.");
            }

            if (requested is not { } level || current.Level == level) return current;
            if (!SetMonitorBrightness(monitor.Handle, level))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Не удалось изменить яркость монитора через DDC/CI.");
            }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt > 0) Thread.Sleep(50);
                if (TryRead(monitor.Handle, out var applied) && applied.Level == level)
                {
                    return applied;
                }
            }

            throw new InvalidOperationException($"Монитор не подтвердил установку яркости {initial.ToPercent(level)}%.");
        }
        finally
        {
            DestroyPhysicalMonitor(monitor.Handle);
        }
    }

    private static bool TryRead(nint monitor, out NativeBrightness brightness)
    {
        brightness = default;
        if (!GetMonitorBrightness(monitor, out uint minimum, out uint level, out uint maximum) ||
            minimum >= maximum || level < minimum || level > maximum)
        {
            return false;
        }

        brightness = new NativeBrightness(minimum, level, maximum);
        return true;
    }

    private static PhysicalMonitor? OpenSinglePhysicalMonitor(nint logical)
    {
        // Mirrored outputs can expose several physical monitors through a single HMONITOR.
        if (logical == 0 || !GetNumberOfPhysicalMonitorsFromHMONITOR(logical, out uint count) || count != 1)
        {
            return null;
        }

        var monitors = new PhysicalMonitor[1];
        return GetPhysicalMonitorsFromHMONITOR(logical, count, monitors) && monitors[0].Handle != 0
            ? monitors[0] : null;
    }

    private static string? GetDisplayIdentity(nint logical)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (logical == 0 || !GetMonitorInfoW(logical, ref info) || string.IsNullOrEmpty(info.DeviceName)) return null;

        var device = new DisplayDevice { Size = (uint)Marshal.SizeOf<DisplayDevice>() };
        string? path = null;
        for (uint index = 0; EnumDisplayDevicesW(info.DeviceName, index, ref device, GetDeviceInterfaceName); index++)
        {
            if ((device.StateFlags & ActiveDisplayDevice) == 0) continue;
            if (path is not null || string.IsNullOrEmpty(device.DeviceId)) return null;
            path = device.DeviceId;
        }

        return path;
    }

    internal readonly record struct NativeBrightness(uint Minimum, uint Level, uint Maximum)
    {
        public int Percent => ToPercent(Level);

        public int ToPercent(uint level) =>
            (int)Math.Round((level - Minimum) * 100.0 / (Maximum - Minimum), MidpointRounding.AwayFromZero);

        public uint FromPercent(int percent) => Minimum +
            (uint)Math.Round((Maximum - Minimum) * (percent / 100.0), MidpointRounding.AwayFromZero);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect Bounds;
        public Rect WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public uint Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? Description;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PhysicalMonitor
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? Description;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromPoint(Point point, uint flags);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevicesW(string adapterName, uint index, ref DisplayDevice device, uint flags);

    [DllImport("dxva2.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint logical, out uint count);

    [DllImport("dxva2.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(nint logical, uint count, [Out] PhysicalMonitor[] monitors);

    [DllImport("dxva2.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyPhysicalMonitor(nint monitor);

    [DllImport("dxva2.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorCapabilities(nint monitor, out uint capabilities, out uint temperatures);

    [DllImport("dxva2.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorBrightness(nint monitor, out uint minimum, out uint level, out uint maximum);

    [DllImport("dxva2.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMonitorBrightness(nint monitor, uint level);
}
