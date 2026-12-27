using System.Management;

namespace Ekspertiz.Hardware.Windows;

/// <summary>
/// ASUS dizüstülerde işlemci fanı devrini üreticinin Windows arabiriminden okur (yalnızca durum sorgusu).
/// Windows bu arabirimi yalnızca yönetici olarak açılan uygulamalara verir.
/// </summary>
internal static class AsusFanReader
{
    private const uint CpuFan = 0x00110013;
    private static bool _unavailable;

    public static double? TryReadRpm()
    {
        if (_unavailable) return null;
        try
        {
            using var searcher = new ManagementObjectSearcher(@"\\.\root\WMI", "SELECT * FROM AsusAtkWmi_WMNB");
            foreach (ManagementObject device in searcher.Get())
            {
                using (device)
                {
                    using var input = device.GetMethodParameters("DSTS");
                    input["Device_ID"] = CpuFan;
                    using var output = device.InvokeMethod("DSTS", input, null);
                    return Decode(Convert.ToUInt32(output["device_status"]));
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        _unavailable = true;
        return null;
    }

    // Bit 16 aygıtın bulunduğunu, alt 16 bit devrin yüzde birini verir.
    internal static double? Decode(uint status)
    {
        uint hundreds = status & 0xFFFF;
        return (status & 0x10000) != 0 && hundreds is > 0 and < 200 ? hundreds * 100d : null;
    }
}
