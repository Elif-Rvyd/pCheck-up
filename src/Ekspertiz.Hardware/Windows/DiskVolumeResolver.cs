using System.Management;

namespace Ekspertiz.Hardware.Windows;

public sealed partial class WindowsHardwareInventoryProbe
{
    public Task<string?> ResolvePhysicalDriveAsync(string directory, CancellationToken token) =>
        Task.Run(() =>
        {
            var volume = Path.GetPathRoot(Path.GetFullPath(directory))?.TrimEnd('\\');
            if (volume is not { Length: 2 } || !char.IsAsciiLetter(volume[0]) || volume[1] != ':') return null;
            using var query = CreateSearcher(@"root\CIMV2",
                $"ASSOCIATORS OF {{Win32_LogicalDisk.DeviceID='{volume}'}} WHERE AssocClass=Win32_LogicalDiskToPartition");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var partitions = query.Get();
            foreach (ManagementObject partition in partitions)
            {
                token.ThrowIfCancellationRequested();
                using var drives = partition.GetRelated("Win32_DiskDrive");
                foreach (ManagementObject drive in drives)
                    if (drive["DeviceID"] is string id) ids.Add(id);
            }
            return ids.Count == 1 ? ids.Single() : null;
        }, token);
}
