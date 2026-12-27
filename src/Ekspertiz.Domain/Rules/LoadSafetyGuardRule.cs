using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Domain.Rules;

/// <summary>
/// D01 — Ağır Yük ve Riskli İşlem Güvenlik Bekçisi.
/// Kurallar:
/// 1) Gerekli izleme (sıcaklık / disk sağlığı) ve modele uygun güvenli sınır yoksa ağır yük BAŞLATILMAZ.
/// 2) Aynı anda birbirini etkileyen iki ağır yük çalıştırılamaz.
/// 3) Yük sırasında sensör akışı kaybolursa, sıcaklık sınırı aşılırsa, kritik disk uyarısı gelirse veya kullanıcı iptal ederse
///    yük ANINDA kesilir ve kesintiden sonra OTOMATİK SÜRDÜRÜLMEZ!
/// 4) Fan verisi eksikse 0 veya arıza sayılmaz ("Ölçülemedi" olarak ayrılır).
/// </summary>
public static class LoadSafetyGuardRule
{
    public sealed record PreFlightSafetyVerdict(
        bool IsAllowedToStart,
        SafetyStopReason BlockReason,
        string MessageTurkish);

    public sealed record LiveSafetyVerdict(
        bool MustStopImmediately,
        SafetyStopReason StopReason,
        string? StopMessageTurkish);

    public static PreFlightSafetyVerdict EvaluatePreFlightForThermalLoad(
        bool userExplicitlyConsented,
        bool anotherLoadCurrentlyRunning,
        bool canReadThermalSensor,
        double? currentTemperatureCelsius,
        double maxAllowedTemperatureCelsius)
    {
        if (!userExplicitlyConsented)
        {
            return new PreFlightSafetyVerdict(
                false,
                SafetyStopReason.MissingUserConsentForWriteOrLoad,
                "Kullanıcı yük testi ön koşullarını ve süreyi onaylamadığı için ağır yük başlatılmadı.");
        }

        if (anotherLoadCurrentlyRunning)
        {
            return new PreFlightSafetyVerdict(
                false,
                SafetyStopReason.ConcurrentHeavyLoadBlocked,
                "Aynı anda birbirini etkileyen birden fazla ağır yük çalıştırılamaz. Lütfen mevcut testin bitmesini bekleyin.");
        }

        if (!canReadThermalSensor || !currentTemperatureCelsius.HasValue)
        {
            return new PreFlightSafetyVerdict(
                false,
                SafetyStopReason.MissingRequiredThermalMonitoring,
                "Gerekli sıcaklık sensörü okunamıyor (Standart yetki veya desteklenmeyen sensör). Güvenlik kuralı (D01) gereği canlı ısıl izleme olmadan ağır işlemci/grafik yükü başlatılmaz.");
        }

        if (currentTemperatureCelsius.Value >= maxAllowedTemperatureCelsius - 3.0)
        {
            return new PreFlightSafetyVerdict(
                false,
                SafetyStopReason.ThermalLimitExceeded,
                $"Başlangıç sıcaklığı ({currentTemperatureCelsius.Value:0.0} °C) güvenli sınıra ({maxAllowedTemperatureCelsius:0.0} °C) çok yakın olduğu için ağır yük engellendi.");
        }

        return new PreFlightSafetyVerdict(true, SafetyStopReason.None, "Güvenlik ön koşulları sağlandı; yük izlemeli olarak başlatılabilir.");
    }

    public static PreFlightSafetyVerdict EvaluatePreFlightForExtendedDiskCheck(
        bool hasCriticalDiskWarning,
        bool involvesWriteOperation,
        bool separateWriteConsentGranted,
        bool anotherLoadCurrentlyRunning)
    {
        if (anotherLoadCurrentlyRunning)
        {
            return new PreFlightSafetyVerdict(
                false,
                SafetyStopReason.ConcurrentHeavyLoadBlocked,
                "Başka bir donanım yük testi çalışırken disk yükü başlatılamaz.");
        }

        if (hasCriticalDiskWarning)
        {
            // D03 Kuralı: Kritik disk uyarısında ek yükü engelle!
            return new PreFlightSafetyVerdict(
                false,
                SafetyStopReason.CriticalDiskHealthWarning,
                "Diskte kritik sağlık uyarısı bulunduğu için veri kaybı riskini önlemek amacıyla ek disk yükü güvenlik bekçisi tarafından engellendi.");
        }

        if (involvesWriteOperation && !separateWriteConsentGranted)
        {
            return new PreFlightSafetyVerdict(
                false,
                SafetyStopReason.MissingUserConsentForWriteOrLoad,
                "Disk yazma doğrulaması için ayrı açık kullanıcı onayı verilmedi.");
        }

        return new PreFlightSafetyVerdict(true, SafetyStopReason.None, "Disk kontrolü güvenli biçimde başlatılabilir.");
    }

    /// <summary>Kaynağı kesin olmayan sıcaklıkta daha düşük sınır uygulanır.</summary>
    public static double CpuLimitFor(SynchronizedTelemetrySample sample, LoadSafetyPolicy policy) =>
        sample.CpuTemperatureIsApproximate
            ? Math.Min(policy.MaxSafeCpuTemperatureCelsius, policy.MaxSafeApproximateTemperatureCelsius)
            : policy.MaxSafeCpuTemperatureCelsius;

    /// <summary>
    /// Yaklaşık sensör yük altında hiç oynamıyorsa işlemciyi izlemiyor demektir; yük körlemesine sürdürülmez.
    /// </summary>
    public static bool IsApproximateSensorFrozen(IReadOnlyList<SynchronizedTelemetrySample> samples, TimeSpan loadElapsed) =>
        loadElapsed >= TimeSpan.FromSeconds(5)
        && samples.Count >= 4
        && samples.All(s => s.CpuTemperatureIsApproximate && s.CpuTemperatureCelsius == samples[0].CpuTemperatureCelsius);

    public static LiveSafetyVerdict EvaluateLiveTelemetryTick(
        SynchronizedTelemetrySample sample,
        int consecutiveMissingThermalCount,
        bool criticalDiskAlertRaised,
        bool cancellationRequested,
        LoadSafetyPolicy policy)
    {
        if (cancellationRequested)
        {
            return new LiveSafetyVerdict(
                true,
                SafetyStopReason.UserCancelled,
                "Kullanıcı durdurma düğmesine bastı; yük anında kesildi (otomatik sürdürülmez).");
        }

        if (criticalDiskAlertRaised)
        {
            return new LiveSafetyVerdict(
                true,
                SafetyStopReason.CriticalDiskHealthWarning,
                "Çalışma sırasında kritik disk sağlık uyarısı algılandı; yük güvenlik amacıyla derhal durduruldu.");
        }

        if (consecutiveMissingThermalCount >= policy.MaxConsecutiveMissingSensorPolls)
        {
            return new LiveSafetyVerdict(
                true,
                SafetyStopReason.SensorStreamLostDuringLoad,
                "Yük altında sıcaklık sensörü verisi kesildi! Güvenlik kuralı (D01) gereği kör yük çalıştırılmaz; işlem durduruldu ve otomatik sürdürülmez.");
        }

        double cpuLimit = CpuLimitFor(sample, policy);
        if (sample.CpuTemperatureCelsius.HasValue && sample.CpuTemperatureCelsius.Value >= cpuLimit)
        {
            return new LiveSafetyVerdict(
                true,
                SafetyStopReason.ThermalLimitExceeded,
                $"İşlemci sıcaklığı ({sample.CpuTemperatureCelsius.Value:0.0} °C) güvenli sınırı ({cpuLimit:0} °C) aştığı için yük derhal kesildi.");
        }

        if (sample.GpuTemperatureCelsius.HasValue && sample.GpuTemperatureCelsius.Value >= policy.MaxSafeGpuTemperatureCelsius)
        {
            return new LiveSafetyVerdict(
                true,
                SafetyStopReason.ThermalLimitExceeded,
                $"Grafik birimi sıcaklığı ({sample.GpuTemperatureCelsius.Value:0.0} °C) güvenli sınırı ({policy.MaxSafeGpuTemperatureCelsius:0} °C) aştığı için yük derhal kesildi.");
        }

        return new LiveSafetyVerdict(false, SafetyStopReason.None, null);
    }
}
