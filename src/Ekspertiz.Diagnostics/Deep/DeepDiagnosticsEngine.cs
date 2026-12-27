using System.Diagnostics;
using System.Security.Cryptography;
using Ekspertiz.Application.Interfaces;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;

namespace Ekspertiz.Diagnostics.Deep;

/// <summary>
/// Faz D (D01 - D07) Derin Donanım Değerlendirme ve Güvenli Yük Motoru.
/// Kurallar:
/// - D01: Ön koşul veya canlı sıcaklık sensörü yoksa ağır yük başlatılmaz; sensör kaybı, kritik disk uyarısı veya iptalde yük derhal kesilir ve otomatik sürdürülmez.
/// - D02: İşlemci (İ2), bellek kopyalama, video belleği kullanımı (G3), Fan tepkisi (S1 — eksikse "Ölçülemedi", 0/arıza sayılmaz!) ve Isıl kısıtlama (S2) ayrı ayrı değerlendirilir.
/// - D03: Geniş bellek (R2), salt okunur disk okuma (D2) ve ayrı izinli geçici blok yazma (D3); kritik disk uyarısında ek yük engellenir.
/// - D04: Güç/adaptör (A2), pil kullanımı (B2) ve kasa/menteşe/tamir izi (F1) ayrılır; emin olunmayan yanıt açık tutulur.
/// - D05: Fare hareketinden Hz, 3 mesafe denemesinden DPI ve % sapma hesaplanır.
/// - D06: Ham ses ve kamera görüntüsü saklanmaz; izin reddi arıza sayılmaz; biyometrik kontrolde yalnız cihaz sahibinin beyanı alınır.
/// - D07: Portlar tek tek kaydedilir; eksik kablo/aksesuar arıza sayılmaz.
/// </summary>
public sealed class DeepDiagnosticsEngine : IDeepDiagnosticsExecutor
{
    public const string PhaseDRuleVersion = "D-0.3";

    /// <summary>
    /// D01 + D02 — Kontrollü İşlemci/Grafik Yükü ve Eşzamanlı Telemetri Değerlendirmesi (İ2, G2, G3, S1, S2).
    /// </summary>
    public async Task<IReadOnlyList<DiagnosticAttempt>> RunControlledComputeAndThermalLoadAsync(
        string sessionId,
        HardwareDevice cpuDevice,
        HardwareDevice? gpuDevice,
        HardwareDevice? coolingDevice,
        int durationSeconds,
        bool userConsented,
        bool anotherLoadRunning,
        LoadSafetyPolicy safetyPolicy,
        Func<CancellationToken, Task<SynchronizedTelemetrySample>> telemetryReader,
        Func<CancellationToken, Task<bool>> criticalDiskAlertChecker,
        IProgress<SynchronizedTelemetrySample>? liveTelemetryProgress = null,
        CancellationToken cancellationToken = default)
    {
        var startedAt = DateTimeOffset.UtcNow;

        // 1. Başlangıç (Pre-Flight) Güvenlik Denetimi (D01)
        // Sensörler ilk açılışta, bilgisayar meşgulken yavaş yanıt verebilir. Yük henüz başlamadığı için beklemek güvenlidir.
        SynchronizedTelemetrySample initialSample;
        try { initialSample = await telemetryReader(cancellationToken).WaitAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false); }
        catch (TimeoutException) { throw new TimeoutException("Sıcaklık bilgisi 30 saniyede okunamadı. Diğer programları kapatıp yeniden deneyin."); }
        var preFlight = LoadSafetyGuardRule.EvaluatePreFlightForThermalLoad(
            userExplicitlyConsented: userConsented,
            anotherLoadCurrentlyRunning: anotherLoadRunning,
            canReadThermalSensor: initialSample.CpuTemperatureCelsius is > 0 and < 120,
            currentTemperatureCelsius: initialSample.CpuTemperatureCelsius,
            maxAllowedTemperatureCelsius: LoadSafetyGuardRule.CpuLimitFor(initialSample, safetyPolicy));

        if (preFlight.IsAllowedToStart)
        {
            var initialGuard = LoadSafetyGuardRule.EvaluateLiveTelemetryTick(initialSample, 0,
                await criticalDiskAlertChecker(cancellationToken).WaitAsync(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false), cancellationToken.IsCancellationRequested, safetyPolicy);
            if (initialGuard.MustStopImmediately)
                preFlight = new(false, initialGuard.StopReason, initialGuard.StopMessageTurkish ?? "Ön kontrol başarısız.");
        }
        if (!preFlight.IsAllowedToStart)
        {
            var blockedAttempt = new DiagnosticAttempt
            {
                AttemptId = NewId("I2"),
                SessionId = sessionId,
                DeviceId = cpuDevice.DeviceId,
                DeviceIdentitySnapshot = cpuDevice.Identity,
                TestCode = "İ2",
                TestName = "Kontrollü İşlemci ve Isıl Kararlılık Yükü",
                RuleVersion = PhaseDRuleVersion,
                StartedAtUtc = startedAt,
                EndedAtUtc = DateTimeOffset.UtcNow,
                ExecutionState = AttemptExecutionState.StoppedBySafetyGuard,
                Outcome = FindingOutcome.Unmeasurable,
                Source = DataSourceKind.WindowsSystemApi,
                ConditionsSummary = $"Güvenlik Bekçisi (D01): Yük başlatılmadı ({preFlight.BlockReason})",
                MeasuredValueSummary = preFlight.MessageTurkish,
                InterruptionReason = preFlight.MessageTurkish,
                SafetyStop = preFlight.BlockReason,
                MissingDataReason = initialSample.MissingSensorNote
            };

            var results = new List<DiagnosticAttempt> { blockedAttempt };

            // Fan verisi eksikse soğutma parçasında da "Ölçülemedi" kaydını açıkça oluştur (0 veya arıza sayma!)
            if (coolingDevice is not null)
            {
                results.Add(BuildFanAttemptS1(sessionId, coolingDevice, new[] { initialSample }, startedAt, AttemptExecutionState.Completed, null));
            }

            return results;
        }

        // 2. Kontrollü Yük + Canlı Güvenlik İzleme Döngüsü
        var safeDurationSec = Math.Clamp(durationSeconds, 4, 60);
        var collectedSamples = new List<SynchronizedTelemetrySample> { initialSample };
        liveTelemetryProgress?.Report(initialSample);

        using var loadCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var workerCount = PerformanceSuite.Workers;
        var stopReason = SafetyStopReason.None;
        string? stopMessage = null;
        var sw = Stopwatch.StartNew();
        var series = new List<BenchmarkSeries>();
        var finished = new BenchmarkSeries?[3];
        int mathErrors = 0;
        loadCts.CancelAfter(TimeSpan.FromSeconds(safeDurationSec));
        var token = loadCts.Token;
        var job = Task.Factory.StartNew(() => PerformanceSuite.Run(safeDurationSec, token, finished),
            token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        try
        {
            while (!job.IsCompleted)
            {
                if (await Task.WhenAny(job, Task.Delay(400, token)).ConfigureAwait(false) == job) break;
                token.ThrowIfCancellationRequested();
                var sample = await telemetryReader(cancellationToken).WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                collectedSamples.Add(sample);
                liveTelemetryProgress?.Report(sample);
                bool lost = sample.CpuTemperatureCelsius is not (> 0 and < 120);
                var guard = LoadSafetyGuardRule.EvaluateLiveTelemetryTick(sample,
                    lost ? safetyPolicy.MaxConsecutiveMissingSensorPolls : 0, false, false, safetyPolicy);
                if (guard.MustStopImmediately)
                {
                    stopReason = guard.StopReason;
                    stopMessage = guard.StopMessageTurkish;
                    break;
                }
                if (LoadSafetyGuardRule.IsApproximateSensorFrozen(collectedSamples, sw.Elapsed))
                {
                    stopReason = SafetyStopReason.SensorStreamLostDuringLoad;
                    stopMessage = "Yaklaşık sıcaklık değeri yük altında hiç değişmedi. Sensör işlemciyi izlemediği için ölçüm durdu.";
                    break;
                }
                if (!job.IsCompleted && await criticalDiskAlertChecker(cancellationToken).WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false))
                {
                    stopReason = SafetyStopReason.CriticalDiskHealthWarning;
                    stopMessage = "Kritik disk uyarısı nedeniyle ölçüm durdu.";
                    break;
                }
            }
            if (stopReason == SafetyStopReason.None)
                (series, mathErrors) = await job.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            stopReason = cancellationToken.IsCancellationRequested ? SafetyStopReason.UserCancelled : SafetyStopReason.SensorStreamLostDuringLoad;
            stopMessage = cancellationToken.IsCancellationRequested ? "Kullanıcı durdurdu." : "Süre sınırında ölçüm tamamlanamadı.";
        }
        catch (TimeoutException)
        {
            stopReason = SafetyStopReason.SensorStreamLostDuringLoad;
            stopMessage = "Güvenlik izlemesinin yanıt süresi aşıldı.";
        }
        finally
        {
            loadCts.Cancel();
            try { await job.ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            sw.Stop();
        }
        if (cancellationToken.IsCancellationRequested)
        {
            stopReason = SafetyStopReason.UserCancelled;
            stopMessage = "Kullanıcı durdurdu.";
        }

        var endedAt = DateTimeOffset.UtcNow;
        var execState = stopReason switch
        {
            SafetyStopReason.None => AttemptExecutionState.Completed,
            SafetyStopReason.UserCancelled => AttemptExecutionState.Cancelled,
            _ => AttemptExecutionState.StoppedBySafetyGuard
        };

        var outputAttempts = new List<DiagnosticAttempt>();

        // İ2 — İşlemci Yük Altında Doğruluk
        var maxCpuTemp = collectedSamples.Where(s => s.CpuTemperatureCelsius.HasValue).Select(s => s.CpuTemperatureCelsius!.Value).DefaultIfEmpty().Max();
        var i2Outcome = execState != AttemptExecutionState.Completed
            ? FindingOutcome.Unmeasurable
            : (mathErrors > 0 ? FindingOutcome.Issue : series.Count == 3 ? FindingOutcome.Pass : FindingOutcome.Unmeasurable);

        var attI2 = new DiagnosticAttempt
        {
            AttemptId = NewId("I2"),
            SessionId = sessionId,
            DeviceId = cpuDevice.DeviceId,
            DeviceIdentitySnapshot = cpuDevice.Identity,
            TestCode = "İ2",
            TestName = "Kontrollü İşlemci Yükü ve Aritmetik Kararlılık",
            RuleVersion = PhaseDRuleVersion,
            StartedAtUtc = startedAt,
            EndedAtUtc = endedAt,
            ExecutionState = execState,
            Outcome = i2Outcome,
            Source = DataSourceKind.WindowsSystemApi,
            MeasurementUnit = "°C / hata",
            ConditionsSummary = $"FFT-4096 • 32 MiB | .NET {Environment.Version} | {sw.Elapsed.TotalSeconds:0.0} sn | İş parçacığı: {workerCount} | Azami CPU Sıcaklığı: {maxCpuTemp:0.0} °C{(collectedSamples.Any(s => s.CpuTemperatureIsApproximate) ? " | " + ExpectedResultRule.ApproximateTemperatureNote : "")}",
            MeasuredValueSummary = execState != AttemptExecutionState.Completed
                ? $"Güvenli duruş devreye girdi: {stopMessage}"
                : (mathErrors == 0
                    ? $"Yük altında hesap hatası görülmedi (Azami Sıcaklık: {maxCpuTemp:0.0} °C)."
                    : $"KRİTİK: Yük altında {mathErrors} hesap hatası saptandı!"),
            InterruptionReason = stopMessage,
            SafetyStop = stopReason == SafetyStopReason.None ? null : stopReason
        };
        // Isınma yüzünden kesilen testte o ana kadar biten ölçümler geçerlidir.
        if (stopReason == SafetyStopReason.ThermalLimitExceeded) attI2.Benchmarks.AddRange(finished.OfType<BenchmarkSeries>());
        if (execState == AttemptExecutionState.Completed && mathErrors == 0)
        {
            if (series.Count == 3)
            {
                attI2.Benchmarks.AddRange(series);
                attI2.MeasuredValueSummary += " " + string.Join(" / ", series.Select(x => x.Describe()));
            }
            else
            {
                attI2.MissingDataReason = "Yeterli sayıda geçerli örnek alınamadı.";
                attI2.MeasuredValueSummary = attI2.MissingDataReason;
            }
        }
        foreach (var s in collectedSamples)
        {
            attI2.TimeSeriesSamples.Add(new TimeSeriesSample(s.TimestampUtc, "CPU Sıcaklığı", s.CpuTemperatureCelsius, "°C", DataSourceKind.WindowsSystemApi, "Kontrollü Yük"));
        }
        outputAttempts.Add(attI2);

        // S2 — Isıl Kısıtlama (Thermal Throttling) Değerlendirmesi
        var throttleCount = collectedSamples.Count(s => s.ThermalThrottlingDetected);
        var s2Target = coolingDevice ?? cpuDevice;
        var attS2 = new DiagnosticAttempt
        {
            AttemptId = NewId("S2"),
            SessionId = sessionId,
            DeviceId = s2Target.DeviceId,
            DeviceIdentitySnapshot = s2Target.Identity,
            TestCode = "S2",
            TestName = "Isıl Kısıtlama (Thermal Throttling) Analizi",
            RuleVersion = PhaseDRuleVersion,
            StartedAtUtc = startedAt,
            EndedAtUtc = endedAt,
            ExecutionState = execState,
            Outcome = execState != AttemptExecutionState.Completed
                ? FindingOutcome.Unmeasurable
                : (throttleCount > 0 ? FindingOutcome.Warning : FindingOutcome.Pass),
            Source = DataSourceKind.WindowsSystemApi,
            MeasurementUnit = "olay (adet)",
            ConditionsSummary = $"Örnek Sayısı: {collectedSamples.Count} | Azami Sıcaklık: {maxCpuTemp:0.0} °C",
            MeasuredValueSummary = execState != AttemptExecutionState.Completed
                ? $"Yük kesildiği için ısıl kısıtlama tamamlanmadı: {stopMessage}"
                : (throttleCount > 0
                    ? $"Yük sırasında {throttleCount} örnekte ısıl kısıtlama (hız düşümü / yüksek sıcaklık) kaydedildi."
                    : "Yük süresince ısıl kısıtlama görülmedi."),
            InterruptionReason = stopMessage,
            SafetyStop = stopReason == SafetyStopReason.None ? null : stopReason
        };
        outputAttempts.Add(attS2);

        // S1 — Fan Tepkisi (Eksikse "Ölçülemedi" yazılır, arıza sayılmaz!)
        if (coolingDevice is not null)
        {
            outputAttempts.Add(BuildFanAttemptS1(sessionId, coolingDevice, collectedSamples, startedAt, execState, stopMessage));
        }

        // G3 — VRAM kullanımı yalnızca telemetri olarak kaydedilir.
        if (gpuDevice is not null)
        {
            var vramSamples = collectedSamples.Where(s => s.GpuVramUsedMegabytes.HasValue).Select(s => s.GpuVramUsedMegabytes!.Value).ToList();

            // No render workload here. Scheduler latency cannot establish GPU frame time.
            var attG3 = new DiagnosticAttempt
            {
                AttemptId = NewId("G3"),
                SessionId = sessionId,
                DeviceId = gpuDevice.DeviceId,
                DeviceIdentitySnapshot = gpuDevice.Identity,
                TestCode = "G3",
                TestName = "Video Belleği (VRAM) İzleme Kontrolü",
                RuleVersion = PhaseDRuleVersion,
                StartedAtUtc = startedAt,
                EndedAtUtc = endedAt,
                ExecutionState = execState,
                Outcome = FindingOutcome.Unmeasurable,
                Source = DataSourceKind.WindowsSystemApi,
                MeasurementUnit = "MB",
                ConditionsSummary = $"Kart: {gpuDevice.DisplayTitle}",
                MeasuredValueSummary = vramSamples.Count > 0
                    ? $"Aktif VRAM kullanımı okundu (Ortalama: {vramSamples.Average():0} MB)."
                    : "VRAM sensörü Ölçülemedi (Sürücü raporlamıyor; arıza sayılmaz).",
                MissingDataReason = vramSamples.Count == 0 ? "VRAM sensörü okunamadı." : "Kullanım ölçümü VRAM bütünlüğünü doğrulamaz.",
                InterruptionReason = stopMessage
            };
            outputAttempts.Add(attG3);
        }

        return outputAttempts;
    }

    private static DiagnosticAttempt BuildFanAttemptS1(
        string sessionId,
        HardwareDevice coolingDevice,
        IReadOnlyList<SynchronizedTelemetrySample> samples,
        DateTimeOffset startedAt,
        AttemptExecutionState execState,
        string? stopMessage)
    {
        var validRpms = samples.Where(s => s.FanSpeedRpm.HasValue && s.FanSpeedRpm.Value > 0).Select(s => s.FanSpeedRpm!.Value).ToList();
        var hasFanData = validRpms.Count > 0;

        var att = new DiagnosticAttempt
        {
            AttemptId = NewId("S1"),
            SessionId = sessionId,
            DeviceId = coolingDevice.DeviceId,
            DeviceIdentitySnapshot = coolingDevice.Identity,
            TestCode = "S1",
            TestName = "Fan Devir Tepkisi Kontrolü",
            RuleVersion = PhaseDRuleVersion,
            StartedAtUtc = startedAt,
            EndedAtUtc = DateTimeOffset.UtcNow,
            ExecutionState = execState,
            // Kabul Kriteri 2: Fan verisi eksikse "Ölçülemedi" yazıyor, arıza olarak raporlanmıyor!
            Outcome = execState == AttemptExecutionState.Completed && hasFanData
                ? FindingOutcome.Pass
                : FindingOutcome.Unmeasurable,
            Source = DataSourceKind.WindowsSystemApi,
            MeasurementUnit = "RPM",
            ConditionsSummary = hasFanData ? $"Ölçülen Fan Aralığı: {validRpms.Min():0} – {validRpms.Max():0} RPM" : "Super I/O Fan Sensörü",
            MeasuredValueSummary = hasFanData
                ? $"Fan devir tepkisi doğrulandı ({validRpms.Min():0} – {validRpms.Max():0} RPM)."
                : "Ölçülemedi (Fan devir sensörü verisi eksik veya standart yetkide kapalı; arıza sayılmaz).",
            MissingDataReason = !hasFanData ? "Fan bilgisi okunamadı. İzinler sayfasından yönetici izni verip tekrar deneyin; yine okunamazsa bu model fan bilgisini paylaşmıyor." : null,
            InterruptionReason = stopMessage
        };

        foreach (var s in samples)
        {
            att.TimeSeriesSamples.Add(new TimeSeriesSample(
                s.TimestampUtc, "Fan Devri", s.FanSpeedRpm, "RPM", DataSourceKind.WindowsSystemApi, "Soğutma",
                s.FanSpeedRpm.HasValue ? null : "Ölçülemedi"));
        }

        return att;
    }

    /// <summary>
    /// D03 — Geniş Disk Okuma (D2) ve Ayrı Onaylı Geçici Blok Yazma (D3).
    /// Kritik disk uyarısı varsa ek yükü kesinlikle engeller!
    /// </summary>
    public async Task<DiagnosticAttempt> RunExtendedDiskCheckAsync(
        string sessionId,
        HardwareDevice storageDevice,
        bool hasCriticalDiskWarning,
        bool includeWriteVerificationD3,
        bool separateWriteConsentGranted,
        bool anotherLoadRunning,
        string scratchDirectoryForOptionalWrite,
        CancellationToken cancellationToken = default)
    {
        var startedAt = DateTimeOffset.UtcNow;
        var code = includeWriteVerificationD3 ? "D3" : "D2";
        var name = includeWriteVerificationD3
            ? "İzinli Geçici Blok Yazma ve Geri Okuma Doğrulaması"
            : "Geniş Salt Okunur Disk Akış ve Kararlılık Kontrolü";

        var preFlight = LoadSafetyGuardRule.EvaluatePreFlightForExtendedDiskCheck(
            hasCriticalDiskWarning,
            includeWriteVerificationD3,
            separateWriteConsentGranted,
            anotherLoadRunning);

        if (!preFlight.IsAllowedToStart)
        {
            return new DiagnosticAttempt
            {
                AttemptId = NewId(code),
                SessionId = sessionId,
                DeviceId = storageDevice.DeviceId,
                DeviceIdentitySnapshot = storageDevice.Identity,
                TestCode = code,
                TestName = name,
                RuleVersion = PhaseDRuleVersion,
                StartedAtUtc = startedAt,
                EndedAtUtc = DateTimeOffset.UtcNow,
                ExecutionState = AttemptExecutionState.StoppedBySafetyGuard,
                Outcome = FindingOutcome.Unmeasurable,
                Source = DataSourceKind.WindowsSystemApi,
                ConditionsSummary = $"Güvenlik Bekçisi (D01/D03): {preFlight.BlockReason}",
                MeasuredValueSummary = preFlight.MessageTurkish,
                InterruptionReason = preFlight.MessageTurkish,
                SafetyStop = preFlight.BlockReason
            };
        }

        return await Task.Run(async () =>
        {
            var sw = Stopwatch.StartNew();
            if (!includeWriteVerificationD3)
            {
                // D2: Var olan Windows dosyalarını önbellek kullanmadan okur; diske yazmaz.
                var files = new DirectoryInfo(Environment.SystemDirectory).EnumerateFiles("*.dll")
                    .OrderByDescending(f => f.Length).Take(16).Select(f => f.FullName).ToList();
                var (series, totalReadBytes) = ThroughputProbe.Read(files, cancellationToken);
                sw.Stop();
                var attD2 = new DiagnosticAttempt
                {
                    AttemptId = NewId("D2"),
                    SessionId = sessionId,
                    DeviceId = storageDevice.DeviceId,
                    DeviceIdentitySnapshot = storageDevice.Identity,
                    TestCode = "D2",
                    TestName = name,
                    RuleVersion = PhaseDRuleVersion,
                    StartedAtUtc = startedAt,
                    EndedAtUtc = DateTimeOffset.UtcNow,
                    ExecutionState = AttemptExecutionState.Completed,
                    Outcome = series is null ? FindingOutcome.Unmeasurable : FindingOutcome.Pass,
                    Source = DataSourceKind.WindowsSystemApi,
                    MeasurementUnit = "MiB/sn",
                    ConditionsSummary = $"Windows sistem dosyaları • 8 MiB blok • {totalReadBytes >> 20} MiB önbelleksiz okundu",
                    MissingDataReason = series is null ? "Yeterli tam blok okunamadı." : null,
                    MeasuredValueSummary = series is null ? "Dosya okuma hızı ölçülemedi."
                        : series.Describe()
                };
                if (series != null) attD2.Benchmarks.Add(series);
                return attD2;
            }
            else
            {
                // D3: Ayrı onayla geçici dosyayı önbelleksiz yazar, geri okuyup karşılaştırır ve siler
                Directory.CreateDirectory(scratchDirectoryForOptionalWrite);
                var tempProbeFile = Path.Combine(scratchDirectoryForOptionalWrite, $".d3_write_verify_{Guid.NewGuid():N}.tmp");
                try
                {
                    const int blocks = 32; // 256 MiB
                    var root = Path.GetPathRoot(Path.GetFullPath(tempProbeFile))!;
                    if (new DriveInfo(root).AvailableFreeSpace < 1L << 30)
                        throw new IOException("Yazma testi için diskte en az 1 GB boş alan gerekir.");
                    var (write, read, match) = ThroughputProbe.WriteAndVerify(tempProbeFile, blocks, cancellationToken);
                    sw.Stop();

                    return new DiagnosticAttempt
                    {
                        AttemptId = NewId("D3"),
                        SessionId = sessionId,
                        DeviceId = storageDevice.DeviceId,
                        DeviceIdentitySnapshot = storageDevice.Identity,
                        TestCode = "D3",
                        TestName = name,
                        RuleVersion = PhaseDRuleVersion,
                        StartedAtUtc = startedAt,
                        EndedAtUtc = DateTimeOffset.UtcNow,
                        ExecutionState = AttemptExecutionState.Completed,
                        Outcome = match ? FindingOutcome.Pass : FindingOutcome.Issue,
                        Source = DataSourceKind.WindowsSystemApi,
                        MeasurementUnit = "SHA-256 doğruluk",
                        ConditionsSummary = "Kullanıcı Açık Yazma Onaylı | 256 MB geçici dosya yazılıp silindi",
                        MeasuredValueSummary = match
                            ? $"Yazma {write.Median:N0} MiB/sn • Geri okuma {read.Median:N0} MiB/sn • Veri aynen okundu, geçici dosya silindi."
                            : "KRİTİK: Disk yazma/geri okuma SHA-256 doğrulaması uyuşmadı!",
                        Benchmarks = { write, read }
                    };
                }
                finally
                {
                    if (File.Exists(tempProbeFile))
                    {
                        File.Delete(tempProbeFile);
                    }
                }
            }
        }, cancellationToken);
    }

    /// <summary>
    /// D04 — Güç ve Fiziksel Kasa / Menteşe / Tamir İzi Rehberi (F1 / A2).
    /// Emin olunmayan yanıt ("UncertainKeepOpen") açık tutulur; ne sağlam ne arızalı sayılır!
    /// </summary>
    public DiagnosticAttempt EvaluatePhysicalChassisChecklistF1(
        string sessionId,
        HardwareDevice motherboardOrChassisDevice,
        IReadOnlyList<PhysicalChecklistEntry> entries,
        DateTimeOffset startedAtUtc)
    {
        var issues = entries.Where(e => e.Answer == PhysicalInspectionAnswer.WearOrIssueObserved).ToList();
        var uncertain = entries.Where(e => e.Answer == PhysicalInspectionAnswer.UncertainKeepOpen).ToList();
        var clean = entries.Count(e => e.Answer == PhysicalInspectionAnswer.CleanOrNormal);

        FindingOutcome outcome;
        if (issues.Count > 0)
        {
            outcome = FindingOutcome.Warning;
        }
        else if (clean == 0 && uncertain.Count > 0)
        {
            outcome = FindingOutcome.Unmeasurable;
        }
        else
        {
            outcome = FindingOutcome.Pass;
        }

        var summaryParts = new List<string>
        {
            $"Normal: {clean}",
            $"Gözlem/Yıpranma: {issues.Count}",
            $"Emin Olunmayan (Açık Tutulan): {uncertain.Count}"
        };

        if (issues.Count > 0)
        {
            summaryParts.Add($"Bulgular: {string.Join(", ", issues.Select(i => i.TitleTurkish))}");
        }

        return new DiagnosticAttempt
        {
            AttemptId = NewId("F1"),
            SessionId = sessionId,
            DeviceId = motherboardOrChassisDevice.DeviceId,
            DeviceIdentitySnapshot = motherboardOrChassisDevice.Identity,
            TestCode = "F1",
            TestName = "Kasa, Menteşe, Soket, Hava Çıkışı ve Tamir İzi Rehberi",
            RuleVersion = PhaseDRuleVersion,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = DateTimeOffset.UtcNow,
            ExecutionState = AttemptExecutionState.Completed,
            Outcome = outcome,
            Source = DataSourceKind.UserObservation,
            MeasurementUnit = "kontrol kalemi",
            ConditionsSummary = "Kullanıcı Fiziksel Gözlem Beyanı (Emin olunmayanlar açık tutuldu)",
            MeasuredValueSummary = string.Join(" • ", summaryParts),
            MissingDataReason = uncertain.Count > 0
                ? $"Emin olunmayan {uncertain.Count} fiziksel kalem ({string.Join(", ", uncertain.Select(u => u.TitleTurkish))}) açık bırakıldı."
                : null
        };
    }

    /// <summary>
    /// D05 — Fare hareket zaman damgalarından Bildirim Hızı (Polling Rate Hz) ve
    /// 3 ayrı fiziksel mesafe denemesinden (cm -> piksel) ortalama DPI + % sapma hesaplayıcısı (K3).
    /// </summary>
    public static MousePrecisionAnalysis AnalyzeMousePollingAndDpi(
        IReadOnlyList<double> moveIntervalsMilliseconds,
        IReadOnlyList<MouseDistanceTrial> threeTrials,
        bool leftVerified,
        bool rightVerified,
        bool wheelVerified)
    {
        // En hızlı %35'lik kesintisiz hareket dilimindeki medyan aralıktan Hz tahmini
        double estimatedHz = 0;
        var validIntervals = moveIntervalsMilliseconds
            .Where(ms => ms is > 0.25 and < 50.0)
            .OrderBy(ms => ms)
            .ToList();

        if (validIntervals.Count >= 5)
        {
            var fastSliceCount = Math.Max(3, validIntervals.Count / 3);
            var avgFastIntervalMs = validIntervals.Take(fastSliceCount).Average();
            if (avgFastIntervalMs > 0.1)
            {
                estimatedHz = Math.Round(1000.0 / avgFastIntervalMs, 0);
            }
        }

        double avgDpi = 0;
        double maxDeviationPct = 0;

        var validTrials = threeTrials.Where(t => t.EstimatedDpi > 50).ToList();
        if (validTrials.Count > 0)
        {
            avgDpi = Math.Round(validTrials.Average(t => t.EstimatedDpi), 0);
            if (avgDpi > 0 && validTrials.Count >= 2)
            {
                maxDeviationPct = Math.Round(
                    validTrials.Max(t => Math.Abs(t.EstimatedDpi - avgDpi) / avgDpi * 100.0),
                    1);
            }
        }

        return new MousePrecisionAnalysis(
            EstimatedPollingRateHz: estimatedHz,
            AverageEstimatedDpi: avgDpi,
            MaxDeviationPercentAcrossThreeTrials: maxDeviationPct,
            LeftButtonDownUpVerified: leftVerified,
            RightButtonDownUpVerified: rightVerified,
            MiddleWheelVerified: wheelVerified,
            ThreeDistanceTrials: threeTrials);
    }

    public DiagnosticAttempt EvaluateMouseCheckK3(
        string sessionId,
        HardwareDevice pointingDevice,
        MousePrecisionAnalysis analysis,
        DateTimeOffset startedAtUtc)
    {
        var buttonsOk = analysis.LeftButtonDownUpVerified && analysis.RightButtonDownUpVerified;
        var highDeviation = analysis.MaxDeviationPercentAcrossThreeTrials > 20.0;

        var outcome = !buttonsOk && analysis.EstimatedPollingRateHz <= 0
            ? FindingOutcome.Unmeasurable
            : (highDeviation || !buttonsOk || analysis.ReportedFaults.Count > 0 ? FindingOutcome.Warning : FindingOutcome.Pass);
        // Kullanıcı denedi ve algılanmadı: ölçülmemiş değil, sorunlu.
        if (analysis.ReportedFaults.Count > 0 && outcome == FindingOutcome.Unmeasurable) outcome = FindingOutcome.Warning;

        var summary = $"Tahmini Bildirim Hızı: {(analysis.EstimatedPollingRateHz > 0 ? $"~{analysis.EstimatedPollingRateHz:0} Hz" : "Ölçülmedi")} • " +
                      (analysis.AverageEstimatedDpi > 0 ? $"3 Mesafe Denemesi DPI Tahmini: ~{analysis.AverageEstimatedDpi:0} DPI (Sapma: ±%{analysis.MaxDeviationPercentAcrossThreeTrials:0.0}) • " : "") +
                      (analysis.DoubleClicksOutOfThree is { } clicks ? $"Çift Tıklama: {clicks}/3 • " : "") +
                      (analysis.ReportedFaults.Count > 0 ? $"Algılanmayan: {string.Join(", ", analysis.ReportedFaults)} • " : "") +
                      $"Sol/Sağ/Tekerlek: {(analysis.LeftButtonDownUpVerified ? "✓" : "-")}/{(analysis.RightButtonDownUpVerified ? "✓" : "-")}/{(analysis.MiddleWheelVerified ? "✓" : "-")}";

        var att = new DiagnosticAttempt
        {
            AttemptId = NewId("K3"),
            SessionId = sessionId,
            DeviceId = pointingDevice.DeviceId,
            DeviceIdentitySnapshot = pointingDevice.Identity,
            TestCode = "K3",
            TestName = "Fare hareketi, düğmeler ve tekerlek",
            RuleVersion = PhaseDRuleVersion,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = DateTimeOffset.UtcNow,
            ExecutionState = AttemptExecutionState.Completed,
            Outcome = outcome,
            Source = DataSourceKind.UserObservation,
            MeasurementUnit = "Hz",
            ConditionsSummary = analysis.DoubleClicksOutOfThree is null ? $"Deneme Sayısı: {analysis.ThreeDistanceTrials.Count}/3" : "Yönlendirmeli fare testi",
            MeasuredValueSummary = summary
        };

        if (analysis.EstimatedPollingRateHz > 0)
        {
            att.TimeSeriesSamples.Add(new TimeSeriesSample(DateTimeOffset.UtcNow, "Bildirim Hızı", analysis.EstimatedPollingRateHz, "Hz", DataSourceKind.WindowsSystemApi, "Fare Hareketi"));
        }
        foreach (var t in analysis.ThreeDistanceTrials)
        {
            att.TimeSeriesSamples.Add(new TimeSeriesSample(DateTimeOffset.UtcNow, $"DPI Deneme #{t.TrialNumber}", t.EstimatedDpi > 0 ? t.EstimatedDpi : null, "DPI", DataSourceKind.UserObservation, $"{t.TargetPhysicalCentimeters} cm kaydırma"));
        }

        return att;
    }

    /// <summary>
    /// D06 — Ses (M1) ve Kamera / Biyometrik (M2) Kontrolü.
    /// İzin reddi ASLA arıza olarak raporlanmaz! Ham ses ve görüntü saklanmaz!
    /// </summary>
    public IReadOnlyList<DiagnosticAttempt> EvaluateAudioAndCameraM1M2(
        string sessionId,
        HardwareDevice mediaDevice,
        AudioCameraCheckInput input,
        DateTimeOffset startedAtUtc)
    {
        var now = DateTimeOffset.UtcNow;
        var list = new List<DiagnosticAttempt>();

        // M1: Hoparlör + Mikrofon
        FindingOutcome m1Outcome;
        string m1Summary;
        string? m1Missing = null;

        if (!input.SpeakerPermissionGranted && !input.MicrophonePermissionGranted)
        {
            // Kabul Kriteri 2: İzin reddi bir arıza olarak raporlanmaz!
            m1Outcome = FindingOutcome.Unmeasurable;
            m1Summary = "Hoparlör/Mikrofon denemesi için kullanıcı izni verilmedi (Arıza olarak raporlanmaz; kapsamda eksik bırakıldı).";
            m1Missing = "Kullanıcı ses erişim izni vermedi.";
        }
        else
        {
            var speaker = input.SpeakerPermissionGranted ? input.SpeakerAudibleAndClean : null;
            double? peak = input.MicrophonePermissionGranted && input.MicrophonePeakLevelPercent is >= 0 and <= 100
                ? input.MicrophonePeakLevelPercent : null;
            var output = speaker switch
            {
                true => "Ses net",
                false => "Ses bozuk veya yok" + (string.IsNullOrWhiteSpace(input.SpeakerProblemDetail) ? "" : $" ({input.SpeakerProblemDetail})"),
                null => "Hoparlör denenmedi"
            };
            m1Summary = output + (peak.HasValue ? $" · Mikrofon tepe seviyesi %{peak:0.0}" : " · Mikrofon ölçülmedi");
            m1Outcome = speaker == false ? FindingOutcome.Issue
                : peak < ExpectedResultRule.MicrophoneBad ? FindingOutcome.Warning
                : speaker == true || peak > 0 ? FindingOutcome.Pass : FindingOutcome.Unmeasurable;
            if (m1Outcome == FindingOutcome.Unmeasurable) m1Missing = "Doğrulanmış ses verisi yok.";
        }

        list.Add(new DiagnosticAttempt
        {
            AttemptId = NewId("M1"),
            SessionId = sessionId,
            DeviceId = mediaDevice.DeviceId,
            DeviceIdentitySnapshot = mediaDevice.Identity,
            TestCode = "M1",
            TestName = "Hoparlör, Kulaklık ve İzinli Mikrofon Seviye Kontrolü",
            RuleVersion = PhaseDRuleVersion,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = now,
            ExecutionState = AttemptExecutionState.Completed,
            Outcome = m1Outcome,
            Source = DataSourceKind.UserObservation,
            MeasurementUnit = "% seviye",
            ConditionsSummary = $"Algılanan Uç Nokta: {input.DetectedAudioCameraEndpoints.Count} adet | Gizlilik: Ham ses saklanmaz",
            MeasuredValueSummary = m1Summary,
            MissingDataReason = m1Missing
        });

        // M2: Kamera + Biyometrik (Yalnız sahibinin beyanı)
        FindingOutcome m2Outcome;
        string m2Summary;
        string? m2Missing = null;

        if (!input.CameraPermissionGranted || input.CameraPreviewClearConfirmed is null)
        {
            m2Outcome = FindingOutcome.Unmeasurable;
            m2Summary = $"Kamera denenmedi • Biyometrik Sahip Beyanı: {input.BiometricOwnerDeclaration}.";
            m2Missing = "Kamera gözlemi bulunmuyor.";
        }
        else if (input.CameraPreviewClearConfirmed == false)
        {
            m2Outcome = FindingOutcome.Issue;
            m2Summary = $"Kamera görüntüsünde sorun bildirildi (Ham görüntü saklanmadı) • Biyometrik Sahip Beyanı: {input.BiometricOwnerDeclaration}.";
        }
        else
        {
            m2Outcome = FindingOutcome.Pass;
            m2Summary = $"Kullanıcı görüntünün net olduğunu bildirdi • Biyometrik (Yalnız Sahip Beyanı): {input.BiometricOwnerDeclaration}.";
        }

        list.Add(new DiagnosticAttempt
        {
            AttemptId = NewId("M2"),
            SessionId = sessionId,
            DeviceId = mediaDevice.DeviceId,
            DeviceIdentitySnapshot = mediaDevice.Identity,
            TestCode = "M2",
            TestName = "İzinli Kamera ve Sahip Beyanlı Biyometrik Kontrol",
            RuleVersion = PhaseDRuleVersion,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = now,
            ExecutionState = AttemptExecutionState.Completed,
            Outcome = m2Outcome,
            Source = DataSourceKind.UserObservation,
            ConditionsSummary = "Gizlilik: Ham görüntü saklanmaz; biyometrik veri toplanmaz (yalnız sahibinin beyanı alınır)",
            MeasuredValueSummary = m2Summary,
            MissingDataReason = m2Missing
        });

        return list;
    }

    /// <summary>
    /// D07 — Portlar ve Bağlantılar (P1-P3).
    /// Eksik kablo veya aksesuar ASLA arıza olarak raporlanmaz!
    /// </summary>
    public DiagnosticAttempt EvaluatePortsAndConnectivityP1P3(
        string sessionId,
        HardwareDevice motherboardDevice,
        IReadOnlyList<PortCheckEntry> entries,
        DateTimeOffset startedAtUtc)
    {
        var faults = entries.Where(e => e.Status == PortVerificationStatus.FaultObserved).ToList();
        var verified = entries.Count(e => e.Status == PortVerificationStatus.VerifiedWorking);
        var missingCable = entries.Where(e => e.Status == PortVerificationStatus.MissingCableOrAccessory).ToList();
        var untested = entries.Count(e => e.Status == PortVerificationStatus.NotTestedYet);

        FindingOutcome outcome;
        if (faults.Count > 0)
        {
            outcome = FindingOutcome.Issue;
        }
        else if (verified == 0)
        {
            // Tümü eksik kablo veya denenmedi ise arıza değil, Ölçülemedi!
            outcome = FindingOutcome.Unmeasurable;
        }
        else
        {
            outcome = FindingOutcome.Pass;
        }

        var summary = $"Doğrulanan Bağlantı: {verified}/{entries.Count} • Sorunlu: {faults.Count} • Eksik Kablo/Aksesuar (Arıza Sayılmaz): {missingCable.Count} • Denenmedi: {untested}";
        if (faults.Count > 0)
        {
            summary += $" | Sorunlu Portlar: {string.Join(", ", faults.Select(f => f.PortLabel))}";
        }

        return new DiagnosticAttempt
        {
            AttemptId = NewId("P1"),
            SessionId = sessionId,
            DeviceId = motherboardDevice.DeviceId,
            DeviceIdentitySnapshot = motherboardDevice.Identity,
            TestCode = "P1",
            TestName = "USB, Kart Okuyucu, Ağ, Bluetooth ve Görüntü Çıkışı Kontrolü",
            RuleVersion = PhaseDRuleVersion,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = DateTimeOffset.UtcNow,
            ExecutionState = AttemptExecutionState.Completed,
            Outcome = outcome,
            Source = DataSourceKind.UserObservation,
            MeasurementUnit = "port",
            ConditionsSummary = $"Toplam İncelenen Port/Bağlantı: {entries.Count}",
            MeasuredValueSummary = summary,
            MissingDataReason = (missingCable.Count + untested) > 0
                ? $"Eksik kablo/aksesuar ({missingCable.Count}) veya denenmeyen ({untested}) portlar arıza sayılmadı; kapsamda eksik belirtildi."
                : null
        };
    }

    private static string NewId(string code) =>
        $"ATT-{code}-{DateTimeOffset.UtcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..5].ToUpperInvariant()}";
}
