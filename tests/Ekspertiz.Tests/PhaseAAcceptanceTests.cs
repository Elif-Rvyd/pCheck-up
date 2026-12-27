using Ekspertiz.Application.Interfaces;
using Ekspertiz.Application.Services;
using Ekspertiz.Diagnostics.Display;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Ekspertiz.Infrastructure.Persistence;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class PhaseAAcceptanceTests
{
    [Fact]
    public void SamePointMarkedOnTwoColors_ProducesSingleMergedFinding_WithBothColors()
    {
        // Kabul Senaryosu: İkinci monitörde aynı noktayı iki ayrı renkte (Kırmızı ve Mavi) işaretle -> Tek bulgu oluşmalı.
        var marks = new[]
        {
            new RawColorMark(DisplayTestColor.Red, PixelX: 840, PixelY: 510, PanelWidthPx: 1920, PanelHeightPx: 1080, DateTimeOffset.UtcNow),
            new RawColorMark(DisplayTestColor.Blue, PixelX: 845, PixelY: 513, PanelWidthPx: 1920, PanelHeightPx: 1080, DateTimeOffset.UtcNow)
        };

        var findings = DisplayPointDeduplicationRule.MergeMarksIntoFindings(marks);

        Assert.Single(findings);
        Assert.Equal(2, findings[0].ObservedColors.Count);
        Assert.Contains(DisplayTestColor.Red, findings[0].ObservedColors);
        Assert.Contains(DisplayTestColor.Blue, findings[0].ObservedColors);
        Assert.Equal(DataSourceKind.UserObservation, findings[0].Source);
    }

    [Fact]
    public async Task RestartWithSwappedMonitorOrder_KeepsFindingOnPhysicalSecondMonitor_AndFirstRemainsUntested()
    {
        // Kabul Senaryosu:
        // 1) İki monitör bağlı. Yalnızca ikinci monitöre iki renkte aynı nokta işaretlenip kapatılıyor.
        // 2) Monitörlerin Windows sırası (DISPLAY1 <-> DISPLAY2) yer değiştiriyor ve uygulama yeniden açılıyor.
        // 3) Bulgu yanlış ekrana geçmemeli; fiziksel ikinci monitörde kalmalı, ilk ekran "Test Edilmedi" görünmeli.
        var tempDir = Path.Combine(Path.GetTempPath(), $"EkspertizTest_{Guid.NewGuid():N}");
        try
        {
            var repo = new JsonFileSessionRepository(tempDir);
            var engine = new DisplayColorTestEngine();

            var monAInitial = CreateDefiniteMonitor("DEV-MON-A", "DEL", "U2422H", "SN-AAA111", @"\\.\DISPLAY1", isPrimary: true, boundsX: 0);
            var monBInitial = CreateDefiniteMonitor("DEV-MON-B", "SAM", "G50A", "SN-BBB222", @"\\.\DISPLAY2", isPrimary: false, boundsX: 1920);
            var unreadableDisk = CreateUnreadableModelDisk("DEV-DISK-UNKNOWN");

            var firstProbe = new FakeHardwareProbe(new[] { monAInitial, monBInitial, unreadableDisk });
            var coordinator1 = new InspectionCoordinator(firstProbe, repo, engine);

            await coordinator1.StartOrResumeStartupScanAsync(forceNewSession: true);

            // Modeli okunamayan disk listede görünür kalmalı
            Assert.Contains(coordinator1.CurrentSession!.Devices, d => d.Category == HardwareCategory.Storage && d.Model == "Bilgi okunamadı");

            // İkinci monitörde (MON-B) aynı noktayı Kırmızı ve Yeşil renkte işaretle
            await coordinator1.RecordDisplayColorTestAsync(new CompleteDisplayColorTestRequest(
                DeviceId: "DEV-MON-B",
                StartedAtUtc: DateTimeOffset.UtcNow.AddSeconds(-20),
                EndedAtUtc: DateTimeOffset.UtcNow,
                ShownColors: engine.GetStandardFiveColorSequence(),
                SkippedColors: Array.Empty<DisplayTestColor>(),
                RawMarks: new[]
                {
                    new RawColorMark(DisplayTestColor.Red, 1200, 400, 2560, 1440, DateTimeOffset.UtcNow),
                    new RawColorMark(DisplayTestColor.Green, 1202, 401, 2560, 1440, DateTimeOffset.UtcNow)
                },
                GeneralObservationNote: null,
                ExecutionState: AttemptExecutionState.Completed));

            // Uygulama kapandı; kablolar / Windows ekran sırası değişti (SAM artık DISPLAY1 ve Primary oldu, DEL artık DISPLAY2 oldu!)
            var monBSwapped = CreateDefiniteMonitor("DEV-NEWSCAN-1", "SAM", "G50A", "SN-BBB222", @"\\.\DISPLAY1", isPrimary: true, boundsX: 0);
            var monASwapped = CreateDefiniteMonitor("DEV-NEWSCAN-2", "DEL", "U2422H", "SN-AAA111", @"\\.\DISPLAY2", isPrimary: false, boundsX: 2560);

            var secondProbe = new FakeHardwareProbe(new[] { monBSwapped, monASwapped, unreadableDisk });
            var coordinator2 = new InspectionCoordinator(secondProbe, repo, engine);

            await coordinator2.StartOrResumeStartupScanAsync(forceNewSession: false);

            var reopenedDevices = coordinator2.CurrentSession!.Devices;
            var reopenedSam = reopenedDevices.Single(d => d.Identity.SerialNumber == "SN-BBB222");
            var reopenedDell = reopenedDevices.Single(d => d.Identity.SerialNumber == "SN-AAA111");

            Assert.Equal(DeviceTestStatus.TestedWithObservations, reopenedSam.TestStatus);
            Assert.Equal(DeviceTestStatus.Untested, reopenedDell.TestStatus);

            var samAttempts = coordinator2.GetAttemptsForDevice(reopenedSam.DeviceId);
            Assert.Single(samAttempts);
            Assert.Single(samAttempts[0].DisplayPointFindings);
            Assert.Empty(coordinator2.GetAttemptsForDevice(reopenedDell.DeviceId));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AmbiguousIdenticalMonitorsWithoutSerial_WhenOrderChanges_DoesNotAutoAttach_RequiresUserConfirmation()
    {
        // Kabul Senaryosu: Eşleşme belirsizse (seri numarası yok ve sıra değişmiş) bulgu otomatik onaylanmamalı, kullanıcıya sorulmalı.
        var tempDir = Path.Combine(Path.GetTempPath(), $"EkspertizAmbiguous_{Guid.NewGuid():N}");
        try
        {
            var repo = new JsonFileSessionRepository(tempDir);
            var engine = new DisplayColorTestEngine();

            var mon1 = CreateAmbiguousMonitor("DEV-AMB-1", "AOC", "24G2", @"\\.\DISPLAY1", isPrimary: true);
            var mon2 = CreateAmbiguousMonitor("DEV-AMB-2", "AOC", "24G2", @"\\.\DISPLAY2", isPrimary: false);

            var coord1 = new InspectionCoordinator(new FakeHardwareProbe(new[] { mon1, mon2 }), repo, engine);
            await coord1.StartOrResumeStartupScanAsync(forceNewSession: true);

            await coord1.RecordDisplayColorTestAsync(new CompleteDisplayColorTestRequest(
                DeviceId: "DEV-AMB-2",
                StartedAtUtc: DateTimeOffset.UtcNow.AddSeconds(-10),
                EndedAtUtc: DateTimeOffset.UtcNow,
                ShownColors: engine.GetStandardFiveColorSequence(),
                SkippedColors: Array.Empty<DisplayTestColor>(),
                RawMarks: new[] { new RawColorMark(DisplayTestColor.White, 300, 300, 1920, 1080, DateTimeOffset.UtcNow) },
                GeneralObservationNote: null,
                ExecutionState: AttemptExecutionState.Completed));

            // Yeniden açılışta yine seri numarasız iki özdeş ekran taranıyor -> otomatik bağlanmamalı!
            var reopenedScan1 = CreateAmbiguousMonitor("DEV-RESCAN-A", "AOC", "24G2", @"\\.\DISPLAY1", isPrimary: true);
            var reopenedScan2 = CreateAmbiguousMonitor("DEV-RESCAN-B", "AOC", "24G2", @"\\.\DISPLAY2", isPrimary: false);

            var coord2 = new InspectionCoordinator(new FakeHardwareProbe(new[] { reopenedScan1, reopenedScan2 }), repo, engine);
            await coord2.StartOrResumeStartupScanAsync(forceNewSession: false);

            Assert.NotEmpty(coord2.CurrentAmbiguousMatches);
            // Hiçbir yeni taranan belirsiz ekrana otomatik olarak TestedWithObservations atanmış olmamalı
            var activeConnected = coord2.CurrentSession!.Devices.Where(d => d.ConnectionStatus == DeviceConnectionStatus.Connected).ToList();
            Assert.DoesNotContain(activeConnected, d => d.TestStatus == DeviceTestStatus.TestedWithObservations);
            Assert.Contains(activeConnected, d => d.TestStatus == DeviceTestStatus.AmbiguousPendingConfirmation);

            // Kullanıcı fiziksel olarak kontrol edip DEV-RESCAN-A ekranının önceki DEV-AMB-2 olduğunu onayladığında bağlanmalı
            await coord2.ConfirmAmbiguousDeviceMatchAsync("DEV-RESCAN-A", "DEV-AMB-2");
            var confirmed = coord2.CurrentSession.Devices.Single(d => d.DeviceId == "DEV-RESCAN-A");
            Assert.Equal(DeviceTestStatus.TestedWithObservations, confirmed.TestStatus);
            Assert.Single(coord2.GetAttemptsForDevice("DEV-RESCAN-A"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task CorruptedPrimaryJsonFile_RecoversFromAtomicBackupFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"EkspertizAtomic_{Guid.NewGuid():N}");
        try
        {
            var repo = new JsonFileSessionRepository(tempDir);
            var session = new InspectionSession
            {
                SessionId = "SES-ATOMIC-01",
                ComputerFingerprint = "PC-TEST",
                ComputerManufacturer = "TestPC",
                ComputerModel = "ModelX",
                CreatedAtUtc = DateTimeOffset.UtcNow
            };

            // İlk kayıt ve güncelleme (.bak oluşması için iki kez kaydet)
            await repo.SaveSessionAtomicallyAsync(session);
            session.ComputerModel = "ModelX-Updated";
            await repo.SaveSessionAtomicallyAsync(session);

            // Ana JSON dosyasını boz
            var mainJsonPath = Path.Combine(tempDir, "SES-ATOMIC-01.json");
            await File.WriteAllTextAsync(mainJsonPath, "{ BOZUK_JSON_ICERIGI ");

            // Yükleme önceki geçerli .bak kaydından kurtarmalı
            var recovered = await repo.LoadSessionByIdAsync("SES-ATOMIC-01");
            Assert.NotNull(recovered);
            Assert.Equal("SES-ATOMIC-01", recovered!.SessionId);
            Assert.Equal("ModelX", recovered.ComputerModel);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static HardwareDevice CreateDefiniteMonitor(
        string id,
        string vendor,
        string model,
        string serial,
        string winName,
        bool isPrimary,
        int boundsX)
    {
        var sig = $"DISP|{vendor}|{model}";
        return new HardwareDevice
        {
            DeviceId = id,
            Category = HardwareCategory.Display,
            Manufacturer = vendor,
            Model = model,
            DataSource = DataSourceKind.WindowsSystemApi,
            DisplayInfo = new DisplayDescriptor
            {
                WindowsDeviceName = winName,
                IsPrimary = isPrimary,
                BoundsX = boundsX,
                BoundsY = 0,
                WidthPx = 2560,
                HeightPx = 1440,
                RefreshRateHz = 144
            },
            Identity = new PersistentHardwareIdentity
            {
                FingerprintKey = $"{sig}|SN:{serial}",
                SignatureGroupKey = sig,
                Confidence = IdentityConfidence.Definite,
                ManufacturerCode = vendor,
                ProductCode = model,
                SerialNumber = serial
            }
        };
    }

    private static HardwareDevice CreateAmbiguousMonitor(
        string id,
        string vendor,
        string model,
        string winName,
        bool isPrimary)
    {
        var sig = $"DISP|{vendor}|{model}";
        return new HardwareDevice
        {
            DeviceId = id,
            Category = HardwareCategory.Display,
            Manufacturer = vendor,
            Model = model,
            DataSource = DataSourceKind.WindowsSystemApi,
            DisplayInfo = new DisplayDescriptor
            {
                WindowsDeviceName = winName,
                IsPrimary = isPrimary,
                BoundsX = isPrimary ? 0 : 1920,
                BoundsY = 0,
                WidthPx = 1920,
                HeightPx = 1080,
                RefreshRateHz = 60
            },
            Identity = new PersistentHardwareIdentity
            {
                FingerprintKey = $"{sig}|NOSERIAL",
                SignatureGroupKey = sig,
                Confidence = IdentityConfidence.Ambiguous,
                ManufacturerCode = vendor,
                ProductCode = model,
                SerialNumber = null
            }
        };
    }

    private static HardwareDevice CreateUnreadableModelDisk(string id)
    {
        return new HardwareDevice
        {
            DeviceId = id,
            Category = HardwareCategory.Storage,
            Manufacturer = "Bilgi okunamadı",
            Model = "Bilgi okunamadı",
            CapacityOrSpec = "512 GB",
            DataSource = DataSourceKind.WmiCim,
            MissingDataReason = "Disk modeli denetleyici üzerinden okunamadı; aygıt listede korundu.",
            Identity = new PersistentHardwareIdentity
            {
                FingerprintKey = "DISK|UNKNOWN|PATH:PHYSICALDRIVE1",
                SignatureGroupKey = "DISK|UNKNOWN|512 GB",
                Confidence = IdentityConfidence.Ambiguous
            }
        };
    }

    private sealed class FakeHardwareProbe : IHardwareInventoryProbe
    {
        private readonly IReadOnlyList<HardwareDevice> _devices;

        public FakeHardwareProbe(IReadOnlyList<HardwareDevice> devices)
        {
            _devices = devices;
        }

        public async IAsyncEnumerable<HardwareBatchUpdate> ScanInventoryStreamAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new HardwareBatchUpdate(
                new ComputerSystemHeader("PC-FAKE-01", "Örnek Üretici", "Test Cihazı", null),
                null,
                null);

            foreach (var d in _devices)
            {
                await Task.Yield();
                // Klonlayarak gerçek tarama gibi yeni örnek döndür
                var clone = new HardwareDevice
                {
                    DeviceId = d.DeviceId,
                    Category = d.Category,
                    Manufacturer = d.Manufacturer,
                    Model = d.Model,
                    CapacityOrSpec = d.CapacityOrSpec,
                    ConnectionInterface = d.ConnectionInterface,
                    DataSource = d.DataSource,
                    MissingDataReason = d.MissingDataReason,
                    DisplayInfo = d.DisplayInfo,
                    Identity = d.Identity
                };
                yield return new HardwareBatchUpdate(null, clone, null);
            }
        }

        public Task<IReadOnlyList<DisplayDescriptor>> GetActiveDisplaysAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyList<DisplayDescriptor> displays = _devices
                .Where(d => d.DisplayInfo is not null)
                .Select(d => d.DisplayInfo!)
                .ToList();
            return Task.FromResult(displays);
        }

        public Task<SystemDeviceHealthSnapshot> ProbeSystemDeviceAndErrorHistoryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SystemDeviceHealthSnapshot(0, Array.Empty<string>(), 0, DateTimeOffset.UtcNow.AddDays(-7), DateTimeOffset.UtcNow, "Son 7 gün", null));

        public Task<IReadOnlyList<DiskReadOnlyHealthRecord>> ProbeReadOnlyDiskHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DiskReadOnlyHealthRecord>>(Array.Empty<DiskReadOnlyHealthRecord>());

        public Task<BatteryHealthSnapshot> ProbeBatteryCapacityRatioAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BatteryHealthSnapshot(false, null, true, null, null, null, "Test", null));

        public Task<SynchronizedTelemetrySample> ProbeSynchronizedTelemetryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SynchronizedTelemetrySample(DateTimeOffset.UtcNow, 15, 48, 3200, null, null, null, null, false, null));

        public Task<IReadOnlyList<string>> DiscoverAudioAndCameraEndpointsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "Ses" });

        public Task<IReadOnlyList<PortCheckEntry>> DiscoverPortsAndConnectionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PortCheckEntry>>(Array.Empty<PortCheckEntry>());
    }
}
