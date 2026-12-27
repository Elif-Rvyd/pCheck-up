using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Ekspertiz.Domain.Rules;

namespace Ekspertiz.Hardware.Windows;

public sealed record WifiAdapter(Guid Id, string Name);

/// <summary>Wi-Fi kartının durumunu Windows'tan okur. Ağ adını ve modem kimliğini okumadığı için konum izni gerekmez.</summary>
public sealed class WifiReader : IDisposable
{
    private const uint RealtimeQuality = 19, ChannelNumber = 8, SignalStrength = 0x10000102;
    private const int InfoSize = 532, StateOffset = 528, Connected = 1;
    private readonly IntPtr _client;
    private readonly Guid _adapter;

    private WifiReader(IntPtr client, Guid adapter) => (_client, _adapter) = (client, adapter);

    /// <returns>Wi-Fi kartı yoksa veya hizmet kapalıysa null.</returns>
    public static WifiReader? Open()
    {
        if (OpenClient() is not { } client) return null;
        var adapters = List(client);
        if (adapters.Count > 0) return new WifiReader(client, (adapters.FirstOrDefault(a => a.State == Connected) is { Name: not null } c ? c : adapters[0]).Id);
        _ = WlanCloseHandle(client, IntPtr.Zero);
        return null;
    }

    public static IReadOnlyList<WifiAdapter> Adapters()
    {
        if (OpenClient() is not { } client) return [];
        try { return List(client).Select(a => new WifiAdapter(a.Id, a.Name)).ToList(); }
        finally { _ = WlanCloseHandle(client, IntPtr.Zero); }
    }

    public void Dispose() => _ = WlanCloseHandle(_client, IntPtr.Zero);

    public WifiReading Read()
    {
        if (!List(_client).Any(a => a.Id == _adapter && a.State == Connected)) return new(false, null, null, null, null);

        // Windows 11 bütün değerleri tek yapıda verir: tür, kalite, alış ve veriş hızı, sonra bağlantının kanalı ve sinyali.
        var live = Query(RealtimeQuality, 10);
        if (live is { Length: >= 10 })
            return new(true, live[9], Math.Min((uint)live[2], (uint)live[3]) / 1000.0, live[7], Generation(live[0]));

        double? link = Network()?.Speed is > 0 and var speed ? speed / 1e6 : null;
        double? frequency = Query(ChannelNumber, 1)?[0] is { } channel ? channel <= 14 ? 2400 : 5200 : null;
        return new(true, Query(SignalStrength, 1)?[0], link, frequency, null);
    }

    /// <summary>Modemin ve bu bilgisayarın Wi-Fi üzerindeki adresleri; yalnızca yerel ölçümde kullanılır, kaydedilmez.</summary>
    public (IPAddress? Modem, IPAddress? Local) Addresses()
    {
        var ip = Network()?.GetIPProperties();
        static bool V4(IPAddress a) => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any);
        return (ip?.GatewayAddresses.Select(g => g.Address).FirstOrDefault(V4), ip?.UnicastAddresses.Select(u => u.Address).FirstOrDefault(V4));
    }

    private NetworkInterface? Network() => NetworkInterface.GetAllNetworkInterfaces()
        .FirstOrDefault(n => Guid.TryParse(n.Id, out var id) && id == _adapter);

    // DOT11_PHY_TYPE
    private static string? Generation(int phy) => phy switch
    {
        7 => "Wi-Fi 4", 8 => "Wi-Fi 5", 10 => "Wi-Fi 6", 11 => "Wi-Fi 7", 4 or 5 or 6 => "Eski Wi-Fi (54 Mbps)", _ => null
    };

    private int[]? Query(uint code, int count)
    {
        var id = _adapter;
        if (WlanQueryInterface(_client, ref id, code, IntPtr.Zero, out var size, out var data, IntPtr.Zero) != 0) return null;
        try
        {
            if (size < count * 4) return null;
            var values = new int[count];
            Marshal.Copy(data, values, 0, count);
            return values;
        }
        finally { WlanFreeMemory(data); }
    }

    private static IntPtr? OpenClient()
    {
        try { return WlanOpenHandle(2, IntPtr.Zero, out _, out var client) == 0 ? client : null; }
        catch (DllNotFoundException) { return null; } // Wi-Fi özelliği kurulu olmayan Windows sürümleri
    }

    private static List<(Guid Id, string Name, int State)> List(IntPtr client)
    {
        var found = new List<(Guid, string, int)>();
        if (WlanEnumInterfaces(client, IntPtr.Zero, out var list) != 0) return found;
        try
        {
            int count = Marshal.ReadInt32(list);
            for (int i = 0; i < count; i++)
            {
                var item = list + 8 + i * InfoSize;
                found.Add((Marshal.PtrToStructure<Guid>(item), Marshal.PtrToStringUni(item + 16) ?? "Wi-Fi", Marshal.ReadInt32(item + StateOffset)));
            }
        }
        finally { WlanFreeMemory(list); }
        return found;
    }

    [DllImport("wlanapi.dll")] private static extern int WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr client);
    [DllImport("wlanapi.dll")] private static extern int WlanCloseHandle(IntPtr client, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern int WlanEnumInterfaces(IntPtr client, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern int WlanQueryInterface(IntPtr client, ref Guid adapter, uint code, IntPtr reserved, out uint size, out IntPtr data, IntPtr type);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
}
