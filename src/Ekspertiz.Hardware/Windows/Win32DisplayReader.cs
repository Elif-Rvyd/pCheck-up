using System.Runtime.InteropServices;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Hardware.Windows;

/// <summary>
/// Windows GDI / User32 API üzerinden fiziksel olarak aktif bağlı monitörlerin
/// koordinatlarını, piksel çözünürlüklerini, etkin Hz değerlerini ve Windows ekran adlarını (\\.\DISPLAY1 vb.) okur.
/// </summary>
public static class Win32DisplayReader
{
    private const int EnumCurrentSettings = -1;
    private const int MonitorDefaultToNull = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor;
        public Rect WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDeviceW
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevModeW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref Rect lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MonitorInfoEx lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string lpszDeviceName, int iModeNum, ref DevModeW lpDevMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DisplayDeviceW lpDisplayDevice, uint dwFlags);

    public sealed record Win32MonitorRecord(
        DisplayDescriptor Descriptor,
        string? MonitorDeviceIdPath,
        string? MonitorFriendlyString);

    public static IReadOnlyList<Win32MonitorRecord> GetConnectedMonitors()
    {
        var list = new List<Win32MonitorRecord>();

        MonitorEnumProc callback = (IntPtr hMonitor, IntPtr hdcMonitor, ref Rect lprcMonitor, IntPtr dwData) =>
        {
            var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
            if (!GetMonitorInfoW(hMonitor, ref info))
            {
                return true;
            }

            var isPrimary = (info.Flags & 1) != 0;
            var width = info.Monitor.Right - info.Monitor.Left;
            var height = info.Monitor.Bottom - info.Monitor.Top;
            var boundsX = info.Monitor.Left;
            var boundsY = info.Monitor.Top;
            var hz = 60;

            var devMode = new DevModeW { dmSize = (ushort)Marshal.SizeOf<DevModeW>() };
            if (EnumDisplaySettingsW(info.DeviceName, EnumCurrentSettings, ref devMode))
            {
                if (devMode.dmPelsWidth > 0 && devMode.dmPelsHeight > 0)
                {
                    width = (int)devMode.dmPelsWidth;
                    height = (int)devMode.dmPelsHeight;
                    boundsX = devMode.dmPositionX;
                    boundsY = devMode.dmPositionY;
                }

                if (devMode.dmDisplayFrequency > 1)
                {
                    hz = (int)devMode.dmDisplayFrequency;
                }
            }

            string? pnpDeviceId = null;
            string? friendly = null;
            var monDev = new DisplayDeviceW { cb = Marshal.SizeOf<DisplayDeviceW>() };
            if (EnumDisplayDevicesW(info.DeviceName, 0, ref monDev, 1)) // EDD_GET_DEVICE_INTERFACE_NAME = 1
            {
                pnpDeviceId = monDev.DeviceID;
                friendly = monDev.DeviceString;
            }

            var descriptor = new DisplayDescriptor
            {
                WindowsDeviceName = info.DeviceName,
                IsPrimary = isPrimary,
                BoundsX = boundsX,
                BoundsY = boundsY,
                WidthPx = width,
                HeightPx = height,
                RefreshRateHz = hz
            };

            list.Add(new Win32MonitorRecord(descriptor, pnpDeviceId, friendly));
            return true;
        };

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        return list;
    }
}
