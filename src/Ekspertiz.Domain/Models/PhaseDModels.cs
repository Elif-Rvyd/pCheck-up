using Ekspertiz.Domain.Enums;

namespace Ekspertiz.Domain.Models;

/// <summary>
/// D01 — Ağır yük / stres testleri için güvenli çalışma sınırları ve koruma kararı.
/// Gerekli izleme (sıcaklık / sağlık) ve modele uygun güvenli sınır yoksa ağır yük BAŞLATILAMAZ!
/// </summary>
public enum SafetyStopReason
{
    None,
    MissingRequiredThermalMonitoring,
    CriticalDiskHealthWarning,
    SensorStreamLostDuringLoad,
    ThermalLimitExceeded,
    UserCancelled,
    ConcurrentHeavyLoadBlocked,
    MissingUserConsentForWriteOrLoad
}

public sealed record LoadSafetyPolicy(
    double MaxSafeCpuTemperatureCelsius = 95.0,
    double MaxSafeGpuTemperatureCelsius = 90.0,
    int MaxConsecutiveMissingSensorPolls = 2,
    bool RequireExplicitUserConsentBeforeLoad = true,
    bool RequireSeparateConsentForDiskWrite = true,
    double MaxSafeApproximateTemperatureCelsius = 90.0);

/// <summary>
/// D02 — Aynı zaman aralığında İşlemci, Grafik, VRAM, Fan ve Sıcaklık örnek noktası.
/// Okunamayan sensör kesinlikle 0 yazılmaz; null ("Ölçülemedi") bırakılır!
/// </summary>
public sealed record SynchronizedTelemetrySample(
    DateTimeOffset TimestampUtc,
    double? CpuLoadPercent,
    double? CpuTemperatureCelsius,
    double? CpuClockMhz,
    double? GpuLoadPercent,
    double? GpuTemperatureCelsius,
    double? GpuVramUsedMegabytes,
    double? FanSpeedRpm,
    bool ThermalThrottlingDetected,
    string? MissingSensorNote,
    // Değer işlemci sensöründen değil, Windows'un genel (ACPI) sıcaklık bölgesinden geliyor.
    bool CpuTemperatureIsApproximate = false);

/// <summary>
/// D04 — Güç, adaptör, menteşe, kasa, soket, hava çıkışı, tamir/vida izi ve BIOS/erişim kilidi fiziksel inceleme yanıtı.
/// Emin olunmayan yanıt ("Uncertain") açık tutulur; zorla sağlam veya arızalı sayılmaz!
/// </summary>
public enum PhysicalInspectionAnswer
{
    CleanOrNormal,
    WearOrIssueObserved,
    UncertainKeepOpen,
    NotApplicable
}

public sealed record PhysicalChecklistEntry(
    string ItemCode,
    string TitleTurkish,
    PhysicalInspectionAnswer Answer,
    string? UserNote);

/// <summary>
/// D05 — Fare hareketinden bildirim hızı (Polling Rate Hz) ve 3 ayrı mesafe denemesinden (ör. 5 cm) DPI tahmini + sapma yüzdesi.
/// </summary>
public sealed record MouseDistanceTrial(
    int TrialNumber,
    double TargetPhysicalCentimeters,
    double MeasuredPixelDelta)
{
    public double EstimatedDpi => TargetPhysicalCentimeters > 0.01
        ? Math.Round(MeasuredPixelDelta / (TargetPhysicalCentimeters / 2.54), 0)
        : 0;
}

public sealed record MousePrecisionAnalysis(
    double EstimatedPollingRateHz,
    double AverageEstimatedDpi,
    double MaxDeviationPercentAcrossThreeTrials,
    bool LeftButtonDownUpVerified,
    bool RightButtonDownUpVerified,
    bool MiddleWheelVerified,
    IReadOnlyList<MouseDistanceTrial> ThreeDistanceTrials)
{
    /// <summary>Yönlendirmeli testte tamamlanan çift tıklama sayısı; bu adım yoksa null.</summary>
    public int? DoubleClicksOutOfThree { get; init; }

    /// <summary>Kullanıcının denediği hâlde algılanmadığını söylediği işlevler.</summary>
    public IReadOnlyList<string> ReportedFaults { get; init; } = [];
}

/// <summary>
/// D06 — Ses, mikrofon, kamera ve biyometrik kontrol özeti.
/// Kurallar:
/// - Ham ses ve kamera görüntüsü ASLA diske veya JSON kaydına saklanmaz!
/// - İzin reddi arıza olarak raporlanmaz ("İzin verilmedi / Kapsamda eksik").
/// - Biyometrik kontrolde (Parmak izi / Windows Hello yüz) yalnız cihaz sahibinin beyanı alınır.
/// </summary>
public sealed record AudioCameraCheckInput(
    bool SpeakerPermissionGranted,
    bool? SpeakerAudibleAndClean,
    bool MicrophonePermissionGranted,
    double? MicrophonePeakLevelPercent, // Yalnızca anlık tepe seviye yüzdesi; ham ses kaydı tutulmaz!
    bool CameraPermissionGranted,
    bool? CameraPreviewClearConfirmed,  // Ham görüntü karesi tutulmaz!
    string BiometricOwnerDeclaration,   // "Sahibi Çalıştığını Beyan Etti" / "Sorunlu Beyan Etti" / "Cihazda Yok" / "Denenmedi"
    IReadOnlyList<string> DetectedAudioCameraEndpoints,
    string? SpeakerProblemDetail = null);

/// <summary>
/// D07 — USB, kart okuyucu, Ethernet/Wi-Fi, Bluetooth ve görüntü çıkışlarını tek tek doğrulama kaydı.
/// Eksik kablo veya aksesuar arıza olarak raporlanmaz!
/// </summary>
public enum PortVerificationStatus
{
    VerifiedWorking,
    FaultObserved,
    MissingCableOrAccessory,
    NotTestedYet
}

public sealed record PortCheckEntry(
    string PortId,
    string PortCategory, // USB, Kart Okuyucu, Ağ (Wi-Fi/Ethernet), Bluetooth, Görüntü Çıkışı (HDMI/DP)
    string PortLabel,
    PortVerificationStatus Status,
    int HistoricalSystemErrorCount,
    string? Note);
