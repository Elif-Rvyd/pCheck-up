using System.Management;
using System.Text.RegularExpressions;

namespace Ekspertiz.Hardware.Windows;

public sealed partial class WindowsHardwareInventoryProbe
{
    private sealed record VolumeSpace(string Name, long Total, long Free);

    /// <summary>Fiziksel disk numarasına göre harfli bölümlerin alanı. Okunamazsa boş döner.</summary>
    private static Dictionary<int, List<VolumeSpace>> ReadVolumesByDisk()
    {
        var result = new Dictionary<int, List<VolumeSpace>>();
        try
        {
            using var searcher = CreateSearcher(@"root\CIMV2", "SELECT Antecedent, Dependent FROM Win32_LogicalDiskToPartition");
            var seen = new HashSet<string>();
            foreach (ManagementObject link in searcher.Get())
            {
                var disk = Regex.Match(link["Antecedent"]?.ToString() ?? "", @"Disk #(\d+)");
                var letter = Regex.Match(link["Dependent"]?.ToString() ?? "", "\"([A-Z]:)\"");
                if (!disk.Success || !letter.Success || !seen.Add(letter.Groups[1].Value)) continue;
                var drive = new DriveInfo(letter.Groups[1].Value);
                if (!drive.IsReady) continue;
                int number = int.Parse(disk.Groups[1].Value);
                if (!result.TryGetValue(number, out var list)) result[number] = list = [];
                list.Add(new VolumeSpace(drive.Name, drive.TotalSize, drive.TotalFreeSpace));
            }
        }
        catch (Exception ex) when (ex is ManagementException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        return result;
    }

    private static Dictionary<int, string> ReadDiskKinds()
    {
        var result = new Dictionary<int, string>();
        try
        {
            using var searcher = CreateSearcher(@"root\Microsoft\Windows\Storage", "SELECT DeviceId, MediaType, BusType FROM MSFT_PhysicalDisk");
            foreach (ManagementObject disk in searcher.Get())
            {
                if (!int.TryParse(disk["DeviceId"]?.ToString(), out int number)) continue;
                var kind = Convert.ToInt32(disk["MediaType"] ?? 0) switch { 3 => "HDD", 4 => "SSD", _ => null };
                var bus = Convert.ToInt32(disk["BusType"] ?? 0) switch { 17 => "NVMe", 11 => "SATA", 7 => "USB", _ => null };
                if (kind is null && bus is null) continue;
                result[number] = string.Join(" ", new[] { bus, kind }.Where(s => s is not null));
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        return result;
    }

    // SMBIOS 3.x "Memory Device — Type" değerleri.
    private static string? MemoryTypeName(object? value) => value is null ? null : Convert.ToInt32(value) switch
    {
        24 => "DDR3", 26 => "DDR4", 29 => "LPDDR3", 30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5", _ => null
    };
}
