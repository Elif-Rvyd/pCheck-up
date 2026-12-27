using System.Diagnostics;
using System.Management;
using System.Runtime.CompilerServices;
using System.Text;
using Ekspertiz.Application.Interfaces;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Hardware.Windows;

/// <summary>
/// A01 - A03 Gerçek Windows Donanım Envanter Okuyucusu.
/// - Standart kullanıcı yetkisiyle (yönetici izni istemeden) WMI/CIM ve Win32 API üzerinden okur.
/// - Her sorguyu zaman aşımı ve hata izolasyonuyla yürütür; okunamayan bilgi aygıtı düşürmez, "0" veya "Arıza" saymaz.
/// - Monitörler için WmiMonitorID (EDID üretici + ürün + seri no) ve WmiMonitorConnectionParams ile kalıcı kimlik üretir.
/// </summary>
public sealed partial class WindowsHardwareInventoryProbe : IHardwareInventoryProbe, IDiskVolumeResolver
{
    private static readonly TimeSpan WmiTimeout = TimeSpan.FromSeconds(5);

    public Task<IReadOnlyList<DisplayDescriptor>> GetActiveDisplaysAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<DisplayDescriptor>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Win32DisplayReader.GetConnectedMonitors()
                .Select(m => m.Descriptor)
                .ToList();
        }, cancellationToken);
    }

    /// <summary>
    /// C02 — A1: Etkin aygıt sorunlarını (ConfigManagerErrorCode != 0) ve son 30 günlük izinli Sistem hata geçmişini okur.
    /// Hangi tarih aralığını kapsadığını ve verisi olmayan dönemi açıkça bildirir.
    /// </summary>
    public Task<SystemDeviceHealthSnapshot> ProbeSystemDeviceAndErrorHistoryAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var problematicList = new List<string>();
            string? accessNote = null;

            try
            {
                using var pnpSearcher = CreateSearcher(@"root\CIMV2",
                    "SELECT Name, PNPDeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0");
                foreach (ManagementObject obj in pnpSearcher.Get())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var name = CleanWmiValue(obj["Name"]) ?? CleanWmiValue(obj["PNPDeviceID"]) ?? "Bilinmeyen Aygıt";
                    var errCode = obj["ConfigManagerErrorCode"]?.ToString() ?? "?";
                    // Kod 22 = Kullanıcı tarafından devre dışı bırakılmış olabilir, yine de uyarı olarak bildirilir
                    problematicList.Add($"{name} (Hata Kodu: {errCode})");
                }
            }
            catch (Exception ex)
            {
                accessNote = $"PnP aygıt hata taraması kısıtlandı: {ex.Message}";
            }

            int criticalOrErrorCount = 0;
            DateTimeOffset? oldest = null;
            DateTimeOffset? newest = null;
            var lookbackStart = DateTimeOffset.UtcNow.AddDays(-30);
            string missingPeriodNote = "Son 30 gün öncesine veya temizlenmiş günlük dönemine ait olay verisi kapsam dışıdır.";

            try
            {
                using var sysLog = new EventLog("System");
                var entries = sysLog.Entries;
                var count = entries.Count;
                // Sondan geriye en fazla 600 kaydı hızlıca tara (arayüzü ve 30 sn hedefini asla geciktirmez)
                var inspected = 0;
                for (var i = count - 1; i >= 0 && inspected < 600; i--)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    inspected++;
                    var entry = entries[i];
                    var ts = new DateTimeOffset(entry.TimeGenerated.ToUniversalTime(), TimeSpan.Zero);

                    if (newest is null || ts > newest) newest = ts;
                    if (oldest is null || ts < oldest) oldest = ts;

                    if (ts < lookbackStart)
                    {
                        break;
                    }

                    if (entry.EntryType == EventLogEntryType.Error)
                    {
                        var src = entry.Source ?? "";
                        if (src.Contains("Disk", StringComparison.OrdinalIgnoreCase) ||
                            src.Contains("Kernel-Power", StringComparison.OrdinalIgnoreCase) ||
                            src.Contains("WHEA", StringComparison.OrdinalIgnoreCase) ||
                            src.Contains("BugCheck", StringComparison.OrdinalIgnoreCase) ||
                            src.Contains("nvlddmkm", StringComparison.OrdinalIgnoreCase) ||
                            src.Contains("amdwddmg", StringComparison.OrdinalIgnoreCase))
                        {
                            criticalOrErrorCount++;
                        }
                    }
                }

                if (oldest.HasValue && newest.HasValue)
                {
                    missingPeriodNote = $"İncelenen olay günlüğü {oldest.Value.ToLocalTime():dd.MM.yyyy} – {newest.Value.ToLocalTime():dd.MM.yyyy} aralığını kapsar; bu tarihlerden önceki dönem için veri yoktur.";
                }
                else
                {
                    missingPeriodNote = "Sistem olay günlüğünde okunabilir kayıt bulunamadı (günlük yeni temizlenmiş olabilir).";
                }
            }
            catch (Exception ex)
            {
                accessNote = string.IsNullOrWhiteSpace(accessNote)
                    ? $"Sistem olay günlüğü standart kullanıcı yetkisiyle kısmen kısıtlı: {ex.Message}"
                    : $"{accessNote} | Olay günlüğü kısıtı: {ex.Message}";
                missingPeriodNote = "Standart kullanıcı yetkisi nedeniyle sistem hata geçmişinin tamamına erişilemedi (arıza sayılmaz).";
            }

            return new SystemDeviceHealthSnapshot(
                ProblematicPnpDeviceCount: problematicList.Count,
                ProblematicDevicesSummary: problematicList.Take(10).ToList(),
                RecentCriticalOrErrorEventCount: criticalOrErrorCount,
                EventHistoryOldestUtc: oldest,
                EventHistoryNewestUtc: newest,
                MissingHistoryPeriodNote: missingPeriodNote,
                AccessRestrictionNote: accessNote);
        }, cancellationToken);
    }

    /// <summary>
    /// C03 — D1: Diske KESİNLİKLE yazma yapmadan Windows Storage API (MSFT_PhysicalDisk) ve Win32_DiskDrive üzerinden sağlık durumunu okur.
    /// </summary>
    public Task<IReadOnlyList<DiskReadOnlyHealthRecord>> ProbeReadOnlyDiskHealthAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<DiskReadOnlyHealthRecord>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var results = new List<DiskReadOnlyHealthRecord>();
            var volumes = ReadVolumesByDisk();

            // 1. Önce modern Windows Storage WMI (root\Microsoft\Windows\Storage -> MSFT_PhysicalDisk) dene (Salt okunur!)
            try
            {
                using var storageSearcher = CreateSearcher(@"root\Microsoft\Windows\Storage",
                    "SELECT DeviceId, FriendlyName, SerialNumber, HealthStatus, OperationalStatus FROM MSFT_PhysicalDisk");
                foreach (ManagementObject obj in storageSearcher.Get())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var model = CleanWmiValue(obj["FriendlyName"]) ?? "Fiziksel Disk";
                    var serial = CleanSerial(CleanWmiValue(obj["SerialNumber"]));
                    var healthCode = obj["HealthStatus"] is not null ? Convert.ToInt32(obj["HealthStatus"]) : -1;

                    // MSFT_PhysicalDisk HealthStatus: 0 = Healthy, 1 = Warning, 2 = Unhealthy, 5 = Unknown
                    var (healthText, hasCritical) = healthCode switch
                    {
                        0 => ("Sağlıklı (Healthy)", false),
                        1 => ("Uyarı (Warning)", true),
                        2 => ("Kritik Sorun / Sağlıksız (Unhealthy)", true),
                        _ => ("Bilinmiyor / Denetleyici Bildirmedi", false)
                    };

                    var own = int.TryParse(CleanWmiValue(obj["DeviceId"]), out var number) ? volumes.GetValueOrDefault(number) : null;
                    results.Add(new DiskReadOnlyHealthRecord(
                        Model: model,
                        SerialNumber: serial,
                        HealthStatusText: healthText,
                        OperationalStatusText: healthCode == 0 ? "Çalışıyor (OK)" : "Kontrol Gerekli",
                        HasCriticalWarning: hasCritical,
                        IsReadable: healthCode >= 0,
                        DataSourceDetail: "Windows Storage WMI (MSFT_PhysicalDisk • Salt Okunur)",
                        MissingReason: healthCode < 0 ? "Denetleyici sağlık kodu döndürmedi." : null,
                        TotalBytes: own?.Sum(v => v.Total),
                        FreeBytes: own?.Sum(v => v.Free)));
                }
            }
            catch
            {
                // Storage ad alanı kısıtlıysa Win32_DiskDrive.Status alanına düş
            }

            if (results.Count > 0)
            {
                return results;
            }

            // 2. Yedek: Win32_DiskDrive.Status (OK / Pred Fail / Degraded) — Salt Okunur
            try
            {
                using var fallbackSearcher = CreateSearcher(@"root\CIMV2",
                    "SELECT Model, SerialNumber, Status FROM Win32_DiskDrive");
                foreach (ManagementObject obj in fallbackSearcher.Get())
                {
                    var model = CleanWmiValue(obj["Model"]) ?? "Bilgi okunamadı";
                    var serial = CleanSerial(CleanWmiValue(obj["SerialNumber"]));
                    var status = CleanWmiValue(obj["Status"]) ?? "Unknown";

                    var isOk = status.Equals("OK", StringComparison.OrdinalIgnoreCase);
                    var isCritical = status.Contains("Fail", StringComparison.OrdinalIgnoreCase) ||
                                     status.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
                                     status.Contains("Degraded", StringComparison.OrdinalIgnoreCase);

                    results.Add(new DiskReadOnlyHealthRecord(
                        Model: model,
                        SerialNumber: serial,
                        HealthStatusText: isOk ? "Sağlıklı (Windows Status: OK)" : $"Durum: {status}",
                        OperationalStatusText: status,
                        HasCriticalWarning: isCritical,
                        IsReadable: isOk || isCritical,
                        DataSourceDetail: "WMI Win32_DiskDrive (Salt Okunur)",
                        MissingReason: (!isOk && !isCritical) ? "SMART durum bayrağı standart yetkiyle okunamadı (arıza sayılmaz)." : null));
                }
            }
            catch (Exception ex)
            {
                results.Add(new DiskReadOnlyHealthRecord(
                    Model: "Depolama",
                    SerialNumber: null,
                    HealthStatusText: "Ölçülemedi",
                    OperationalStatusText: "Kısıtlı",
                    HasCriticalWarning: false,
                    IsReadable: false,
                    DataSourceDetail: "WMI",
                    MissingReason: $"Salt okunur disk sağlık sorgusu kısıtlandı: {ex.Message}"));
            }

            return results;
        }, cancellationToken);
    }

    /// <summary>
    /// C03 — B1: Bataryanın son tam dolum kapasitesini (BatteryFullChargedCapacity) tasarım kapasitesine (DesignedCapacity) oranlar;
    /// anlık şarj yüzdesini (EstimatedChargeRemaining) ayrı okur. Okunamayan pili arızalı saymaz!
    /// </summary>
    public Task<BatteryHealthSnapshot> ProbeBatteryCapacityRatioAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool hasBattery = false;
            int? currentCharge = null;
            bool? onAc = null;
            uint? designCap = null;
            uint? fullCap = null;
            string? unreadableReason = null;

            try
            {
                using var batSearcher = CreateSearcher(@"root\CIMV2", "SELECT EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery");
                foreach (ManagementObject obj in batSearcher.Get())
                {
                    hasBattery = true;
                    if (obj["EstimatedChargeRemaining"] is not null &&
                        int.TryParse(obj["EstimatedChargeRemaining"].ToString(), out var pct))
                    {
                        currentCharge = Math.Clamp(pct, 0, 100);
                    }

                    if (obj["BatteryStatus"] is not null &&
                        int.TryParse(obj["BatteryStatus"].ToString(), out var st))
                    {
                        // BatteryStatus 2 = AC bağlı, 6/7/8/9 = Şarj oluyor
                        onAc = st is 2 or 6 or 7 or 8 or 9;
                    }
                    break;
                }
            }
            catch (Exception ex)
            {
                unreadableReason = $"Win32_Battery sorgusu okunamadı: {ex.Message}";
            }

            if (!hasBattery)
            {
                return new BatteryHealthSnapshot(
                    BatteryPresent: false,
                    EstimatedChargeRemainingPercent: null,
                    IsChargingOrOnAc: true,
                    DesignCapacityMilliWattHours: null,
                    FullChargeCapacityMilliWattHours: null,
                    WearRatioFullToDesignPercent: null,
                    DataSourceDetail: "WMI Win32_Battery (Batarya Yok / Masaüstü)",
                    UnreadableReason: null);
            }

            // root\WMI üzerinden BatteryStaticData (DesignedCapacity) ve BatteryFullChargedCapacity (FullChargedCapacity) oku
            try
            {
                using var staticSearcher = CreateSearcher(@"root\WMI", "SELECT DesignedCapacity FROM BatteryStaticData");
                foreach (ManagementObject obj in staticSearcher.Get())
                {
                    if (obj["DesignedCapacity"] is not null && uint.TryParse(obj["DesignedCapacity"].ToString(), out var dc) && dc > 0)
                    {
                        designCap = dc;
                        break;
                    }
                }

                using var fullSearcher = CreateSearcher(@"root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity");
                foreach (ManagementObject obj in fullSearcher.Get())
                {
                    if (obj["FullChargedCapacity"] is not null && uint.TryParse(obj["FullChargedCapacity"].ToString(), out var fc) && fc > 0)
                    {
                        fullCap = fc;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                unreadableReason = $"Batarya tasarım/tam dolum mWh sayaçları WMI sürücüsünden okunamadı ({ex.Message}). Pil arızalı sayılmaz.";
            }

            double? ratioPercent = null;
            if (designCap.HasValue && designCap.Value > 0 && fullCap.HasValue && fullCap.Value > 0)
            {
                ratioPercent = Math.Round(((double)fullCap.Value / designCap.Value) * 100.0, 1);
            }
            else if (string.IsNullOrWhiteSpace(unreadableReason))
            {
                unreadableReason = "Batarya kontrolcüsü tasarım veya tam dolum mWh değerini raporlamıyor (okunamayan pil arızalı sayılmaz).";
            }

            return new BatteryHealthSnapshot(
                BatteryPresent: true,
                EstimatedChargeRemainingPercent: currentCharge,
                IsChargingOrOnAc: onAc,
                DesignCapacityMilliWattHours: designCap,
                FullChargeCapacityMilliWattHours: fullCap,
                WearRatioFullToDesignPercent: ratioPercent,
                DataSourceDetail: "WMI Win32_Battery + root\\WMI BatteryFullChargedCapacity",
                UnreadableReason: unreadableReason);
        }, cancellationToken);
    }

    public Task<SynchronizedTelemetrySample> ProbeSynchronizedTelemetryAsync(CancellationToken cancellationToken = default) =>
        Task.Run(PhaseDHardwareProbes.ReadSynchronizedTelemetrySample, cancellationToken);

    public Task<IReadOnlyList<string>> DiscoverAudioAndCameraEndpointsAsync(CancellationToken cancellationToken = default) =>
        Task.Run(PhaseDHardwareProbes.DiscoverAudioAndCameraEndpoints, cancellationToken);

    public Task<IReadOnlyList<string>> DiscoverMissingPartsAsync(CancellationToken cancellationToken = default) =>
        Task.Run(PhaseDHardwareProbes.DiscoverMissingParts, cancellationToken);

    public Task<IReadOnlyList<PortCheckEntry>> DiscoverPortsAndConnectionsAsync(CancellationToken cancellationToken = default) =>
        Task.Run(PhaseDHardwareProbes.DiscoverPortsAndConnections, cancellationToken);

    public async IAsyncEnumerable<HardwareBatchUpdate> ScanInventoryStreamAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // 1. Bilgisayar Başlığı + Anakart
        var (header, motherboard, sysWarning) = await Task.Run(() => ReadSystemAndMotherboard(cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        yield return new HardwareBatchUpdate(header, motherboard, sysWarning);

        // 2. Ekranlar (Monitörler) - Win32 + WMI EDID birleşimi
        var (displays, displayWarning) = await Task.Run(() => ReadDisplays(cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(displayWarning))
        {
            yield return new HardwareBatchUpdate(null, null, displayWarning);
        }
        foreach (var d in displays)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new HardwareBatchUpdate(null, d, null);
        }

        // Bound concurrent WMI queries and keep a deterministic display order.
        Func<CancellationToken, (List<HardwareDevice> Devices, string? Warning)>[] readers =
            [ReadProcessors, ReadGraphics, ReadMemoryModules, ReadStorageDrives, ReadPowerAndBattery];
        foreach (var pair in readers.Chunk(2))
        {
            var batches = await Task.WhenAll(pair.Select(read =>
                Task.Run(() => read(cancellationToken), cancellationToken))).ConfigureAwait(false);
            foreach (var (devices, warning) in batches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (devices.Count == 0 && !string.IsNullOrWhiteSpace(warning))
                    yield return new HardwareBatchUpdate(null, null, warning);

                for (int i = 0; i < devices.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return new HardwareBatchUpdate(null, devices[i], i == 0 ? warning : null);
                }
            }
        }

        // 8. Soğutma (Standart kullanıcı yetkisinde WMI ile okunabiliyorsa; okunamıyorsa dürüstçe "Ölçülemedi/Standart yetkiyle okunamadı")
        var coolingDevice = await Task.Run(() => ReadCoolingSummary(cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        yield return new HardwareBatchUpdate(null, coolingDevice, null);

        // 9. Çevre Birimleri (Klavye, İşaretleme, Ses, Kamera özeti)
        var peripherals = await Task.Run(() => ReadPeripherals(cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        foreach (var peripheral in peripherals)
        {
            yield return new HardwareBatchUpdate(null, peripheral, null);
        }
    }

    private static (ComputerSystemHeader Header, HardwareDevice Motherboard, string? Warning) ReadSystemAndMotherboard(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string sysMfg = "Bilgi okunamadı";
        string sysModel = "Bilgi okunamadı";
        string boardMfg = "Bilgi okunamadı";
        string boardProduct = "Bilgi okunamadı";
        string? boardSerial = null;
        string? biosVersion = null;
        string? warning = null;

        try
        {
            using var csSearcher = CreateSearcher(@"root\CIMV2", "SELECT Manufacturer, Model, TotalPhysicalMemory FROM Win32_ComputerSystem");
            foreach (ManagementObject obj in csSearcher.Get())
            {
                sysMfg = CleanWmiValue(obj["Manufacturer"]) ?? sysMfg;
                sysModel = CleanWmiValue(obj["Model"]) ?? sysModel;
                break;
            }

            using var bbSearcher = CreateSearcher(@"root\CIMV2", "SELECT Manufacturer, Product, SerialNumber FROM Win32_BaseBoard");
            foreach (ManagementObject obj in bbSearcher.Get())
            {
                boardMfg = CleanWmiValue(obj["Manufacturer"]) ?? boardMfg;
                boardProduct = CleanWmiValue(obj["Product"]) ?? boardProduct;
                boardSerial = CleanSerial(CleanWmiValue(obj["SerialNumber"]));
                break;
            }

            using var biosSearcher = CreateSearcher(@"root\CIMV2", "SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
            foreach (ManagementObject obj in biosSearcher.Get())
            {
                biosVersion = CleanWmiValue(obj["SMBIOSBIOSVersion"]);
                break;
            }
        }
        catch (Exception ex)
        {
            warning = $"Sistem/Anakart WMI okuma kısıtı: {ex.Message}";
        }

        var fingerprint = !string.IsNullOrWhiteSpace(boardSerial)
            ? $"MB-{boardMfg}-{boardProduct}-{boardSerial}"
            : $"PC-{Environment.MachineName}-{boardMfg}-{boardProduct}";

        var header = new ComputerSystemHeader(fingerprint, sysMfg, sysModel, warning);

        var mbDevice = new HardwareDevice
        {
            DeviceId = $"DEV-MB-{ShortHash(fingerprint)}",
            Category = HardwareCategory.Motherboard,
            Manufacturer = boardMfg,
            Model = boardProduct,
            CapacityOrSpec = biosVersion is not null ? $"BIOS: {biosVersion}" : null,
            ConnectionInterface = "Sistem Anakartı",
            DataSource = DataSourceKind.WmiCim,
            DataSourceDetail = "WMI Win32_BaseBoard / Win32_BIOS",
            MissingDataReason = boardProduct == "Bilgi okunamadı" ? "Anakart model alanı WMI üzerinden boş döndü." : null,
            Identity = new PersistentHardwareIdentity
            {
                FingerprintKey = fingerprint,
                SignatureGroupKey = $"MB|{boardMfg}|{boardProduct}",
                Confidence = !string.IsNullOrWhiteSpace(boardSerial) ? IdentityConfidence.Definite : IdentityConfidence.Ambiguous,
                ManufacturerCode = boardMfg,
                ProductCode = boardProduct,
                SerialNumber = boardSerial
            }
        };

        mbDevice.Properties["Bilgisayar Üreticisi"] = sysMfg;
        mbDevice.Properties["Bilgisayar Modeli"] = sysModel;
        if (!string.IsNullOrWhiteSpace(biosVersion))
        {
            mbDevice.Properties["BIOS Sürümü"] = biosVersion;
        }

        return (header, mbDevice, warning);
    }

    private sealed record EdidRecord(
        string InstanceName,
        string? ManufacturerCode,
        string? ProductCode,
        string? FriendlyName,
        string? SerialNumber,
        string? ConnectionTechnology);

    private static (List<HardwareDevice> Displays, string? Warning) ReadDisplays(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var win32Monitors = Win32DisplayReader.GetConnectedMonitors();
        var edidList = new List<EdidRecord>();
        var connMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? warning = null;

        try
        {
            using var connSearcher = CreateSearcher(@"root\WMI", "SELECT InstanceName, VideoOutputTechnology FROM WmiMonitorConnectionParams");
            foreach (ManagementObject obj in connSearcher.Get())
            {
                var inst = obj["InstanceName"]?.ToString();
                if (!string.IsNullOrWhiteSpace(inst) && obj["VideoOutputTechnology"] is not null)
                {
                    var techCode = Convert.ToInt64(obj["VideoOutputTechnology"]);
                    connMap[inst] = MapVideoOutputTechnology(techCode);
                }
            }
        }
        catch
        {
            // Bağlantı teknolojisi bazı sanal/uzak ekranlarda desteklenmez
        }

        try
        {
            using var edidSearcher = CreateSearcher(@"root\WMI", "SELECT InstanceName, ManufacturerName, ProductCodeID, UserFriendlyName, SerialNumberID FROM WmiMonitorID WHERE Active = True");
            foreach (ManagementObject obj in edidSearcher.Get())
            {
                var instance = obj["InstanceName"]?.ToString() ?? string.Empty;
                var mfg = DecodeWmiUint16String(obj["ManufacturerName"]);
                var prod = DecodeWmiUint16String(obj["ProductCodeID"]);
                var friendly = DecodeWmiUint16String(obj["UserFriendlyName"]);
                var serial = CleanSerial(DecodeWmiUint16String(obj["SerialNumberID"]));
                connMap.TryGetValue(instance, out var connTech);

                edidList.Add(new EdidRecord(instance, mfg, prod, friendly, serial, connTech));
            }
        }
        catch (Exception ex)
        {
            warning = $"Monitör EDID bilgisi WMI (root\\WMI) üzerinden kısmen okunamadı: {ex.Message}";
        }

        var devices = new List<HardwareDevice>();
        var usedEdids = new HashSet<int>();

        for (var idx = 0; idx < win32Monitors.Count; idx++)
        {
            var win32 = win32Monitors[idx];
            EdidRecord? matchedEdid = null;

            // Win32 DeviceID yolu (örn: \\?\DISPLAY#DELA1B2#5&1234...) ile WMI InstanceName (DISPLAY\DELA1B2\5&1234..._0) eşleştirme
            var hardwareTokens = ExtractDisplayPathTokens(win32.MonitorDeviceIdPath);
            for (var eIdx = 0; eIdx < edidList.Count; eIdx++)
            {
                if (usedEdids.Contains(eIdx))
                {
                    continue;
                }

                var candidate = edidList[eIdx];
                if (hardwareTokens.Count >= 2 &&
                    hardwareTokens.All(tok => candidate.InstanceName.Contains(tok, StringComparison.OrdinalIgnoreCase)))
                {
                    matchedEdid = candidate;
                    usedEdids.Add(eIdx);
                    break;
                }
            }

            // Yoldan eşleşmediyse sıradaki kullanılmamış EDID kaydını al (tek ekran vb. durumlar için)
            if (matchedEdid is null)
            {
                for (var eIdx = 0; eIdx < edidList.Count; eIdx++)
                {
                    if (!usedEdids.Contains(eIdx))
                    {
                        matchedEdid = edidList[eIdx];
                        usedEdids.Add(eIdx);
                        break;
                    }
                }
            }

            var mfg = ExpandEdidVendorCode(matchedEdid?.ManufacturerCode) ?? "Bilgi okunamadı";
            var model = !string.IsNullOrWhiteSpace(matchedEdid?.FriendlyName)
                ? matchedEdid!.FriendlyName!
                : (!string.IsNullOrWhiteSpace(matchedEdid?.ProductCode)
                    ? $"Panel {matchedEdid!.ProductCode}"
                    : CleanWmiValue(win32.MonitorFriendlyString) ?? "Bilgi okunamadı");

            var serial = matchedEdid?.SerialNumber;
            var hasReliableSerial = !string.IsNullOrWhiteSpace(serial) && serial != "0" && serial != "00000000";

            // Seri no varsa kesin kimlik, yoksa ve dahili panel (eDP/LVDS) ise kesin kimlik, aksi halde harici seri numarasız ekranda Belirsiz (Ambiguous) kimlik
            var isInternalPanel = matchedEdid?.ConnectionTechnology is "Dahili Panel (eDP / LVDS)";
            var confidence = (hasReliableSerial || isInternalPanel)
                ? IdentityConfidence.Definite
                : IdentityConfidence.Ambiguous;

            var signatureGroup = $"DISP|{matchedEdid?.ManufacturerCode ?? mfg}|{matchedEdid?.ProductCode ?? model}";
            var fingerprint = hasReliableSerial
                ? $"{signatureGroup}|SN:{serial}"
                : (isInternalPanel ? $"{signatureGroup}|INTERNAL" : $"{signatureGroup}|NOSERIAL");

            var descriptorWithConn = win32.Descriptor with
            {
                ConnectionType = matchedEdid?.ConnectionTechnology ?? "Standart Görüntü Çıkışı"
            };

            var uniqueSeed = hasReliableSerial
                ? fingerprint
                : $"{fingerprint}|{win32.Descriptor.WindowsDeviceName}";

            var missingReason = matchedEdid is null
                ? "EDID kimlik alanları okunamadı; yalnızca aktif Windows görüntü çözünürlüğü alındı."
                : (!hasReliableSerial && !isInternalPanel
                    ? "Monitör EDID seri numarası bildirmiyor; sıra değişiminde kullanıcı doğrulaması istenir."
                    : null);

            var dispDevice = new HardwareDevice
            {
                DeviceId = $"DEV-DISP-{ShortHash(uniqueSeed)}",
                Category = HardwareCategory.Display,
                Manufacturer = mfg,
                Model = model,
                CapacityOrSpec = $"{descriptorWithConn.WidthPx}x{descriptorWithConn.HeightPx} • {descriptorWithConn.RefreshRateHz} Hz",
                ConnectionInterface = descriptorWithConn.ConnectionType,
                DataSource = DataSourceKind.WindowsSystemApi,
                DataSourceDetail = matchedEdid is not null ? "Win32 Display API + WMI WmiMonitorID (EDID)" : "Win32 Display API",
                MissingDataReason = missingReason,
                DisplayInfo = descriptorWithConn,
                Identity = new PersistentHardwareIdentity
                {
                    FingerprintKey = fingerprint,
                    SignatureGroupKey = signatureGroup,
                    Confidence = confidence,
                    ManufacturerCode = matchedEdid?.ManufacturerCode,
                    ProductCode = matchedEdid?.ProductCode,
                    SerialNumber = hasReliableSerial ? serial : null,
                    PhysicalPathOrBus = matchedEdid?.InstanceName ?? win32.MonitorDeviceIdPath
                }
            };

            dispDevice.Properties["Aktif Çözünürlük"] = $"{descriptorWithConn.WidthPx} x {descriptorWithConn.HeightPx} piksel";
            dispDevice.Properties["Etkin Yenileme Hızı"] = $"{descriptorWithConn.RefreshRateHz} Hz";
            dispDevice.Properties["Masaüstü Rolü"] = descriptorWithConn.IsPrimary ? "Birincil Ekran" : "İkincil / Harici Ekran";
            dispDevice.Properties["Windows Ekran Kimliği"] = descriptorWithConn.WindowsDeviceName;
            dispDevice.Properties["Bağlantı Türü"] = descriptorWithConn.ConnectionType ?? "Belirtilmedi";
            dispDevice.Properties["EDID Üretici / Ürün Kodu"] = $"{matchedEdid?.ManufacturerCode ?? "Okunamadı"} / {matchedEdid?.ProductCode ?? "Okunamadı"}";
            dispDevice.Properties["Kalıcı Kimlik Güveni"] = confidence == IdentityConfidence.Definite
                ? "Kesin (EDID / Dahili Panel)"
                : "Belirsiz (Seri numarası yok - sıra değişirse kullanıcıya sorulur)";

            devices.Add(dispDevice);
        }

        return (devices, warning);
    }

    private static (List<HardwareDevice> Devices, string? Warning) ReadProcessors(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var list = new List<HardwareDevice>();
        string? warning = null;

        try
        {
            using var searcher = CreateSearcher(@"root\CIMV2", "SELECT DeviceID, Manufacturer, Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, ProcessorId FROM Win32_Processor");
            foreach (ManagementObject obj in searcher.Get())
            {
                var mfg = CleanWmiValue(obj["Manufacturer"]) ?? "Bilgi okunamadı";
                var name = CleanWmiValue(obj["Name"]) ?? "Bilgi okunamadı";
                var cores = obj["NumberOfCores"]?.ToString();
                var threads = obj["NumberOfLogicalProcessors"]?.ToString();
                var mhz = obj["MaxClockSpeed"]?.ToString();
                var procId = CleanWmiValue(obj["ProcessorId"]) ?? CleanWmiValue(obj["DeviceID"]) ?? "CPU0";

                var specParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(cores)) specParts.Add($"{cores} Çekirdek");
                if (!string.IsNullOrWhiteSpace(threads)) specParts.Add($"{threads} İzlek");
                if (!string.IsNullOrWhiteSpace(mhz)) specParts.Add($"{mhz} MHz");

                var fp = $"CPU|{name}|{procId}";
                var dev = new HardwareDevice
                {
                    DeviceId = $"DEV-CPU-{ShortHash(fp)}",
                    Category = HardwareCategory.Processor,
                    Manufacturer = NormalizeVendor(mfg),
                    Model = name,
                    CapacityOrSpec = specParts.Count > 0 ? string.Join(" • ", specParts) : null,
                    ConnectionInterface = "Anakart Soketi",
                    DataSource = DataSourceKind.WmiCim,
                    DataSourceDetail = "WMI Win32_Processor",
                    Identity = new PersistentHardwareIdentity
                    {
                        FingerprintKey = fp,
                        SignatureGroupKey = $"CPU|{name}",
                        Confidence = IdentityConfidence.Definite,
                        ProductCode = name,
                        SerialNumber = procId
                    }
                };

                if (!string.IsNullOrWhiteSpace(cores)) dev.Properties["Fiziksel Çekirdek"] = cores;
                if (!string.IsNullOrWhiteSpace(threads)) dev.Properties["Mantıksal İşlemci"] = threads;
                if (!string.IsNullOrWhiteSpace(mhz)) dev.Properties["Taban/Azami Saat"] = $"{mhz} MHz";
                list.Add(dev);
            }
        }
        catch (Exception ex)
        {
            warning = $"İşlemci bilgisi okunurken kısıt oluştu: {ex.Message}";
        }

        return (list, warning);
    }

    private static (List<HardwareDevice> Devices, string? Warning) ReadGraphics(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var list = new List<HardwareDevice>();
        string? warning = null;

        try
        {
            using var searcher = CreateSearcher(@"root\CIMV2", "SELECT Name, AdapterCompatibility, AdapterRAM, DriverVersion, PNPDeviceID, CurrentRefreshRate FROM Win32_VideoController");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = CleanWmiValue(obj["Name"]) ?? "Bilgi okunamadı";
                var vendor = CleanWmiValue(obj["AdapterCompatibility"]) ?? "Bilgi okunamadı";
                var driver = CleanWmiValue(obj["DriverVersion"]);
                var pnp = CleanWmiValue(obj["PNPDeviceID"]) ?? name;

                string? vramText = null;
                if (obj["AdapterRAM"] is not null && ulong.TryParse(obj["AdapterRAM"].ToString(), out var bytes) && bytes > 0)
                {
                    // Not: Win32_VideoController.AdapterRAM 32-bit UInt32 sınırından dolayı 4 GB üstü kartlarda kırpılmış dönebilir
                    var gb = bytes / (1024d * 1024d * 1024d);
                    vramText = bytes >= 4_000_000_000UL
                        ? $"≥ {gb:0.#} GB VRAM (WMI 32-bit sınırı)"
                        : $"{gb:0.#} GB VRAM";
                }

                var fp = $"GPU|{pnp}";
                var dev = new HardwareDevice
                {
                    DeviceId = $"DEV-GPU-{ShortHash(fp)}",
                    Category = HardwareCategory.Graphics,
                    Manufacturer = vendor,
                    Model = name,
                    CapacityOrSpec = vramText ?? (driver is not null ? $"Sürücü: {driver}" : null),
                    ConnectionInterface = pnp.StartsWith("PCI", StringComparison.OrdinalIgnoreCase) ? "PCI Express / Dahili" : "Görüntü Bağdaştırıcısı",
                    DataSource = DataSourceKind.WmiCim,
                    DataSourceDetail = "WMI Win32_VideoController",
                    Identity = new PersistentHardwareIdentity
                    {
                        FingerprintKey = fp,
                        SignatureGroupKey = $"GPU|{vendor}|{name}",
                        Confidence = IdentityConfidence.Definite,
                        ManufacturerCode = vendor,
                        ProductCode = name,
                        PhysicalPathOrBus = pnp
                    }
                };

                if (!string.IsNullOrWhiteSpace(driver)) dev.Properties["Sürücü Sürümü"] = driver;
                if (!string.IsNullOrWhiteSpace(vramText)) dev.Properties["Bildirilen Video Belleği"] = vramText;
                dev.Properties["Donanım Yolu"] = pnp;
                list.Add(dev);
            }
        }
        catch (Exception ex)
        {
            warning = $"Grafik birimi bilgisi okunamadı: {ex.Message}";
        }

        return (list, warning);
    }

    private static (List<HardwareDevice> Devices, string? Warning) ReadMemoryModules(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var list = new List<HardwareDevice>();
        string? warning = null;

        try
        {
            using var searcher = CreateSearcher(@"root\CIMV2", "SELECT Manufacturer, PartNumber, Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, DeviceLocator, SerialNumber FROM Win32_PhysicalMemory");
            var slotIndex = 0;
            foreach (ManagementObject obj in searcher.Get())
            {
                slotIndex++;
                var mfg = CleanWmiValue(obj["Manufacturer"]) ?? "Bilgi okunamadı";
                var part = CleanWmiValue(obj["PartNumber"]) ?? "Bellek Modülü";
                var locator = CleanWmiValue(obj["DeviceLocator"]) ?? $"Slot #{slotIndex}";
                var serial = CleanSerial(CleanWmiValue(obj["SerialNumber"]));
                var speed = obj["Speed"]?.ToString();

                string? capText = null;
                if (obj["Capacity"] is not null && ulong.TryParse(obj["Capacity"].ToString(), out var capBytes) && capBytes > 0)
                {
                    capText = $"{capBytes / (1024d * 1024d * 1024d):0.#} GB";
                }

                var spec = string.Join(" • ", new[] { capText, speed is not null ? $"{speed} MT/s" : null, locator }.Where(s => !string.IsNullOrWhiteSpace(s)));
                var fp = !string.IsNullOrWhiteSpace(serial)
                    ? $"RAM|{mfg}|{part}|SN:{serial}"
                    : $"RAM|{mfg}|{part}|SLOT:{locator}";

                var dev = new HardwareDevice
                {
                    DeviceId = $"DEV-RAM-{ShortHash(fp)}",
                    Category = HardwareCategory.Memory,
                    Manufacturer = mfg,
                    Model = part,
                    CapacityOrSpec = string.IsNullOrWhiteSpace(spec) ? null : spec,
                    ConnectionInterface = locator,
                    DataSource = DataSourceKind.WmiCim,
                    DataSourceDetail = "WMI Win32_PhysicalMemory",
                    MissingDataReason = mfg == "Bilgi okunamadı" ? "RAM üretici kodu SPD/SMBIOS üzerinden boş döndü." : null,
                    Identity = new PersistentHardwareIdentity
                    {
                        FingerprintKey = fp,
                        SignatureGroupKey = $"RAM|{mfg}|{part}|{capText}",
                        Confidence = !string.IsNullOrWhiteSpace(serial) ? IdentityConfidence.Definite : IdentityConfidence.Ambiguous,
                        ManufacturerCode = mfg,
                        ProductCode = part,
                        SerialNumber = serial,
                        PhysicalPathOrBus = locator
                    }
                };

                if (!string.IsNullOrWhiteSpace(capText)) dev.Properties["Kapasite"] = capText;
                if (!string.IsNullOrWhiteSpace(speed)) dev.Properties["Hız"] = $"{speed} MT/s";
                if (MemoryTypeName(obj["SMBIOSMemoryType"]) is { } type) dev.Properties["Tür"] = type;
                if (obj["ConfiguredClockSpeed"] is not null && Convert.ToUInt32(obj["ConfiguredClockSpeed"]) is > 0 and var running)
                    dev.Properties["Çalıştığı hız"] = $"{running} MT/s";
                dev.Properties["Yuva (Slot)"] = locator;
                list.Add(dev);
            }
        }
        catch (Exception ex)
        {
            warning = $" Fiziksel RAM yuvaları okunamadı: {ex.Message}";
        }

        return (list, warning);
    }

    private static (List<HardwareDevice> Devices, string? Warning) ReadStorageDrives(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var list = new List<HardwareDevice>();
        string? warning = null;

        try
        {
            var volumes = ReadVolumesByDisk();
            var kinds = ReadDiskKinds();
            using var searcher = CreateSearcher(@"root\CIMV2", "SELECT DeviceID, Model, Manufacturer, SerialNumber, Size, InterfaceType, MediaType, Status FROM Win32_DiskDrive");
            foreach (ManagementObject obj in searcher.Get())
            {
                var deviceIdPath = CleanWmiValue(obj["DeviceID"]) ?? Guid.NewGuid().ToString("N");
                var model = CleanWmiValue(obj["Model"]) ?? "Bilgi okunamadı";
                var rawMfg = CleanWmiValue(obj["Manufacturer"]);
                var mfg = (string.IsNullOrWhiteSpace(rawMfg) || rawMfg.Contains("Standard disk", StringComparison.OrdinalIgnoreCase))
                    ? InferStorageBrandFromModel(model)
                    : rawMfg;

                var serial = CleanSerial(CleanWmiValue(obj["SerialNumber"]));
                var iface = CleanWmiValue(obj["InterfaceType"]) ?? "Depolama Veriyolu";
                var media = CleanWmiValue(obj["MediaType"]);
                var status = CleanWmiValue(obj["Status"]);

                string? sizeText = null;
                if (obj["Size"] is not null && ulong.TryParse(obj["Size"].ToString(), out var sizeBytes) && sizeBytes > 0)
                {
                    var gb = sizeBytes / (1000d * 1000d * 1000d);
                    sizeText = gb >= 1000 ? $"{gb / 1000d:0.##} TB" : $"{gb:0} GB";
                }

                var hasSerial = !string.IsNullOrWhiteSpace(serial);
                var sigGroup = $"DISK|{model}|{sizeText}";
                var fp = hasSerial ? $"{sigGroup}|SN:{serial}" : $"{sigGroup}|PATH:{deviceIdPath}";

                // A02 Kabul Kriteri: Model okunamadığında aygıt listede görünür kalır!
                var dev = new HardwareDevice
                {
                    DeviceId = $"DEV-DISK-{ShortHash(fp)}",
                    Category = HardwareCategory.Storage,
                    Manufacturer = mfg,
                    Model = model,
                    CapacityOrSpec = sizeText,
                    ConnectionInterface = iface,
                    DataSource = DataSourceKind.WmiCim,
                    DataSourceDetail = "WMI Win32_DiskDrive",
                    MissingDataReason = model == "Bilgi okunamadı"
                        ? "Disk modeli denetleyici üzerinden okunamadı; aygıt listede korundu."
                        : (!hasSerial ? "Disk seri numarası standart kullanıcı yetkisiyle okunamadı." : null),
                    Identity = new PersistentHardwareIdentity
                    {
                        FingerprintKey = fp,
                        SignatureGroupKey = sigGroup,
                        Confidence = hasSerial ? IdentityConfidence.Definite : IdentityConfidence.Ambiguous,
                        ManufacturerCode = mfg,
                        ProductCode = model,
                        SerialNumber = serial,
                        PhysicalPathOrBus = deviceIdPath
                    }
                };

                if (!string.IsNullOrWhiteSpace(sizeText)) dev.Properties["Kapasite"] = sizeText;
                if (int.TryParse(System.Text.RegularExpressions.Regex.Match(deviceIdPath, @"\d+$").Value, out var diskNumber))
                {
                    if (kinds.GetValueOrDefault(diskNumber) is { } kind) dev.Properties["Tür"] = kind;
                    if (volumes.GetValueOrDefault(diskNumber) is { Count: > 0 } own)
                    {
                        dev.Properties["Dolu alan"] = $"{own.Sum(v => v.Total - v.Free) / 1e9:0.0} GB";
                        dev.Properties["Boş alan"] = $"{own.Sum(v => v.Free) / 1e9:0.0} GB";
                    }
                }
                dev.Properties["Arayüz"] = iface;
                if (!string.IsNullOrWhiteSpace(media)) dev.Properties["Medya Türü"] = media;
                if (!string.IsNullOrWhiteSpace(status)) dev.Properties["Windows Durum Bildirimi"] = status;
                list.Add(dev);
            }
        }
        catch (Exception ex)
        {
            warning = $"Depolama sürücüleri okunurken kısıt oluştu: {ex.Message}";
        }

        return (list, warning);
    }

    private static (List<HardwareDevice> Devices, string? Warning) ReadPowerAndBattery(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var list = new List<HardwareDevice>();
        string? warning = null;

        try
        {
            using var searcher = CreateSearcher(@"root\CIMV2", "SELECT DeviceID, Name, EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery");
            foreach (ManagementObject obj in searcher.Get())
            {
                var id = CleanWmiValue(obj["DeviceID"]) ?? "BAT0";
                var name = CleanWmiValue(obj["Name"]) ?? "Sistem Bataryası";
                var charge = obj["EstimatedChargeRemaining"]?.ToString();

                var fp = $"BAT|{id}|{name}";
                var dev = new HardwareDevice
                {
                    DeviceId = $"DEV-BAT-{ShortHash(fp)}",
                    Category = HardwareCategory.PowerAndBattery,
                    Manufacturer = "Sistem Güç Birimi",
                    Model = name,
                    CapacityOrSpec = charge is not null ? $"Anlık Şarj: %{charge}" : "Batarya Algılandı",
                    ConnectionInterface = "Dahili Güç Veriyolu",
                    DataSource = DataSourceKind.WmiCim,
                    DataSourceDetail = "WMI Win32_Battery",
                    Identity = new PersistentHardwareIdentity
                    {
                        FingerprintKey = fp,
                        SignatureGroupKey = $"BAT|{name}",
                        Confidence = IdentityConfidence.Definite,
                        ProductCode = name,
                        PhysicalPathOrBus = id
                    }
                };

                if (charge is not null) dev.Properties["Anlık Doluluk"] = $"%{charge}";
                list.Add(dev);
            }

            // Masaüstü bilgisayarda pil yoksa hata veya 0 sayma; Şebeke Gücü / Pil Yok olarak açıkça göster
            if (list.Count == 0)
            {
                list.Add(new HardwareDevice
                {
                    DeviceId = "DEV-PWR-ACONLY",
                    Category = HardwareCategory.PowerAndBattery,
                    Manufacturer = "Doğrudan Şebeke Gücü (AC)",
                    Model = "Batarya Bulunmuyor (Masaüstü / AC Güç)",
                    CapacityOrSpec = "Batarya testi bu sistemde uygulanamaz",
                    ConnectionInterface = "AC Güç Kaynağı",
                    DataSource = DataSourceKind.WmiCim,
                    DataSourceDetail = "WMI Win32_Battery (Kayıt yok)",
                    Identity = new PersistentHardwareIdentity
                    {
                        FingerprintKey = "PWR|AC_ONLY",
                        SignatureGroupKey = "PWR|AC_ONLY",
                        Confidence = IdentityConfidence.Definite
                    }
                });
            }
        }
        catch (Exception ex)
        {
            warning = $"Güç/Batarya sorgusu kısıtlandı: {ex.Message}";
        }

        return (list, warning);
    }

    private static HardwareDevice ReadCoolingSummary(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var searcher = CreateSearcher(@"root\CIMV2", "SELECT DeviceID, Name, Status FROM Win32_Fan");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = CleanWmiValue(obj["Name"]) ?? "Sistem Soğutma Fanı";
                var id = CleanWmiValue(obj["DeviceID"]) ?? "FAN0";
                return new HardwareDevice
                {
                    DeviceId = $"DEV-COOL-{ShortHash(id)}",
                    Category = HardwareCategory.Cooling,
                    Manufacturer = "ACPI Soğutma",
                    Model = name,
                    CapacityOrSpec = "Fan devri Soğutma testinde okunur",
                    ConnectionInterface = "Anakart Fan Başlığı",
                    DataSource = DataSourceKind.WmiCim,
                    DataSourceDetail = "WMI Win32_Fan",
                    MissingDataReason = "Anlık fan RPM ve çekirdek sıcaklığı standart kullanıcı yetkisinde 0 sayılmaz; Ölçülemedi (Yetki/Sürücü gerektirir) olarak ayrılır.",
                    Identity = new PersistentHardwareIdentity
                    {
                        FingerprintKey = $"FAN|{id}",
                        SignatureGroupKey = $"FAN|{name}",
                        Confidence = IdentityConfidence.Definite
                    }
                };
            }
        }
        catch
        {
        }

        // Kural 5: Okunamayan sensörü 0 veya arıza sayma!
        var fallback = new HardwareDevice
        {
            DeviceId = "DEV-COOL-UNMEASURABLE-STD",
            Category = HardwareCategory.Cooling,
            Manufacturer = "Soğutma ve Sensörler",
            Model = "Standart yetkiyle fan sensörü okunamadı",
            CapacityOrSpec = "Ölçülemedi (Arıza veya 0 RPM sayılmaz)",
            ConnectionInterface = "Super I/O • EC",
            DataSource = DataSourceKind.WmiCim,
            DataSourceDetail = "WMI Win32_Fan (Standart kullanıcı kipi)",
            MissingDataReason = "Windows standart kullanıcı yetkisinde Super I/O fan sensörünü paylaşmadı. Değer '0' veya 'Arızalı' kabul edilmez.",
            Identity = new PersistentHardwareIdentity
            {
                FingerprintKey = "COOL|STANDARD_USER_PLACEHOLDER",
                SignatureGroupKey = "COOL|PLACEHOLDER",
                Confidence = IdentityConfidence.Definite
            }
        };
        fallback.Properties["Sensör Durumu"] = "Ölçülemedi (Yönetici sürücüsü yüklenmeden okunamaz)";
        fallback.Properties["Kural Güvencesi"] = "Okunamayan sensör 0 veya arıza olarak değerlendirilmez.";
        return fallback;
    }

    private static List<HardwareDevice> ReadPeripherals(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var list = new List<HardwareDevice>();

        try
        {
            using var kbSearcher = CreateSearcher(@"root\CIMV2", "SELECT DeviceID, Description, Name FROM Win32_Keyboard");
            foreach (ManagementObject obj in kbSearcher.Get())
            {
                var id = CleanWmiValue(obj["DeviceID"]) ?? "KB0";
                var desc = CleanWmiValue(obj["Description"]) ?? CleanWmiValue(obj["Name"]) ?? "Klavye";
                list.Add(new HardwareDevice
                {
                    DeviceId = $"DEV-KB-{ShortHash(id)}",
                    Category = HardwareCategory.Peripheral,
                    Manufacturer = "Giriş Aygıtı",
                    Model = desc,
                    CapacityOrSpec = "Klavye",
                    ConnectionInterface = id.StartsWith("HID", StringComparison.OrdinalIgnoreCase) ? "USB / HID" : "Dahili Giriş",
                    DataSource = DataSourceKind.WmiCim,
                    DataSourceDetail = "WMI Win32_Keyboard",
                    Identity = new PersistentHardwareIdentity
                    {
                        FingerprintKey = $"KB|{id}",
                        SignatureGroupKey = $"KB|{desc}",
                        Confidence = IdentityConfidence.Definite,
                        PhysicalPathOrBus = id
                    }
                });
                break; // Ana klavye temsili
            }

            using var mouseSearcher = CreateSearcher(@"root\CIMV2", "SELECT DeviceID, Name, Manufacturer FROM Win32_PointingDevice");
            foreach (ManagementObject obj in mouseSearcher.Get())
            {
                var id = CleanWmiValue(obj["DeviceID"]) ?? "PTR0";
                var name = CleanWmiValue(obj["Name"]) ?? "İşaretleme Aygıtı";
                var mfg = CleanWmiValue(obj["Manufacturer"]) ?? "Giriş Aygıtı";
                list.Add(new HardwareDevice
                {
                    DeviceId = $"DEV-PTR-{ShortHash(id)}",
                    Category = HardwareCategory.Peripheral,
                    Manufacturer = mfg,
                    Model = name,
                    CapacityOrSpec = "Fare / Dokunmatik Yüzey",
                    ConnectionInterface = "HID İşaretleme",
                    DataSource = DataSourceKind.WmiCim,
                    DataSourceDetail = "WMI Win32_PointingDevice",
                    Identity = new PersistentHardwareIdentity
                    {
                        FingerprintKey = $"PTR|{id}",
                        SignatureGroupKey = $"PTR|{name}",
                        Confidence = IdentityConfidence.Definite,
                        PhysicalPathOrBus = id
                    }
                });
                break;
            }

            using var soundSearcher = CreateSearcher(@"root\CIMV2", "SELECT DeviceID, Name, Manufacturer FROM Win32_SoundDevice");
            foreach (ManagementObject obj in soundSearcher.Get())
            {
                var id = CleanWmiValue(obj["DeviceID"]) ?? "SND0";
                var name = CleanWmiValue(obj["Name"]) ?? "Ses Aygıtı";
                var mfg = CleanWmiValue(obj["Manufacturer"]) ?? "Ses Denetleyicisi";
                list.Add(new HardwareDevice
                {
                    DeviceId = $"DEV-SND-{ShortHash(id)}",
                    Category = HardwareCategory.Peripheral,
                    Manufacturer = mfg,
                    Model = name,
                    CapacityOrSpec = "Ses Çıkış / Giriş Birimi",
                    ConnectionInterface = "Ses Veriyolu",
                    DataSource = DataSourceKind.WmiCim,
                    DataSourceDetail = "WMI Win32_SoundDevice",
                    Identity = new PersistentHardwareIdentity
                    {
                        FingerprintKey = $"SND|{id}",
                        SignatureGroupKey = $"SND|{name}",
                        Confidence = IdentityConfidence.Definite,
                        PhysicalPathOrBus = id
                    }
                });
                break;
            }
        }
        catch
        {
        }

        foreach (var wifi in WifiReader.Adapters())
        {
            list.Add(new HardwareDevice
            {
                DeviceId = $"DEV-WIFI-{ShortHash(wifi.Id.ToString())}",
                Category = HardwareCategory.Peripheral,
                Manufacturer = "Kablosuz ağ",
                Model = wifi.Name,
                CapacityOrSpec = "Wi-Fi",
                ConnectionInterface = "Wi-Fi",
                DataSource = DataSourceKind.WindowsSystemApi,
                DataSourceDetail = "Windows WLAN API",
                Identity = new PersistentHardwareIdentity
                {
                    FingerprintKey = $"WIFI|{wifi.Id}",
                    SignatureGroupKey = $"WIFI|{wifi.Name}",
                    Confidence = IdentityConfidence.Definite,
                    PhysicalPathOrBus = wifi.Id.ToString()
                }
            });
        }

        return list;
    }

    private static ManagementObjectSearcher CreateSearcher(string scopeNamespace, string query)
    {
        var scope = new ManagementScope($@"\\.\{scopeNamespace}");
        var options = new System.Management.EnumerationOptions
        {
            Timeout = WmiTimeout,
            ReturnImmediately = true,
            Rewindable = false
        };
        return new ManagementObjectSearcher(scope, new ObjectQuery(query), options);
    }

    private static string? DecodeWmiUint16String(object? raw)
    {
        if (raw is not ushort[] chars || chars.Length == 0)
        {
            return null;
        }

        var sb = new StringBuilder(chars.Length);
        foreach (var ch in chars)
        {
            if (ch == 0)
            {
                break;
            }
            if (ch >= 32 && ch < 127)
            {
                sb.Append((char)ch);
            }
        }

        var result = sb.ToString().Trim();
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }

    private static List<string> ExtractDisplayPathTokens(string? win32DeviceId)
    {
        if (string.IsNullOrWhiteSpace(win32DeviceId))
        {
            return new List<string>();
        }

        // Örn: \\?\DISPLAY#GSM5B09#5&23a81e0&0&UID4352#{e6f07b5f...}
        var parts = win32DeviceId.Split(new[] { '#', '\\' }, StringSplitOptions.RemoveEmptyEntries);
        return parts
            .Where(p => !p.StartsWith("?") && !p.StartsWith("{") && !string.Equals(p, "DISPLAY", StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToList();
    }

    private static string MapVideoOutputTechnology(long tech) => tech switch
    {
        4 => "DVI",
        5 => "HDMI",
        10 => "DisplayPort (Harici)",
        11 => "Dahili Panel (eDP / LVDS)",
        2147483648 => "Dahili Panel (eDP / LVDS)",
        0 => "VGA (HD15)",
        _ => "Görüntü Çıkışı"
    };

    private static string? ExpandEdidVendorCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        return code.ToUpperInvariant() switch
        {
            "ACI" or "AUS" => "ASUS",
            "ACR" => "Acer",
            "AOC" => "AOC",
            "AUO" => "AU Optronics (Dahili Panel)",
            "BNQ" => "BenQ",
            "BOE" => "BOE (Dahili Panel)",
            "CMN" => "Innolux (Dahili Panel)",
            "DEL" => "Dell",
            "GSM" or "LGD" => "LG",
            "HPN" or "HWP" => "HP",
            "LEN" => "Lenovo",
            "MSI" => "MSI",
            "PHL" => "Philips",
            "SAM" or "SDC" => "Samsung",
            "VSC" => "ViewSonic",
            _ => code.ToUpperInvariant()
        };
    }

    private static string NormalizeVendor(string vendor)
    {
        if (vendor.Contains("Intel", StringComparison.OrdinalIgnoreCase)) return "Intel";
        if (vendor.Contains("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase) || vendor.Contains("AuthenticAMD", StringComparison.OrdinalIgnoreCase)) return "AMD";
        return vendor;
    }

    private static string InferStorageBrandFromModel(string model)
    {
        if (string.IsNullOrWhiteSpace(model) || model == "Bilgi okunamadı") return "Bilgi okunamadı";
        var firstWord = model.Split(' ', '-', '_').FirstOrDefault();
        if (model.StartsWith("CT", StringComparison.OrdinalIgnoreCase)) return "Crucial";
        if (model.StartsWith("WDC", StringComparison.OrdinalIgnoreCase) || model.StartsWith("WD", StringComparison.OrdinalIgnoreCase)) return "Western Digital";
        if (model.StartsWith("ST", StringComparison.OrdinalIgnoreCase)) return "Seagate";
        return !string.IsNullOrWhiteSpace(firstWord) && firstWord.Length >= 2 ? firstWord : "Depolama Üreticisi";
    }

    private static string? CleanWmiValue(object? val)
    {
        var str = val?.ToString()?.Trim();
        if (string.IsNullOrWhiteSpace(str) ||
            str.Equals("To Be Filled By O.E.M.", StringComparison.OrdinalIgnoreCase) ||
            str.Equals("Default string", StringComparison.OrdinalIgnoreCase) ||
            str.Equals("System Product Name", StringComparison.OrdinalIgnoreCase) ||
            str.Equals("System Manufacturer", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return str;
    }

    private static string? CleanSerial(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial) ||
            serial.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            serial.Equals("00000000", StringComparison.OrdinalIgnoreCase) ||
            serial.Equals("0", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return serial.Trim();
    }

    private static string ShortHash(string input)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..10];
    }
}
