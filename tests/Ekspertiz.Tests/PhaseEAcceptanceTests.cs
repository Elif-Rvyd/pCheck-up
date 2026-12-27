using System.Text.Json;
using Ekspertiz.Application.Interfaces;
using Ekspertiz.Application.Services;
using Ekspertiz.Diagnostics.Deep;
using Ekspertiz.Diagnostics.Display;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Ekspertiz.Infrastructure.Persistence;
using Ekspertiz.Reporting.Pdf;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class PhaseEAcceptanceTests
{
    [Fact]
    public void ExactPlanMath_29EarnedOutOf35Evaluated_Produces83ScoreAnd35Coverage_AndNoMeasurementsProducesNullScore()
    {
        // Faz E Kabul Kriteri 1:
        // "Örnek hesapta 29 / 35 kazanım 83/100 ön puan verir. Uygulanabilir ağırlık 100 ise kapsam %35’tir. Hiç ölçüm yoksa puan gösterilmez."
        var session = CreateLaptopSessionWith100ApplicableWeight("SES-E-MATH");

        // 1) Hiç ölçüm yokken puan null olmalı!
        var emptyReport = OverallDecisionRule.BuildGeneralDecisionReport(session, 1);
        Assert.Null(emptyReport.OverallScoreOutOf100);
        Assert.Equal(0, emptyReport.OverallCoveragePercent);
        Assert.Equal(100.0, emptyReport.TotalApplicableWeight);

        // 2) Değerlendirilen ağırlık = 35, Kazanılan ağırlık = 29 oluştur:
        // D1 (10) -> Pass (+10)
        // İ1 (6)  -> Pass (+6)
        // G1 (6)  -> Pass (+6)
        // R1 (5)  -> Pass (+5)
        // K1 (3)  -> Pass (+3 -> Toplam 30 olurdu; onun yerine:
        //   D1(10 Pass = 10) + İ1(6 Pass = 6) + G1(6 Pass = 6) + R1(5 Pass = 5) + B1(5 Pass = 5) + K1(3 Issue = 0) -> 32/35
        //   Tam 29 / 35 için:
        //   D1 (10 Pass = 10) + İ1 (6 Pass = 6) + G1 (6 Warning = 3) + E1 (6 Warning = 3) + R1 (5 Pass = 5) + F1 (2 Pass = 2)
        //   Değerlendirilen: 10 + 6 + 6 + 6 + 5 + 2 = 35!
        //   Kazanılan      : 10 + 6 + 3 + 3 + 5 + 2 = 29!
        AddCompletedAttempt(session, "D1", "DEV-DISK", FindingOutcome.Pass);
        AddCompletedAttempt(session, "İ1", "DEV-CPU", FindingOutcome.Pass);
        AddCompletedAttempt(session, "G1", "DEV-GPU", FindingOutcome.Warning);
        AddCompletedAttempt(session, "E1", "DEV-DISP", FindingOutcome.ObservationNoted);
        AddCompletedAttempt(session, "R1", "DEV-RAM", FindingOutcome.Pass);
        AddCompletedAttempt(session, "F1", "DEV-MB", FindingOutcome.Pass);

        var report = OverallDecisionRule.BuildGeneralDecisionReport(session, 1);

        Assert.Equal(100.0, report.TotalApplicableWeight);
        Assert.Equal(35.0, report.TotalEvaluatedWeight);
        Assert.Equal(29.0, report.TotalEarnedWeight);
        Assert.Equal(83, report.OverallScoreOutOf100);      // round(29 / 35 * 100) = 82.857 -> 83!
        Assert.Equal(35, report.OverallCoveragePercent);    // round(35 / 100 * 100) = %35!
    }

    [Fact]
    public void DesktopWithoutBattery_Excludes8PointBatteryGroup_AndPermissionDeniedStaysMissingInCoverage()
    {
        // Faz E Kabul Kriteri 2:
        // "Pili bulunmayan örnek masaüstünde 8 puanlık pil grubu çıkar. İzin verilmeyen bir test ise kapsamda eksik kalır."
        var desktopSession = CreateLaptopSessionWith100ApplicableWeight("SES-E-DESKTOP");
        desktopSession.Devices.RemoveAll(d => d.Category == HardwareCategory.PowerAndBattery);
        desktopSession.Devices.Add(new HardwareDevice
        {
            DeviceId = "DEV-PWR-ACONLY",
            Category = HardwareCategory.PowerAndBattery,
            Manufacturer = "AC",
            Model = "Masaüstü Güç",
            DataSource = DataSourceKind.WmiCim,
            Identity = new PersistentHardwareIdentity
            {
                FingerprintKey = "PWR|AC_ONLY",
                SignatureGroupKey = "PWR|AC_ONLY",
                Confidence = IdentityConfidence.Definite
            }
        });

        // Kamera/Ses izni reddedildi -> Unmeasurable olarak kayda girdi (0 puan / arıza değil, kapsamda eksik kalmalı!)
        AddCompletedAttempt(desktopSession, "M1", "DEV-MB", FindingOutcome.Unmeasurable, missingReason: "Kullanıcı ses izni vermedi");
        AddCompletedAttempt(desktopSession, "D1", "DEV-DISK", FindingOutcome.Pass);

        var report = OverallDecisionRule.BuildGeneralDecisionReport(desktopSession, 1);

        Assert.Equal(92.0, report.TotalApplicableWeight); // 100 - 8 (Pil) = 92!
        Assert.Equal(10.0, report.TotalEvaluatedWeight);  // Yalnızca D1 (10) değerlendirildi; M1 kapsamda eksik kaldı
        Assert.Equal(100, report.OverallScoreOutOf100);   // İzin reddi puanı düşürmedi!
        Assert.Contains(report.MissingControls, m => m.ControlCode == "M1");
    }

    [Fact]
    public async Task SameThermalThrottling_NotDeductedTwice_AndScreenPdfAndRedactedJsonMatchWithPersonalFieldsStripped()
    {
        // Faz E Kabul Kriteri 3 & E04:
        // "Aynı ısıl kısıtlama iki kez düşülmez. Ekran, PDF ve veri dosyasındaki aynı sürümün bulguları ve puanı eşleşir."
        var tempDir = Path.Combine(Path.GetTempPath(), $"EkspertizPhaseE_{Guid.NewGuid():N}");
        try
        {
            var repo = new JsonFileSessionRepository(tempDir);
            var engine = new DisplayColorTestEngine();
            var pdfGen = new QuestPdfComponentReportGenerator();
            var coord = new InspectionCoordinator(new PhaseEFakeProbe(), repo, engine, pdfGen);
            coord.RegisterDeepDiagnosticsExecutor(new DeepDiagnosticsEngine());

            await coord.StartOrResumeStartupScanAsync(forceNewSession: true);
            var session = coord.CurrentSession!;

            // Özel not ve yerel fotoğraf ekle (paylaşılan JSON ve PDF kopyasından ayıklanmalı!)
            await coord.AddUserNoteOrPhotoAsync("DEV-CPU", "OZEL_KISISEL_NOT_GIZLI", @"C:\Gizli\ev_fotom.jpg", excludeFromSharedReport: true);

            // Hem S2 (Soğutma: 5 ağırlık) hem İ2 (İşlemci: 6 ağırlık) aynı anda ısıl kısıtlama uyarısı (Warning) aldı!
            // Eğer iki kez düşülseydi: Kazanılan = 2.5 + 3.0 = 5.5 / 11 (%50 = 50 puan) olurdu.
            // Mükerrer düşüm engellendiği için: S2 yarıya düşer (2.5/5), İ2 tam kalır (6/6) => Kazanılan = 8.5 / 11 = 77/100 puan!
            var now = DateTimeOffset.UtcNow;
            session.Attempts.Add(new DiagnosticAttempt
            {
                AttemptId = "ATT-S2-THROTTLE",
                SessionId = session.SessionId,
                DeviceId = "DEV-COOL",
                DeviceIdentitySnapshot = session.Devices.First().Identity,
                TestCode = "S2",
                TestName = "Isıl Kısıtlama",
                StartedAtUtc = now,
                EndedAtUtc = now,
                ExecutionState = AttemptExecutionState.Completed,
                Outcome = FindingOutcome.Warning,
                MeasuredValueSummary = "Yük altında ısıl kısıtlama algılandı."
            });

            session.Attempts.Add(new DiagnosticAttempt
            {
                AttemptId = "ATT-I2-THROTTLE",
                SessionId = session.SessionId,
                DeviceId = "DEV-CPU",
                DeviceIdentitySnapshot = session.Devices.First().Identity,
                TestCode = "İ2",
                TestName = "İşlemci Yükü",
                StartedAtUtc = now.AddSeconds(5),
                EndedAtUtc = now.AddSeconds(10),
                ExecutionState = AttemptExecutionState.Completed,
                Outcome = FindingOutcome.Warning,
                MeasuredValueSummary = "Yüksek sıcaklık nedeniyle hız düşümü görüldü."
            });

            var (screenDraft, screenPreview) = coord.BuildCurrentOverallDecisionPreview();
            Assert.Equal(8.5, screenDraft.TotalEarnedWeight);
            Assert.Equal(11.0, screenDraft.TotalEvaluatedWeight);
            Assert.Equal(77, screenDraft.OverallScoreOutOf100);

            var published = await coord.PublishVersionedGeneralReportAndRedactedDataAsync();

            Assert.True(File.Exists(published.ExportedGeneralPdfPath));
            Assert.True(File.Exists(published.ExportedRedactedDataJsonPath));
            Assert.Equal(screenDraft.OverallScoreOutOf100, published.OverallScoreOutOf100);
            Assert.Contains("77 / 100", screenPreview);

            var sharedJsonRaw = await File.ReadAllTextAsync(published.ExportedRedactedDataJsonPath!);
            Assert.DoesNotContain("SN-SECRET-DISK-777", sharedJsonRaw);
            Assert.DoesNotContain("OZEL_KISISEL_NOT_GIZLI", sharedJsonRaw);
            Assert.DoesNotContain("ev_fotom.jpg", sharedJsonRaw);

            using var doc = JsonDocument.Parse(sharedJsonRaw);
            var jsonScore = doc.RootElement.GetProperty("generalReports")[0].GetProperty("overallScoreOutOf100").GetInt32();
            Assert.Equal(77, jsonScore);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SessionComparison_DetectsReplacedHardware_AndDoesNotCarryOldResultToNewComponent()
    {
        // E05: "Değişmiş parçaya eski sonucu taşıma. Eski belgeyi sabit tut."
        var before = CreateLaptopSessionWith100ApplicableWeight("SES-BEFORE");
        AddCompletedAttempt(before, "D1", "DEV-DISK", FindingOutcome.Issue); // Eski bozuk disk

        var after = CreateLaptopSessionWith100ApplicableWeight("SES-AFTER");
        // Disk yeni bir SSD ile değiştirildi (farklı FingerprintKey) ve henüz test edilmedi!
        var replacedDisk = after.Devices.Single(d => d.Category == HardwareCategory.Storage);
        after.Devices.Remove(replacedDisk);
        after.Devices.Add(new HardwareDevice
        {
            DeviceId = "DEV-DISK-NEW",
            Category = HardwareCategory.Storage,
            Manufacturer = "YeniSSD",
            Model = "1TB NVMe",
            DataSource = DataSourceKind.WmiCim,
            Identity = new PersistentHardwareIdentity
            {
                FingerprintKey = "DISK|BRAND_NEW_SSD_999",
                SignatureGroupKey = "DISK|1TB",
                Confidence = IdentityConfidence.Definite
            }
        });

        var cmp = SessionComparisonAndRedactionRule.CompareBeforeAndAfterSessions(before, after);
        var storageDelta = cmp.GroupDeltas.Single(g => g.GroupCode == "STORAGE");

        Assert.True(storageDelta.HardwareChangedBetweenSessions);
        Assert.Null(storageDelta.AfterEarnedRatioPercent); // Eski diskin 0 puanı yeni diske taşınmadı!
        Assert.NotEmpty(cmp.ChangedHardwareWarnings);
    }

    [Fact]
    public void RemovedDiskCannotScoreForReplacementOrEmptySlot()
    {
        var session = CreateLaptopSessionWith100ApplicableWeight("REPLACE");
        AddCompletedAttempt(session, "D1", "DEV-DISK", FindingOutcome.Pass);
        session.Devices.RemoveAll(d => d.Category == HardwareCategory.Storage);
        Assert.Null(OverallDecisionRule.BuildGeneralDecisionReport(session, 1).OverallScoreOutOf100);
        session.Devices.Add(MakeDev("NEW", HardwareCategory.Storage, "NEW-DISK"));
        Assert.Null(OverallDecisionRule.BuildGeneralDecisionReport(session, 2).OverallScoreOutOf100);
        AddCompletedAttempt(session, "D1", "NEW", FindingOutcome.Warning);
        Assert.Equal(50, OverallDecisionRule.BuildGeneralDecisionReport(session, 3).OverallScoreOutOf100);
    }

    [Fact]
    public void PrivatePointNoteIsNotSharedOrDeletedFromOriginal()
    {
        var session = CreateLaptopSessionWith100ApplicableWeight("NOTE");
        AddCompletedAttempt(session, "E1", "DEV-DISP", FindingOutcome.ObservationNoted);
        var point = new DisplayPointObservationFinding
        {
            FindingId = "F1", NormalizedX = .5, NormalizedY = .5,
            ReferencePixelX = 40, ReferencePixelY = 80, UserNote = "personal",
            ObservedColors = [DisplayTestColor.Red]
        };
        session.Attempts.Single().DisplayPointFindings.Add(point);
        var report = OverallDecisionRule.BuildGeneralDecisionReport(session, 1);
        var copy = SessionComparisonAndRedactionRule.CreateRedactedShareableCopy(session, report);
        var shared = copy.Attempts.Single().DisplayPointFindings.Single();
        Assert.Null(shared.UserNote);
        Assert.Equal(point.ObservedColors, shared.ObservedColors);
        Assert.Equal("personal", point.UserNote);
    }

    [Fact]
    public void UnrelatedDeviationDoesNotReceiveThermalCredit()
    {
        var session = CreateLaptopSessionWith100ApplicableWeight("HEAT");
        AddCompletedAttempt(session, "S2", "DEV-COOL", FindingOutcome.Warning);
        AddCompletedAttempt(session, "İ2", "DEV-CPU", FindingOutcome.Warning);
        session.Attempts.Last().MeasuredValueSummary = "Hesapta sapma";
        Assert.Equal(50, OverallDecisionRule.BuildGeneralDecisionReport(session, 1).OverallScoreOutOf100);
    }

    [Fact]
    public void MissingPowerInventoryIsNotProofOfAnAcOnlyComputer()
    {
        var session = CreateLaptopSessionWith100ApplicableWeight("UNKNOWN");
        session.Devices.RemoveAll(d => d.Category == HardwareCategory.PowerAndBattery);
        var report = OverallDecisionRule.BuildGeneralDecisionReport(session, 1);
        Assert.Equal(100d, report.TotalApplicableWeight);
        Assert.Contains(report.MissingControls, m => m.ControlCode == "B1");
    }

    [Fact]
    public void PartialKeyboardUsesActualSampleFractionAndRemainsInChecklist()
    {
        var session = CreateLaptopSessionWith100ApplicableWeight("PARTIAL");
        AddCompletedAttempt(session, "K1", "DEV-KB", FindingOutcome.Pass);
        var attempt = session.Attempts.Single();
        for (int i = 0; i < 10; i++)
            attempt.TimeSeriesSamples.Add(new TimeSeriesSample(attempt.StartedAtUtc,
                $"Key {i}", i == 0 ? 1d : null, "durum", DataSourceKind.UserObservation));
        var report = OverallDecisionRule.BuildGeneralDecisionReport(session, 1);
        Assert.Equal(0.3, report.TotalEvaluatedWeight);
        Assert.Contains(report.MissingControls, m => m.ControlCode == "K1");
        attempt.TimeSeriesSamples.RemoveAt(0);
        Assert.Null(OverallDecisionRule.BuildGeneralDecisionReport(session, 2).OverallScoreOutOf100);
    }

    [Fact]
    public void SkippedScreenDoesNotInflateCoverage()
    {
        var session = CreateLaptopSessionWith100ApplicableWeight("SCREEN");
        AddCompletedAttempt(session, "E1", "DEV-DISP", FindingOutcome.Pass);
        session.Attempts.Single().SkippedColors.AddRange(Enum.GetValues<DisplayTestColor>());
        var report = OverallDecisionRule.BuildGeneralDecisionReport(session, 1);
        Assert.Null(report.OverallScoreOutOf100);
        Assert.Equal(0d, report.TotalEvaluatedWeight);
        Assert.Contains(report.MissingControls, m => m.ControlCode == "E1");
    }

    [Fact]
    public void PreviewContainsEveryMissingControlAndAllTimelineEntries()
    {
        var session = CreateLaptopSessionWith100ApplicableWeight("FULL");
        for (int i = 0; i < 12; i++) AddCompletedAttempt(session, "D1", "DEV-DISK", FindingOutcome.Pass);
        var report = OverallDecisionRule.BuildGeneralDecisionReport(session, 1);
        var text = new QuestPdfComponentReportGenerator().BuildOverallGeneralReportPreviewText(session, report);
        Assert.True(report.MissingControls.Count > 10);
        Assert.Equal(12, report.TimelineEvents.Count);
        Assert.All(report.MissingControls, m => Assert.Contains(m.HowToCompleteStepTurkish, text));
        Assert.All(report.TimelineEvents, ev => Assert.Contains(ev.EventTitleTurkish, text));
    }

    private static InspectionSession CreateLaptopSessionWith100ApplicableWeight(string sessionId)
    {
        var session = new InspectionSession
        {
            SessionId = sessionId,
            ComputerFingerprint = "PC-E-100",
            ComputerManufacturer = "TestMarka",
            ComputerModel = "ModelE",
            CreatedAtUtc = DateTimeOffset.UtcNow
        };

        session.Devices.AddRange(new[]
        {
            MakeDev("DEV-MB", HardwareCategory.Motherboard, "MB-1"),
            MakeDev("DEV-CPU", HardwareCategory.Processor, "CPU-1"),
            MakeDev("DEV-GPU", HardwareCategory.Graphics, "GPU-1"),
            MakeDev("DEV-RAM", HardwareCategory.Memory, "RAM-1"),
            MakeDev("DEV-DISK", HardwareCategory.Storage, "DISK-1", serial: "SN-SECRET-DISK-777"),
            MakeDev("DEV-DISP", HardwareCategory.Display, "DISP-1"),
            MakeDev("DEV-BAT", HardwareCategory.PowerAndBattery, "BAT-1"),
            MakeDev("DEV-COOL", HardwareCategory.Cooling, "COOL-1"),
            MakeDev("DEV-KB", HardwareCategory.Peripheral, "KB-1")
        });

        return session;
    }

    private static void AddCompletedAttempt(
        InspectionSession session,
        string code,
        string deviceId,
        FindingOutcome outcome,
        string? missingReason = null)
    {
        var dev = session.Devices.First(d => d.DeviceId == deviceId);
        session.Attempts.Add(new DiagnosticAttempt
        {
            AttemptId = $"ATT-{code}-{Guid.NewGuid():N}"[..14],
            SessionId = session.SessionId,
            DeviceId = deviceId,
            DeviceIdentitySnapshot = dev.Identity,
            TestCode = code,
            TestName = $"Test {code}",
            StartedAtUtc = DateTimeOffset.UtcNow,
            EndedAtUtc = DateTimeOffset.UtcNow,
            ExecutionState = AttemptExecutionState.Completed,
            Outcome = outcome,
            MeasuredValueSummary = $"{code} sonucu: {outcome}",
            MissingDataReason = missingReason
        });
    }

    private static HardwareDevice MakeDev(string id, HardwareCategory cat, string fp, string? serial = null) => new()
    {
        DeviceId = id,
        Category = cat,
        Manufacturer = "Test",
        Model = id,
        DataSource = DataSourceKind.WmiCim,
        Identity = new PersistentHardwareIdentity
        {
            FingerprintKey = fp,
            SignatureGroupKey = fp,
            Confidence = IdentityConfidence.Definite,
            SerialNumber = serial
        }
    };

    private sealed class PhaseEFakeProbe : IHardwareInventoryProbe
    {
        public async IAsyncEnumerable<HardwareBatchUpdate> ScanInventoryStreamAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new HardwareBatchUpdate(new ComputerSystemHeader("PC-E", "Test", "Laptop", null), null, null);
            var template = CreateLaptopSessionWith100ApplicableWeight("TMP");
            foreach (var d in template.Devices)
            {
                await Task.Yield();
                yield return new HardwareBatchUpdate(null, d, null);
            }
        }

        public Task<IReadOnlyList<DisplayDescriptor>> GetActiveDisplaysAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DisplayDescriptor>>(Array.Empty<DisplayDescriptor>());

        public Task<SystemDeviceHealthSnapshot> ProbeSystemDeviceAndErrorHistoryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SystemDeviceHealthSnapshot(0, Array.Empty<string>(), 0, null, null, "", null));

        public Task<IReadOnlyList<DiskReadOnlyHealthRecord>> ProbeReadOnlyDiskHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DiskReadOnlyHealthRecord>>(Array.Empty<DiskReadOnlyHealthRecord>());

        public Task<BatteryHealthSnapshot> ProbeBatteryCapacityRatioAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BatteryHealthSnapshot(true, 80, true, 50000, 45000, 90, "", null));

        public Task<SynchronizedTelemetrySample> ProbeSynchronizedTelemetryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SynchronizedTelemetrySample(DateTimeOffset.UtcNow, 25, 55, 3400, null, null, null, null, false, null));

        public Task<IReadOnlyList<string>> DiscoverAudioAndCameraEndpointsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<IReadOnlyList<PortCheckEntry>> DiscoverPortsAndConnectionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PortCheckEntry>>(Array.Empty<PortCheckEntry>());
    }
}
