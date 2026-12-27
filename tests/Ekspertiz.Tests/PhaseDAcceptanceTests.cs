using Ekspertiz.Application.Interfaces;
using Ekspertiz.Application.Services;
using Ekspertiz.Diagnostics.Deep;
using Ekspertiz.Diagnostics.Display;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Infrastructure.Persistence;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class PhaseDAcceptanceTests
{
    [Fact]
    public async Task SensorLoss_CriticalDiskWarning_AndUserCancellation_EachStopsRiskyOperationImmediately()
    {
        // Faz D Kabul Kriteri 1:
        // "Sensör kesintisi, kritik disk uyarısı ve iptal ayrı ayrı canlandırıldığında riskli işlem duruyor."
        var tempDir = Path.Combine(Path.GetTempPath(), $"EkspertizPhaseD_Safety_{Guid.NewGuid():N}");
        try
        {
            var repo = new JsonFileSessionRepository(tempDir);
            var coord = new InspectionCoordinator(new DeepFakeProbe(), repo, new DisplayColorTestEngine());
            coord.RegisterDeepDiagnosticsExecutor(new DeepDiagnosticsEngine());
            await coord.StartOrResumeStartupScanAsync(forceNewSession: true);

            // 1) Sensör kesintisi simülasyonu: Başlangıçta sıcaklık var (55°C), ardından sensör null dönmeye başlıyor -> D01 yükü kesmeli!
            var callCount = 0;
            var sensorLossAttempts = await coord.RunDeepComputeAndThermalGroupD02Async(
                durationSeconds: 10,
                userExplicitlyConsented: true,
                customPolicy: new LoadSafetyPolicy(MaxConsecutiveMissingSensorPolls: 2),
                customTelemetryOverrideForTesting: _ =>
                {
                    var idx = Interlocked.Increment(ref callCount);
                    var temp = idx == 1 ? (double?)55.0 : null; // 2. okumadan itibaren sensör kayboldu!
                    return Task.FromResult(new SynchronizedTelemetrySample(DateTimeOffset.UtcNow, 80, temp, 3500, null, null, null, null, false, "Fan eksik"));
                });

            var i2SensorLoss = sensorLossAttempts.Single(a => a.TestCode == "İ2");
            Assert.Equal(AttemptExecutionState.StoppedBySafetyGuard, i2SensorLoss.ExecutionState);

            // Kabul Kriteri 2a: Fan verisi eksikse "Ölçülemedi" yazıyor (arıza sayılmıyor!)
            var s1MissingFan = sensorLossAttempts.Single(a => a.TestCode == "S1");
            Assert.Equal(FindingOutcome.Unmeasurable, s1MissingFan.Outcome);
            Assert.Contains("Ölçülemedi", s1MissingFan.MeasuredValueSummary);

            // 2) Kritik disk uyarısı simülasyonu -> D03 geniş disk yükü engellenmeli!
            var blockedDiskAttempt = await coord.RunExtendedDiskD2OrD3Async(
                targetDisk: null,
                includeWriteD3: false,
                separateWriteConsentGranted: false,
                forceCriticalDiskWarningForTesting: true);

            Assert.Equal(AttemptExecutionState.StoppedBySafetyGuard, blockedDiskAttempt.ExecutionState);

            // 3) Kullanıcı iptali simülasyonu -> Yük anında Cancelled ile durmalı!
            using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
            var cancelledAttempts = await coord.RunDeepComputeAndThermalGroupD02Async(
                durationSeconds: 15,
                userExplicitlyConsented: true,
                customPolicy: new LoadSafetyPolicy(),
                cancellationToken: cancelCts.Token);

            Assert.Equal(AttemptExecutionState.Cancelled, cancelledAttempts.First(a => a.TestCode == "İ2").ExecutionState);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PermissionDenial_MissingCable_AndThreeDistanceMouseDpiTrials_FollowPhaseDRules()
    {
        // Faz D Kabul Kriteri 2b & D05:
        // - "İzin reddi veya eksik kablo bir arıza olarak raporlanmıyor."
        // - "Fare için hareketten bildirim hızını (Hz), üç mesafe denemesinden DPI değerini tahmin et. Sapmayı göster."
        var tempDir = Path.Combine(Path.GetTempPath(), $"EkspertizPhaseD_Rules_{Guid.NewGuid():N}");
        try
        {
            var repo = new JsonFileSessionRepository(tempDir);
            var coord = new InspectionCoordinator(new DeepFakeProbe(), repo, new DisplayColorTestEngine());
            coord.RegisterDeepDiagnosticsExecutor(new DeepDiagnosticsEngine());
            await coord.StartOrResumeStartupScanAsync(forceNewSession: true);

            // 1) D06 İzin Reddi: Hoparlör, mikrofon ve kamera izni reddedildi -> Issue (Sorun) DEĞİL, Unmeasurable olmalı!
            var mediaAttempts = await coord.RecordAudioAndCameraM1M2Async(new AudioCameraCheckInput(
                SpeakerPermissionGranted: false,
                SpeakerAudibleAndClean: null,
                MicrophonePermissionGranted: false,
                MicrophonePeakLevelPercent: null,
                CameraPermissionGranted: false,
                CameraPreviewClearConfirmed: null,
                BiometricOwnerDeclaration: "Cihaz Sahibi Çalıştığını Beyan Etti",
                DetectedAudioCameraEndpoints: new[] { "Hoparlör", "Kamera" }));

            Assert.All(mediaAttempts, a => Assert.Equal(FindingOutcome.Unmeasurable, a.Outcome));

            // Kamera denendikten sonra hızlı testte yalnızca hoparlör denenirse kamera sonucu ezilmez.
            await coord.RecordAudioAndCameraM1M2Async(new AudioCameraCheckInput(false, null, false, null, true, true, "Denenmedi", []));
            await coord.RecordAudioAndCameraM1M2Async(new AudioCameraCheckInput(true, false, false, null, false, null, "Denenmedi", [], "sol hoparlör"));
            var saved = coord.CurrentSession!.Attempts;
            Assert.Equal(FindingOutcome.Pass, saved.Last(a => a.TestCode == "M2").Outcome);
            Assert.Equal(FindingOutcome.Issue, saved.Last(a => a.TestCode == "M1").Outcome);
            // Ardından yalnızca mikrofon ölçülürse hoparlör sonucu korunur.
            await coord.RecordAudioAndCameraM1M2Async(new AudioCameraCheckInput(false, null, true, 9, false, null, "Denenmedi", []));
            Assert.Equal((false, "sol hoparlör"), Ekspertiz.Domain.Rules.ExpectedResultRule.SpeakerAnswer(saved.Last(a => a.TestCode == "M1")));
            Assert.Equal(9, Ekspertiz.Domain.Rules.ExpectedResultRule.MicrophonePeak(saved.Last(a => a.TestCode == "M1")));
            var quick = await coord.FinalizeOrOpenQuickSummaryAsync(isPartialAt300s: false);
            Assert.Contains(quick.PriorityRisks, r => r.StartsWith("Hoparlör"));

            // 2) D07 Eksik Kablo: HDMI kablosu olmadığı için MissingCableOrAccessory seçildi, USB doğrulandı -> Arıza sayılmamalı (Pass)!
            var portAttempt = await coord.RecordPortsAndConnectivityP1Async(new[]
            {
                new PortCheckEntry("P-USB1", "USB", "USB 3.0 Sol", PortVerificationStatus.VerifiedWorking, 0, null),
                new PortCheckEntry("P-HDMI", "HDMI", "HDMI Çıkışı", PortVerificationStatus.MissingCableOrAccessory, 0, "Kablo yok")
            });
            Assert.Equal(FindingOutcome.Pass, portAttempt.Outcome);

            // 3) D05 Fare 125 Hz (8 ms aralık) ve 3 adet 5 cm (~1.9685 inç) kaydırmada ~1575 px (~800 DPI) tahmini + sapma hesabı
            var analysis = DeepDiagnosticsEngine.AnalyzeMousePollingAndDpi(
                moveIntervalsMilliseconds: new[] { 8.0, 8.1, 7.9, 8.0, 8.0, 8.2, 7.8, 8.0 },
                threeTrials: new[]
                {
                    new MouseDistanceTrial(1, 5.0, 1575), // ~800 DPI
                    new MouseDistanceTrial(2, 5.0, 1614), // ~820 DPI
                    new MouseDistanceTrial(3, 5.0, 1535)  // ~780 DPI
                },
                leftVerified: true,
                rightVerified: true,
                wheelVerified: true);

            Assert.InRange(analysis.EstimatedPollingRateHz, 120, 130);
            Assert.InRange(analysis.AverageEstimatedDpi, 790, 810);
            Assert.True(analysis.MaxDeviationPercentAcrossThreeTrials < 5.0);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SingleDeviceCheckOnlyRecordsChosenDevice()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"EkspertizDevice_{Guid.NewGuid():N}");
        try
        {
            var coordinator = new InspectionCoordinator(new DeepFakeProbe(), new JsonFileSessionRepository(dir),
                new DisplayColorTestEngine());
            await coordinator.StartOrResumeStartupScanAsync(true);
            var session = coordinator.CurrentSession!;
            var cpu = session.Devices.First(d => d.Category == HardwareCategory.Processor);
            var attempt = await coordinator.RunDeviceCheckAsync(cpu);
            Assert.Single(session.Attempts);
            Assert.Equal(cpu.DeviceId, attempt.DeviceId);
            Assert.Equal("İ1", attempt.TestCode);
            cpu.ConnectionStatus = DeviceConnectionStatus.Disconnected;
            await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.RunDeviceCheckAsync(cpu));
            Assert.False(coordinator.IsHeavyLoadCurrentlyRunning);
            Assert.Single(session.Attempts);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void PermissionWithoutEvidenceCannotProducePassingMediaResults()
    {
        var device = new HardwareDevice
        {
            DeviceId = "audio", Category = HardwareCategory.Peripheral,
            Manufacturer = "Test", Model = "Audio", DataSource = DataSourceKind.WmiCim,
            Identity = new PersistentHardwareIdentity
            {
                FingerprintKey = "audio", SignatureGroupKey = "audio", Confidence = IdentityConfidence.Definite
            }
        };
        var input = new AudioCameraCheckInput(true, null, true, null, true, null, "Denenmedi", []);
        var engine = new DeepDiagnosticsEngine();
        var missing = engine.EvaluateAudioAndCameraM1M2("session", device, input, DateTimeOffset.UtcNow);
        Assert.All(missing, a => Assert.Equal(FindingOutcome.Unmeasurable, a.Outcome));
        var mic = engine.EvaluateAudioAndCameraM1M2("session", device,
            input with { MicrophonePeakLevelPercent = 42 }, DateTimeOffset.UtcNow);
        Assert.Contains("42", mic[0].MeasuredValueSummary);
        Assert.DoesNotContain("Ses net", mic[0].MeasuredValueSummary);
    }

    private sealed class DeepFakeProbe : IHardwareInventoryProbe
    {
        public async IAsyncEnumerable<HardwareBatchUpdate> ScanInventoryStreamAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new HardwareBatchUpdate(new ComputerSystemHeader("PC-D-TEST", "Test", "Sistem", null), null, null);
            foreach (var cat in new[] { HardwareCategory.Motherboard, HardwareCategory.Processor, HardwareCategory.Graphics, HardwareCategory.Memory, HardwareCategory.Storage, HardwareCategory.Cooling, HardwareCategory.Peripheral })
            {
                await Task.Yield();
                yield return new HardwareBatchUpdate(null, new HardwareDevice
                {
                    DeviceId = $"DEV-{cat}",
                    Category = cat,
                    Manufacturer = "Test",
                    Model = $"{cat} Model",
                    DataSource = DataSourceKind.WmiCim,
                    Identity = new PersistentHardwareIdentity
                    {
                        FingerprintKey = $"FP-{cat}",
                        SignatureGroupKey = $"SG-{cat}",
                        Confidence = IdentityConfidence.Definite
                    }
                }, null);
            }
        }

        public Task<IReadOnlyList<DisplayDescriptor>> GetActiveDisplaysAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DisplayDescriptor>>(Array.Empty<DisplayDescriptor>());

        public Task<SystemDeviceHealthSnapshot> ProbeSystemDeviceAndErrorHistoryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SystemDeviceHealthSnapshot(0, Array.Empty<string>(), 0, null, null, "", null));

        public Task<IReadOnlyList<DiskReadOnlyHealthRecord>> ProbeReadOnlyDiskHealthAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DiskReadOnlyHealthRecord>>(Array.Empty<DiskReadOnlyHealthRecord>());

        public Task<BatteryHealthSnapshot> ProbeBatteryCapacityRatioAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new BatteryHealthSnapshot(false, null, true, null, null, null, "", null));

        public Task<SynchronizedTelemetrySample> ProbeSynchronizedTelemetryAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SynchronizedTelemetrySample(DateTimeOffset.UtcNow, 35, 58.0, 3600, 20, 52.0, 1024, null, false, "Fan yok"));

        public Task<IReadOnlyList<string>> DiscoverAudioAndCameraEndpointsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "Ses", "Kamera" });

        public Task<IReadOnlyList<PortCheckEntry>> DiscoverPortsAndConnectionsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<PortCheckEntry>>(Array.Empty<PortCheckEntry>());
    }
}
