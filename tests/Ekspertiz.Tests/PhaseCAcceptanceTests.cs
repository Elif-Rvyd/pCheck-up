using Ekspertiz.Application.Interfaces;
using Ekspertiz.Application.Services;
using Ekspertiz.Diagnostics.Display;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Ekspertiz.Infrastructure.Persistence;
using Ekspertiz.Reporting.Pdf;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class PhaseCAcceptanceTests
{
    [Fact]
    public async Task PhysicalHazardDeclaration_BlocksQuickInspectionImmediately()
    {
        // C01: "Tehlike beyanında testi engelle."
        var tempDir = Path.Combine(Path.GetTempPath(), $"EkspertizPhaseC_Hazard_{Guid.NewGuid():N}");
        try
        {
            var repo = new JsonFileSessionRepository(tempDir);
            var engine = new DisplayColorTestEngine();
            var coord = new InspectionCoordinator(new LaptopFakeProbe(unreadableBattery: false), repo, engine);

            await coord.StartOrResumeStartupScanAsync(forceNewSession: true);
            var summary = await coord.StartOrResumeQuickInspectionAsync(
                visiblePhysicalHazardDeclared: true,
                hazardNote: "Batarya şişkinliği görüldü");

            Assert.True(summary.BlockedByHazardDeclaration);
            Assert.Equal(QuickInspectionState.BlockedByPhysicalHazard, summary.State);
            Assert.Null(summary.PreliminaryScoreOutOf100);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PartialReportAt300Seconds_UnreadableBatteryAndSkippedKeysNotCountedAsFaulty_AndResumePreservesCompletedTests()
    {
        // Faz C Kabul Kriterleri:
        // 1) "Ekran ve klavye dahil süre kaydediliyor. Beşinci dakikada (300 sn) bitmemiş oturum için kısmi özet açılıyor."
        // 2) "Atlanan tuş veya okunamayan pil arızalı sayılmıyor. Devam edildiğinde tamamlanan testler korunuyor."
        // 3) "Sekiz kısa kontrol bitse bile uzun testler raporda açık kalır."
        var tempDir = Path.Combine(Path.GetTempPath(), $"EkspertizPhaseC_Flow_{Guid.NewGuid():N}");
        try
        {
            var repo = new JsonFileSessionRepository(tempDir);
            var engine = new DisplayColorTestEngine();
            var pdfGen = new QuestPdfComponentReportGenerator();
            var probe = new LaptopFakeProbe(unreadableBattery: true);

            var coord = new InspectionCoordinator(probe, repo, engine, pdfGen);
            await coord.StartOrResumeStartupScanAsync(forceNewSession: true);

            await coord.StartOrResumeQuickInspectionAsync(visiblePhysicalHazardDeclared: false);

            // C02, C03 (okunamayan pil ile!), C04 çalıştırılır; ancak G1, E1 ve K1 henüz bitmeden 300. saniye dolar!
            await coord.RunQuickAutomatedStepsC02ToC04Async(skipAlreadyCompleted: false);
            var countAfterC04 = coord.CurrentSession!.Attempts.Count;

            var partialSummary = await coord.FinalizeOrOpenQuickSummaryAsync(
                isPartialAt300s: true,
                overrideElapsedSecondsForTesting: 300);

            Assert.True(partialSummary.IsPartialAt300Seconds);
            Assert.Equal(300, partialSummary.ElapsedTotalSeconds);
            Assert.Equal(QuickInspectionState.PausedAtPartialTimeout300s, partialSummary.State);
            Assert.True(partialSummary.QuickChecklistCompletionPercent < 100);

            // A1, D1, İ1, R1 geçti, B1 okunamadı -> Okunamayan pil 0 puan / arıza SAYILMADIĞI için değerlendirilenlerin ön puanı 100/100 olmalı!
            Assert.Equal(100, partialSummary.PreliminaryScoreOutOf100);

            var b1Step = partialSummary.StepItems.Single(s => s.ControlCode == "B1");
            Assert.Equal(FindingOutcome.Unmeasurable, b1Step.Outcome);

            // Şimdi kısmi özetten DEVAM ET (resumeFromPartial: true) -> Önceden tamamlanan A1, D1, İ1, R1 yeniden çalıştırılmamalı, korunmalı!
            await coord.StartOrResumeQuickInspectionAsync(visiblePhysicalHazardDeclared: false, resumeFromPartial: true);
            await coord.RunQuickAutomatedStepsC02ToC04Async(skipAlreadyCompleted: true);

            // A1, D1, İ1, R1 korunduğu için sadece ölçülemez olan B1 tekrar yoklanmış olabilir (diğer 4 test mükerrer çalışmadı)
            Assert.True(coord.CurrentSession.Attempts.Count <= countAfterC04 + 1);

            // Kalan G1, E1 ve K1 (1 tuş doğrulandı, 1 tuş atlandı) adımlarını tamamla
            await coord.RecordGraphicsQuickCheckG1Async(60.0, userConfirmedSmooth: true, userReportedArtifact: false, DateTimeOffset.UtcNow);

            var disp = coord.CurrentSession.Devices.Single(d => d.Category == HardwareCategory.Display);
            await coord.RecordDisplayColorTestAsync(new CompleteDisplayColorTestRequest(
                DeviceId: disp.DeviceId,
                StartedAtUtc: DateTimeOffset.UtcNow,
                EndedAtUtc: DateTimeOffset.UtcNow,
                ShownColors: engine.GetStandardFiveColorSequence(),
                SkippedColors: Array.Empty<DisplayTestColor>(),
                RawMarks: Array.Empty<RawColorMark>(),
                GeneralObservationNote: null,
                ExecutionState: AttemptExecutionState.Completed));

            // K1: A tuşu doğrulandı, Enter tuşu atlandı -> Atlanan tuş arızalı sayılmaz (puan yine 100/100 kalır, yalnızca kapsam kısmi olur!)
            await coord.RecordKeyboardQuickCheckK1Async(new[]
            {
                new KeyboardKeyCheckResult("Harf", "A", 65, KeyDownVerified: true, KeyUpVerified: true, WasRetriedAsSuspicious: false, WasSkippedByUser: false),
                new KeyboardKeyCheckResult("Kontrol", "Enter", 13, KeyDownVerified: false, KeyUpVerified: false, WasRetriedAsSuspicious: false, WasSkippedByUser: true)
            }, DateTimeOffset.UtcNow);

            var finalSummary = await coord.FinalizeOrOpenQuickSummaryAsync(isPartialAt300s: false, overrideElapsedSecondsForTesting: 268);

            Assert.Equal(100, finalSummary.PreliminaryScoreOutOf100);
            Assert.NotEmpty(finalSummary.RemainingLongAndMissingTests); // Uzun Faz D testleri raporda açık kalmalı!

            // Çevrim dışı Hızlı Rapor PDF kaydını doğrula
            var pdfPath = await coord.ExportQuickInspectionPdfAsync();
            Assert.True(File.Exists(pdfPath));
            Assert.True(new FileInfo(pdfPath).Length > 1000);

            // 14 tuşluk kısa kontrol tam test sayılmaz; tam testten sonra hızlı test klavyeyi yeniden sormaz.
            Assert.False(coord.HasFullKeyboardResult);
            var full = new FullKeyboardTest();
            foreach (var key in full.Keys) { full.Press(key.Code, 1000); full.Release(key.Code, 1080); }
            await coord.RecordKeyboardQuickCheckK1Async(full.Results(), DateTimeOffset.UtcNow);
            Assert.True(coord.HasFullKeyboardResult);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class LaptopFakeProbe : IHardwareInventoryProbe
    {
        private readonly bool _unreadableBattery;

        public LaptopFakeProbe(bool unreadableBattery)
        {
            _unreadableBattery = unreadableBattery;
        }

        public async IAsyncEnumerable<HardwareBatchUpdate> ScanInventoryStreamAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new HardwareBatchUpdate(new ComputerSystemHeader("PC-LAPTOP-C", "ÖrnekMarka", "DizüstüPro", null), null, null);

            foreach (var d in BuildDevices())
            {
                await Task.Yield();
                yield return new HardwareBatchUpdate(null, d, null);
            }
        }

        public Task<IReadOnlyList<DisplayDescriptor>> GetActiveDisplaysAsync(CancellationToken cancellationToken = default)
        {
            var disp = BuildDevices().First(d => d.DisplayInfo is not null).DisplayInfo!;
            return Task.FromResult<IReadOnlyList<DisplayDescriptor>>(new[] { disp });
        }

        public Task<SystemDeviceHealthSnapshot> ProbeSystemDeviceAndErrorHistoryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SystemDeviceHealthSnapshot(
                ProblematicPnpDeviceCount: 0,
                ProblematicDevicesSummary: Array.Empty<string>(),
                RecentCriticalOrErrorEventCount: 0,
                EventHistoryOldestUtc: DateTimeOffset.UtcNow.AddDays(-14),
                EventHistoryNewestUtc: DateTimeOffset.UtcNow,
                MissingHistoryPeriodNote: "Son 14 gün kapsandı.",
                AccessRestrictionNote: null));

        public Task<IReadOnlyList<DiskReadOnlyHealthRecord>> ProbeReadOnlyDiskHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DiskReadOnlyHealthRecord>>(new[]
            {
                new DiskReadOnlyHealthRecord("NVMe 512G", "SN-DSK-1", "Sağlıklı", "OK", HasCriticalWarning: false, IsReadable: true, "MSFT_PhysicalDisk", null)
            });

        public Task<BatteryHealthSnapshot> ProbeBatteryCapacityRatioAsync(CancellationToken cancellationToken = default)
        {
            if (_unreadableBattery)
            {
                return Task.FromResult(new BatteryHealthSnapshot(
                    BatteryPresent: true,
                    EstimatedChargeRemainingPercent: 82,
                    IsChargingOrOnAc: true,
                    DesignCapacityMilliWattHours: null,
                    FullChargeCapacityMilliWattHours: null,
                    WearRatioFullToDesignPercent: null,
                    DataSourceDetail: "WMI",
                    UnreadableReason: "mWh sayaçları okunamadı"));
            }

            return Task.FromResult(new BatteryHealthSnapshot(
                BatteryPresent: true,
                EstimatedChargeRemainingPercent: 80,
                IsChargingOrOnAc: false,
                DesignCapacityMilliWattHours: 50_000,
                FullChargeCapacityMilliWattHours: 45_000,
                WearRatioFullToDesignPercent: 90.0,
                DataSourceDetail: "WMI",
                UnreadableReason: null));
        }

        public Task<SynchronizedTelemetrySample> ProbeSynchronizedTelemetryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SynchronizedTelemetrySample(DateTimeOffset.UtcNow, 20, 52, 3400, null, null, null, null, false, null));

        public Task<IReadOnlyList<string>> DiscoverAudioAndCameraEndpointsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "Hoparlör", "Kamera" });

        public Task<IReadOnlyList<PortCheckEntry>> DiscoverPortsAndConnectionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PortCheckEntry>>(Array.Empty<PortCheckEntry>());

        private static IReadOnlyList<HardwareDevice> BuildDevices() => new[]
        {
            MakeDev("DEV-MB", HardwareCategory.Motherboard, "Örnek", "Anakart"),
            MakeDev("DEV-CPU", HardwareCategory.Processor, "Örnek", "İşlemci"),
            MakeDev("DEV-RAM", HardwareCategory.Memory, "Örnek", "16 GB RAM"),
            MakeDev("DEV-DISK", HardwareCategory.Storage, "Örnek", "NVMe 512G"),
            MakeDev("DEV-GPU", HardwareCategory.Graphics, "Örnek", "Grafik"),
            MakeDev("DEV-BAT", HardwareCategory.PowerAndBattery, "Örnek", "Dahili Batarya"),
            MakeDev("DEV-KB", HardwareCategory.Peripheral, "Örnek", "Standart Klavye"),
            new HardwareDevice
            {
                DeviceId = "DEV-DISP",
                Category = HardwareCategory.Display,
                Manufacturer = "BOE",
                Model = "Dahili Panel",
                DataSource = DataSourceKind.WindowsSystemApi,
                DisplayInfo = new DisplayDescriptor
                {
                    WindowsDeviceName = @"\\.\DISPLAY1",
                    IsPrimary = true,
                    BoundsX = 0,
                    BoundsY = 0,
                    WidthPx = 1920,
                    HeightPx = 1080,
                    RefreshRateHz = 60
                },
                Identity = new PersistentHardwareIdentity
                {
                    FingerprintKey = "DISP|BOE|INTERNAL",
                    SignatureGroupKey = "DISP|BOE",
                    Confidence = IdentityConfidence.Definite
                }
            }
        };

        private static HardwareDevice MakeDev(string id, HardwareCategory cat, string mfg, string model) => new()
        {
            DeviceId = id,
            Category = cat,
            Manufacturer = mfg,
            Model = model,
            DataSource = DataSourceKind.WmiCim,
            Identity = new PersistentHardwareIdentity
            {
                FingerprintKey = $"{cat}|{id}",
                SignatureGroupKey = $"{cat}|{model}",
                Confidence = IdentityConfidence.Definite,
                SerialNumber = id == "DEV-DISK" ? "SN-DSK-1" : null
            }
        };
    }
}
