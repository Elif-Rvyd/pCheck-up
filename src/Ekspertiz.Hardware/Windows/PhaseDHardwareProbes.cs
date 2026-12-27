using System.Management;
using System.Net.NetworkInformation;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using LibreHardwareMonitor.Hardware;

namespace Ekspertiz.Hardware.Windows;

/// <summary>
/// Faz D (D01, D02, D06, D07) — LibreHardwareMonitor sensör okuyucusu ve bağlantı/ses/kamera uç noktası tarayıcısı.
/// Kurallar:
/// - Standart kullanıcı yetkisinde (yöneticisiz) çalışırken okunamayan fan RPM veya çekirdek sıcaklığını ASLA 0 veya arıza saymaz; null ("Ölçülemedi") döndürür.
/// - Desteklenmeyen sensörler diğer parçaların testlerini engellemez.
/// </summary>
public static class PhaseDHardwareProbes
{
    public static SynchronizedTelemetrySample ReadSynchronizedTelemetrySample()
    {
        double? cpuLoad = null;
        double? cpuTemp = null;
        double? cpuClock = null;
        double? gpuLoad = null;
        double? gpuTemp = null;
        double? gpuVramMb = null;
        double? fanRpm = null;
        bool throttling = false;
        var missingNotes = new List<string>();

        Computer? computer = null;
        try
        {
            computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMotherboardEnabled = true,
                IsControllerEnabled = true
            };
            computer.Open();

            foreach (var hw in computer.Hardware)
            {
                hw.Update();
                foreach (var sub in hw.SubHardware)
                {
                    sub.Update();
                    InspectSensors(sub.HardwareType, sub.Sensors, ref cpuLoad, ref cpuTemp, ref cpuClock, ref gpuLoad, ref gpuTemp, ref gpuVramMb, ref fanRpm);
                }

                InspectSensors(hw.HardwareType, hw.Sensors, ref cpuLoad, ref cpuTemp, ref cpuClock, ref gpuLoad, ref gpuTemp, ref gpuVramMb, ref fanRpm);
            }
        }
        catch (Exception ex)
        {
            missingNotes.Add($"LibreHardwareMonitor erişim kısıtı: {ex.Message}");
        }
        finally
        {
            try
            {
                computer?.Close();
            }
            catch
            {
            }
        }

        // Eğer CPU yükü LibreHardwareMonitor'dan gelmediyse standart WMI Win32_Processor.LoadPercentage yedeğini kullan
        if (!cpuLoad.HasValue)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(@"\\.\root\CIMV2", "SELECT LoadPercentage, CurrentClockSpeed, MaxClockSpeed FROM Win32_Processor");
                foreach (ManagementObject obj in searcher.Get())
                {
                    if (obj["LoadPercentage"] is not null && double.TryParse(obj["LoadPercentage"].ToString(), out var lp))
                    {
                        cpuLoad = lp;
                    }
                    if (!cpuClock.HasValue && obj["CurrentClockSpeed"] is not null && double.TryParse(obj["CurrentClockSpeed"].ToString(), out var clk) && clk > 0)
                    {
                        cpuClock = clk;
                        if (obj["MaxClockSpeed"] is not null && double.TryParse(obj["MaxClockSpeed"].ToString(), out var maxClk) && maxClk > 0)
                        {
                            // Yük yüksekken saat hızı taban hızın %70 altına düştüyse ısıl/güç kısıtlaması (throttling) işareti
                            if (cpuLoad > 80 && clk < maxClk * 0.72)
                            {
                                throttling = true;
                            }
                        }
                    }
                    break;
                }
            }
            catch
            {
            }
        }

        // ACPI bölgesinin hangi parçayı ölçtüğü kesin değildir. Yalnızca CPU sensörü yoksa ve "yaklaşık" işaretiyle
        // kullanılır; yük koruması bu işarette daha düşük sınır ve donmuş sensör denetimi uygular.
        bool approximate = false;
        if (!cpuTemp.HasValue && ReadHottestThermalZone() is double zone)
        {
            cpuTemp = zone;
            approximate = true;
            missingNotes.Add("İşlemci sıcaklığı yaklaşık: Windows sistem sensöründen okundu");
        }

        if (cpuTemp.HasValue && cpuTemp.Value >= 92.0)
        {
            throttling = true;
        }

        if (!cpuTemp.HasValue)
        {
            missingNotes.Add("İşlemci sıcaklığı: Ölçülemedi (Standart kullanıcı yetkisinde çekirdek sürücüsü yüklü değil)");
        }

        fanRpm ??= AsusFanReader.TryReadRpm();
        if (!fanRpm.HasValue)
        {
            missingNotes.Add("Fan devri (RPM): Ölçülemedi (0 veya arıza sayılmaz)");
        }

        return new SynchronizedTelemetrySample(
            TimestampUtc: DateTimeOffset.UtcNow,
            CpuLoadPercent: cpuLoad.HasValue ? Math.Round(cpuLoad.Value, 1) : null,
            CpuTemperatureCelsius: cpuTemp.HasValue ? Math.Round(cpuTemp.Value, 1) : null,
            CpuClockMhz: cpuClock.HasValue ? Math.Round(cpuClock.Value, 0) : null,
            GpuLoadPercent: gpuLoad.HasValue ? Math.Round(gpuLoad.Value, 1) : null,
            GpuTemperatureCelsius: gpuTemp.HasValue ? Math.Round(gpuTemp.Value, 1) : null,
            GpuVramUsedMegabytes: gpuVramMb.HasValue ? Math.Round(gpuVramMb.Value, 0) : null,
            FanSpeedRpm: fanRpm.HasValue ? Math.Round(fanRpm.Value, 0) : null,
            ThermalThrottlingDetected: throttling,
            MissingSensorNote: missingNotes.Count > 0 ? string.Join(" | ", missingNotes) : null,
            CpuTemperatureIsApproximate: approximate);
    }

    /// <summary>Yönetici izni gerektirmeyen Windows sıcaklık bölgelerinin en sıcağı (°C).</summary>
    private static double? ReadHottestThermalZone()
    {
        double? hottest = null;
        try
        {
            using var searcher = new ManagementObjectSearcher(@"\\.\root\CIMV2",
                "SELECT HighPrecisionTemperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation");
            using var zones = searcher.Get();
            foreach (ManagementBaseObject zone in zones)
            {
                using (zone)
                {
                    // Birim: kelvinin onda biri.
                    if (zone["HighPrecisionTemperature"] is not { } raw) continue;
                    double celsius = Convert.ToDouble(raw) / 10 - 273.15;
                    if (celsius is > 5 and < 120 && (hottest is null || celsius > hottest)) hottest = celsius;
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
        }
        return hottest;
    }

    private static void InspectSensors(
        HardwareType hwType,
        ISensor[] sensors,
        ref double? cpuLoad,
        ref double? cpuTemp,
        ref double? cpuClock,
        ref double? gpuLoad,
        ref double? gpuTemp,
        ref double? gpuVramMb,
        ref double? fanRpm)
    {
        foreach (var s in sensors)
        {
            if (!s.Value.HasValue || float.IsNaN(s.Value.Value))
            {
                continue;
            }

            double val = s.Value.Value;

            if (hwType == HardwareType.Cpu)
            {
                if (s.SensorType == SensorType.Load && (s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase) || !cpuLoad.HasValue))
                {
                    cpuLoad = val;
                }
                else if (s.SensorType == SensorType.Temperature && val is > 5 and < 120)
                {
                    if (!cpuTemp.HasValue || val > cpuTemp.Value)
                    {
                        cpuTemp = val;
                    }
                }
                else if (s.SensorType == SensorType.Clock && val > 200 && (!cpuClock.HasValue || val > cpuClock.Value))
                {
                    cpuClock = val;
                }
            }
            else if (hwType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
            {
                if (s.SensorType == SensorType.Load && (s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) || !gpuLoad.HasValue))
                {
                    gpuLoad = val;
                }
                else if (s.SensorType == SensorType.Temperature && val is > 5 and < 120)
                {
                    gpuTemp ??= val;
                }
                else if (s.SensorType == SensorType.SmallData && s.Name.Contains("Memory Used", StringComparison.OrdinalIgnoreCase))
                {
                    gpuVramMb = val;
                }
            }

            if (s.SensorType == SensorType.Fan && val > 0)
            {
                // Not: 0 RPM dönen boş/okunamayan Super I/O kanalları "0 RPM arıza" sayılmaması için yalnızca pozitif okumalar veya gerçek aktif fanlar alınır
                if (!fanRpm.HasValue || val > fanRpm.Value)
                {
                    fanRpm = val;
                }
            }
        }
    }

    public static IReadOnlyList<string> DiscoverAudioAndCameraEndpoints()
    {
        var endpoints = new List<string>();
        try
        {
            using var sndSearcher = new ManagementObjectSearcher(@"\\.\root\CIMV2", "SELECT Name, Status FROM Win32_SoundDevice");
            foreach (ManagementObject obj in sndSearcher.Get())
            {
                var name = obj["Name"]?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    endpoints.Add($"Ses Birimi: {name}");
                }
            }

            using var camSearcher = new ManagementObjectSearcher(@"\\.\root\CIMV2",
                "SELECT Name, PNPClass FROM Win32_PnPEntity WHERE PNPClass = 'Camera' OR PNPClass = 'Image'");
            foreach (ManagementObject obj in camSearcher.Get())
            {
                var name = obj["Name"]?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    endpoints.Add($"Kamera / Görüntüleme: {name}");
                }
            }
        }
        catch
        {
        }

        if (endpoints.Count == 0)
        {
            endpoints.Add("Standart Windows Ses / Görüntü Uç Noktası");
        }

        return endpoints;
    }

    /// <summary>Sorgu başarısız olursa boş liste döner; okunamayan parça "yok" sayılmaz.</summary>
    public static IReadOnlyList<string> DiscoverMissingParts()
    {
        try
        {
            static List<T> Query<T>(string wql, Func<ManagementBaseObject, T> pick)
            {
                using var searcher = new ManagementObjectSearcher(@"\\.\root\CIMV2", wql);
                using var found = searcher.Get();
                return found.Cast<ManagementBaseObject>().Select(pick).ToList();
            }

            var missing = new List<string>();
            var parts = Query("SELECT PNPClass, Name, DeviceID FROM Win32_PnPEntity",
                o => (Class: o["PNPClass"] as string ?? "", Name: o["Name"] as string ?? "", Id: o["DeviceID"] as string ?? ""));
            if (parts.Count == 0) return [];
            bool Any(params string[] classes) => parts.Any(p => classes.Contains(p.Class, StringComparer.OrdinalIgnoreCase));
            bool Named(params string[] words) => parts.Any(p => words.Any(w => p.Name.Contains(w, StringComparison.OrdinalIgnoreCase)));

            if (!Any("Camera", "Image")) missing.Add(MissingPart.Camera);
            // Ses uç noktalarının kimliği yönünü söyler: 0.0.1 giriş, 0.0.0 çıkış.
            var sound = parts.Where(p => p.Class.Equals("AudioEndpoint", StringComparison.OrdinalIgnoreCase)).ToList();
            if (!sound.Any(p => p.Id.Contains("{0.0.1.", StringComparison.Ordinal))) missing.Add(MissingPart.Microphone);
            if (!sound.Any(p => p.Id.Contains("{0.0.0.", StringComparison.Ordinal))) missing.Add(MissingPart.Speaker);
            if (!Any("Bluetooth")) missing.Add(MissingPart.Bluetooth);
            if (!Any("Biometric")) missing.Add(MissingPart.Fingerprint);
            if (!Any("SDHost", "MTD") && !Named("card reader", "cardreader", "SD/MMC", "MicroSD", "kart okuyucu")) missing.Add(MissingPart.CardReader);

            // Sürücüsü kurulmamış ağ kartı da burada görünmeyebilir; sorunlu ağ aygıtı varsa "yok" denmez.
            bool wired = Query("SELECT Name, PNPDeviceID FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE",
                    o => (Name: o["Name"] as string ?? "", Id: o["PNPDeviceID"] as string ?? ""))
                .Any(n => (n.Id.StartsWith("PCI", StringComparison.OrdinalIgnoreCase) || n.Id.StartsWith("USB", StringComparison.OrdinalIgnoreCase))
                    && !new[] { "Wireless", "Wi-Fi", "WiFi", "WLAN", "802.11", "Bluetooth" }.Any(w => n.Name.Contains(w, StringComparison.OrdinalIgnoreCase)));
            bool unknownDevice = Query("SELECT ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode = 28", _ => 0).Count > 0;
            if (!wired && !unknownDevice) missing.Add(MissingPart.Ethernet);

            if (Query("SELECT DeviceID FROM Win32_Battery", _ => 0).Count == 0) missing.Add(MissingPart.Battery);
            int[] desktops = [3, 4, 5, 6, 7, 15, 16, 35, 36];
            if (Query("SELECT ChassisTypes FROM Win32_SystemEnclosure", o => o["ChassisTypes"] as ushort[] ?? [])
                .SelectMany(t => t).Any(t => desktops.Contains(t))) missing.Add(MissingPart.Hinge);
            return missing;
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static IReadOnlyList<PortCheckEntry> DiscoverPortsAndConnections()
    {
        var ports = new List<PortCheckEntry>();

        // 1. Ağ bağdaştırıcıları (Wi-Fi ve Ethernet)
        try
        {
            // Çıkarılmış USB ağ adaptörlerinin kaydı Windows'ta kalır; yalnızca şu an takılı olanlar listelenir.
            var present = new List<string>();
            try
            {
                using var adapters = new ManagementObjectSearcher(@"\\.\root\CIMV2", "SELECT Name FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE");
                foreach (var item in adapters.Get()) if (item["Name"] is string adapter) present.Add(adapter);
            }
            catch (ManagementException) { }

            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (present.Count > 0 && !present.Any(p => nic.Description.StartsWith(p, StringComparison.OrdinalIgnoreCase) || p.StartsWith(nic.Description, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                // Sanal bağdaştırıcılar ve sürücü filtreleri fiziksel bir bağlantı noktası değildir.
                string[] virtualMarkers = ["Virtual", "VMware", "Hyper-V", "VirtualBox", "Filter", "Npcap", "TAP-", "WireGuard", "Personal Area Network",
                    "WAN Miniport", "Packet Scheduler", "LightWeight", "Kernel Debug"];
                if (virtualMarkers.Any(m => nic.Description.Contains(m, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var isUp = nic.OperationalStatus == OperationalStatus.Up;
                var cat = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Ağ (Wi-Fi)" : "Ağ (Ethernet / LAN)";
                ports.Add(new PortCheckEntry(
                    PortId: $"PORT-NIC-{nic.Id[..Math.Min(8, nic.Id.Length)]}",
                    PortCategory: cat,
                    PortLabel: $"{nic.Name} ({nic.Description})",
                    Status: isUp ? PortVerificationStatus.VerifiedWorking : PortVerificationStatus.NotTestedYet,
                    HistoricalSystemErrorCount: 0,
                    Note: isUp ? "Aktif ağ bağlantısı doğrulandı" : "Kablo/ağ bağlı değil (eksik kablo arıza sayılmaz)"));
            }
        }
        catch
        {
        }

        // 2. USB Denetleyiciler, Bluetooth ve Kart Okuyucu
        try
        {
            using var usbSearcher = new ManagementObjectSearcher(@"\\.\root\CIMV2", "SELECT Name, DeviceID, ConfigManagerErrorCode FROM Win32_USBController");
            var uIdx = 0;
            foreach (ManagementObject obj in usbSearcher.Get())
            {
                uIdx++;
                var name = obj["Name"]?.ToString()?.Trim() ?? $"USB Denetleyici #{uIdx}";
                var err = obj["ConfigManagerErrorCode"] is not null ? Convert.ToInt32(obj["ConfigManagerErrorCode"]) : 0;
                ports.Add(new PortCheckEntry(
                    PortId: $"PORT-USB-{uIdx}",
                    PortCategory: "USB Port / Denetleyici",
                    PortLabel: name,
                    Status: err != 0 ? PortVerificationStatus.FaultObserved : PortVerificationStatus.NotTestedYet,
                    HistoricalSystemErrorCount: err != 0 ? 1 : 0,
                    Note: err != 0 ? $"Aygıt Yöneticisi hata kodu: {err}" : "Fiziksel USB bellek takarak doğrulayın"));
            }

            using var btSearcher = new ManagementObjectSearcher(@"\\.\root\CIMV2",
                "SELECT Name, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE PNPClass = 'Bluetooth'");
            foreach (ManagementObject obj in btSearcher.Get())
            {
                var name = obj["Name"]?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(name) && !name.Contains("Enumerator", StringComparison.OrdinalIgnoreCase))
                {
                    var err = obj["ConfigManagerErrorCode"] is not null ? Convert.ToInt32(obj["ConfigManagerErrorCode"]) : 0;
                    ports.Add(new PortCheckEntry(
                        PortId: "PORT-BT-MAIN",
                        PortCategory: "Bluetooth",
                        PortLabel: name,
                        Status: err != 0 ? PortVerificationStatus.FaultObserved : PortVerificationStatus.VerifiedWorking,
                        HistoricalSystemErrorCount: err != 0 ? 1 : 0,
                        Note: err == 0 ? "Bluetooth radyo sürücüsü aktif" : $"Sürücü hata kodu: {err}"));
                    break;
                }
            }
        }
        catch
        {
        }

        // 3. Standart fiziksel port kontrol şablonları (Görüntü çıkışı ve Kart okuyucu)
        ports.Add(new PortCheckEntry(
            PortId: "PORT-VIDEO-OUT",
            PortCategory: "Görüntü Çıkışı (HDMI / DisplayPort / Type-C)",
            PortLabel: "Harici Görüntü Çıkış Portu",
            Status: PortVerificationStatus.NotTestedYet,
            HistoricalSystemErrorCount: 0,
            Note: "Harici kablo yoksa 'Eksik Kablo / Aksesuar' seçin (arıza sayılmaz)"));

        ports.Add(new PortCheckEntry(
            PortId: "PORT-CARD-READER",
            PortCategory: "Kart Okuyucu (SD / MicroSD)",
            PortLabel: "Kart Okuyucu Yuvası",
            Status: PortVerificationStatus.NotTestedYet,
            HistoricalSystemErrorCount: 0,
            Note: "Cihazda yuva yoksa veya SD kart yanınızda değilse 'Eksik Aksesuar' seçin"));

        return ports;
    }
}
