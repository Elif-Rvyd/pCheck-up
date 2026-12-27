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

public sealed class PhaseBAcceptanceTests
{
    [Fact]
    public async Task CancelledRetest_PreservesPreviousValidResult_AndOpenObservationDoesNotDisappear()
    {
        // Faz B Kabul Kriteri 2:
        // "Yeniden test iptal edildiğinde önceki geçerli sonuç korunuyor. Açık kritik/uyarı bulgusu doğrulama yapılmadan kaybolmuyor."
        var tempDir = Path.Combine(Path.GetTempPath(), $"EkspertizPhaseB_Cancel_{Guid.NewGuid():N}");
        try
        {
            var repo = new JsonFileSessionRepository(tempDir);
            var engine = new DisplayColorTestEngine();
            var reportGen = new QuestPdfComponentReportGenerator();
            var monitor = CreateMonitor("DEV-MON-B1");

            var coordinator = new InspectionCoordinator(new SingleDeviceProbe(monitor), repo, engine, reportGen);
            await coordinator.StartOrResumeStartupScanAsync(forceNewSession: true);

            // 1. Geçerli deneme: 1 adet nokta kusuru (Uyarı / Gözlem) kaydedildi -> E1 ağırlığının yarısını (%50 -> 50/100 puan) alır
            await coordinator.RecordDisplayColorTestAsync(new CompleteDisplayColorTestRequest(
                DeviceId: monitor.DeviceId,
                StartedAtUtc: DateTimeOffset.UtcNow.AddMinutes(-3),
                EndedAtUtc: DateTimeOffset.UtcNow.AddMinutes(-2),
                ShownColors: engine.GetStandardFiveColorSequence(),
                SkippedColors: Array.Empty<DisplayTestColor>(),
                RawMarks: new[] { new RawColorMark(DisplayTestColor.Red, 400, 400, 1920, 1080, DateTimeOffset.UtcNow) },
                GeneralObservationNote: "Sağ üstte kırmızıda nokta",
                ExecutionState: AttemptExecutionState.Completed));

            // 2. Daha yeni bir deneme başlatıldı ama kullanıcı iptal etti (hiç nokta işaretlemeden çıktı)
            await coordinator.RecordDisplayColorTestAsync(new CompleteDisplayColorTestRequest(
                DeviceId: monitor.DeviceId,
                StartedAtUtc: DateTimeOffset.UtcNow.AddSeconds(-20),
                EndedAtUtc: DateTimeOffset.UtcNow,
                ShownColors: new[] { DisplayTestColor.Black },
                SkippedColors: Array.Empty<DisplayTestColor>(),
                RawMarks: Array.Empty<RawColorMark>(),
                GeneralObservationNote: null,
                ExecutionState: AttemptExecutionState.Cancelled,
                InterruptionReason: "Kullanıcı Esc ile iptal etti"));

            var evaluation = coordinator.EvaluateComponent(monitor);

            // Önceki geçerli sonuç (50/100 puan, %50 kapsam - E1:6 / Toplam:12) ve açık gözlem uyarısı korunmuş olmalı!
            Assert.True(evaluation.HasMoreRecentInterruption);
            Assert.True(evaluation.HasUnverifiedOpenCriticalOrObservation);
            Assert.Equal(50, evaluation.ScoreOutOf100);
            Assert.Equal(50, evaluation.CoveragePercent); // E1 (6) / (E1:6 + E2:3 + E3:3 = 12) = %50 kapsam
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
    public async Task SkippedColorStep_IsStoredAsNullSample_NeverConvertedToZero()
    {
        // Faz B04 Kuralı: "Eksik örneği sıfıra çevirme."
        var tempDir = Path.Combine(Path.GetTempPath(), $"EkspertizPhaseB_NullSample_{Guid.NewGuid():N}");
        try
        {
            var repo = new JsonFileSessionRepository(tempDir);
            var engine = new DisplayColorTestEngine();
            var monitor = CreateMonitor("DEV-MON-B2");

            var coordinator = new InspectionCoordinator(new SingleDeviceProbe(monitor), repo, engine);
            await coordinator.StartOrResumeStartupScanAsync(forceNewSession: true);

            // Mavi renk atlandı, diğer 4 renk incelendi ve kusur işaretlenmedi
            var attempt = await coordinator.RecordDisplayColorTestAsync(new CompleteDisplayColorTestRequest(
                DeviceId: monitor.DeviceId,
                StartedAtUtc: DateTimeOffset.UtcNow.AddSeconds(-30),
                EndedAtUtc: DateTimeOffset.UtcNow,
                ShownColors: new[] { DisplayTestColor.Black, DisplayTestColor.White, DisplayTestColor.Red, DisplayTestColor.Green },
                SkippedColors: new[] { DisplayTestColor.Blue },
                RawMarks: Array.Empty<RawColorMark>(),
                GeneralObservationNote: null,
                ExecutionState: AttemptExecutionState.Completed));

            var blueSample = attempt.TimeSeriesSamples.Single(s => s.MetricName.Contains("Mavi"));
            var blackSample = attempt.TimeSeriesSamples.Single(s => s.MetricName.Contains("Siyah"));

            Assert.Null(blueSample.Value); // Atlanan adım 0 DEĞİL, null!
            Assert.Equal(0d, blackSample.Value); // İncelenip kusur bulunmayan adım 0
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
    public async Task OfflinePdfExport_ConsistentWithPreview_RedactsPersonalAttachments_AndPreservesMeasurementsOnExportFailure()
    {
        // Faz B Kabul Kriteri 1 & 3:
        // - Başarılı, uyarılı ve atlanan kontroller parça sayfasında ve aynı sürümün çıktısında tutarlı görünüyor.
        // - Kişisel ekler paylaşım dışında tutuluyor.
        // - İnternet kapalıyken rapor kaydediliyor; dışa aktarma hatasında ölçümler korunuyor ve işlem yeniden denenebiliyor.
        var tempDir = Path.Combine(Path.GetTempPath(), $"EkspertizPhaseB_Pdf_{Guid.NewGuid():N}");
        try
        {
            var repo = new JsonFileSessionRepository(tempDir);
            var engine = new DisplayColorTestEngine();
            var reportGen = new QuestPdfComponentReportGenerator();
            var monitor = CreateMonitor("DEV-MON-PDF");

            var coordinator = new InspectionCoordinator(new SingleDeviceProbe(monitor), repo, engine, reportGen);
            await coordinator.StartOrResumeStartupScanAsync(forceNewSession: true);

            await coordinator.RecordDisplayColorTestAsync(new CompleteDisplayColorTestRequest(
                DeviceId: monitor.DeviceId,
                StartedAtUtc: DateTimeOffset.UtcNow.AddSeconds(-40),
                EndedAtUtc: DateTimeOffset.UtcNow,
                ShownColors: engine.GetStandardFiveColorSequence(),
                SkippedColors: Array.Empty<DisplayTestColor>(),
                RawMarks: Array.Empty<RawColorMark>(),
                GeneralObservationNote: null,
                ExecutionState: AttemptExecutionState.Completed));

            // Kişisel fotoğraf / özel not ekle -> PDF ve paylaşım önizlemesinde görünmemeli!
            await coordinator.AddUserNoteOrPhotoAsync(
                monitor.DeviceId,
                userNote: "GIZLI_SATICI_TELEFON_NOTU_0555",
                localPhotoFilePath: @"C:\OzelKlasor\kisisel_foto.jpg",
                excludeFromSharedReport: true);

            // Paylaşıma açık teknik not ekle -> Önizlemede görünmeli
            await coordinator.AddUserNoteOrPhotoAsync(
                monitor.DeviceId,
                userNote: "Panel mat kaplamalı, çizik görülmedi.",
                localPhotoFilePath: null,
                excludeFromSharedReport: false);

            var (_, previewText) = coordinator.BuildComponentReportPreview(monitor);
            Assert.DoesNotContain("GIZLI_SATICI_TELEFON_NOTU_0555", previewText);
            Assert.DoesNotContain("SN-PRIVATE-999", previewText);
            Assert.Contains("Panel mat kaplamalı", previewText);
            Assert.Contains("100 / 100", previewText);
            Assert.Contains("Henüz yapay zekâ yorumu üretilmedi", previewText);

            // 1) Dışa aktarma hatası simülasyonu (geçersiz dosya yolu karakteri / boş dizin)
            await Assert.ThrowsAnyAsync<Exception>(() =>
                coordinator.ExportComponentReportPdfAsync(monitor, customTargetPdfPath: "   "));

            // Hata sonrasında ölçümler ve oturum kaydı %100 korunmuş olmalı!
            Assert.Single(coordinator.GetAttemptsForDevice(monitor.DeviceId));
            Assert.Empty(coordinator.GetReportsForDevice(monitor.DeviceId));

            // 2) Yeniden deneme -> Geçerli yola çevrim dışı PDF kaydetme başarılı olmalı!
            var validPdfPath = Path.Combine(tempDir, "Reports", "TestMonitor_v1.pdf");
            var exportedRecord = await coordinator.ExportComponentReportPdfAsync(monitor, validPdfPath);

            Assert.True(File.Exists(validPdfPath));
            Assert.True(new FileInfo(validPdfPath).Length > 1000);
            Assert.Equal(1, exportedRecord.VersionNumber);
            Assert.Equal(100, exportedRecord.ScoreOutOf100);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static HardwareDevice CreateMonitor(string id)
    {
        return new HardwareDevice
        {
            DeviceId = id,
            Category = HardwareCategory.Display,
            Manufacturer = "LG",
            Model = "27GP850",
            CapacityOrSpec = "2560x1440 • 165 Hz",
            ConnectionInterface = "DisplayPort",
            DataSource = DataSourceKind.WindowsSystemApi,
            DisplayInfo = new DisplayDescriptor
            {
                WindowsDeviceName = @"\\.\DISPLAY1",
                IsPrimary = true,
                BoundsX = 0,
                BoundsY = 0,
                WidthPx = 2560,
                HeightPx = 1440,
                RefreshRateHz = 165
            },
            Identity = new PersistentHardwareIdentity
            {
                FingerprintKey = "DISP|GSM|27GP850|SN:SN-PRIVATE-999",
                SignatureGroupKey = "DISP|GSM|27GP850",
                Confidence = IdentityConfidence.Definite,
                ManufacturerCode = "GSM",
                ProductCode = "27GP850",
                SerialNumber = "SN-PRIVATE-999"
            }
        };
    }

    private sealed class SingleDeviceProbe : IHardwareInventoryProbe
    {
        private readonly HardwareDevice _device;

        public SingleDeviceProbe(HardwareDevice device)
        {
            _device = device;
        }

        public async IAsyncEnumerable<HardwareBatchUpdate> ScanInventoryStreamAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new HardwareBatchUpdate(
                new ComputerSystemHeader("PC-B-TEST", "Örnek Sistem", "Masaüstü", null),
                _device,
                null);
            await Task.CompletedTask;
        }

        public Task<IReadOnlyList<DisplayDescriptor>> GetActiveDisplaysAsync(CancellationToken cancellationToken = default)
        {
            IReadOnlyList<DisplayDescriptor> list = _device.DisplayInfo is not null
                ? new[] { _device.DisplayInfo }
                : Array.Empty<DisplayDescriptor>();
            return Task.FromResult(list);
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
