using Ekspertiz.Domain.Enums;

namespace Ekspertiz.Domain.Models;

/// <summary>
/// E01 — Zaman çizgisinde ilişkili bulgu olayı.
/// Kesinleşmeyen nedenler IsProbableCause = true ("Olası Neden") olarak işaretlenir.
/// Aynı olaya bağlı kayıtlar (örn: İ2/S2 ısıl kısıtlama) ilişkilendirilir ve iki kez puan düşülmez!
/// </summary>
public sealed record CorrelatedTimelineEvent(
    string CorrelationId,
    DateTimeOffset TimestampUtc,
    string EventTitleTurkish,
    IReadOnlyList<string> InvolvedCategories,
    IReadOnlyList<string> LinkedAttemptIds,
    bool IsCritical,
    bool IsProbableCause,
    string ExplanationTurkish,
    bool DeduplicatedInScoring);

/// <summary>
/// E02 — 12 Donanım grubunun her biri için ağırlık, değerlendirilen kapsam, kazanılan puan ve aygıt kırılımı.
/// </summary>
public sealed record DecisionGroupBreakdown(
    string GroupCode,
    string GroupNameTurkish,
    double BaseWeight,
    bool IsApplicableToMachine,
    double ApplicableWeight,
    double EvaluatedWeight,
    double EarnedWeight,
    int DeviceCountInGroup,
    string ImpactExplanationTurkish,
    IReadOnlyList<string> ReferencedAttemptIds);

/// <summary>
/// E03 — Eksik kontrol ve hangi adımla tamamlanacağı bilgisi.
/// </summary>
public sealed record MissingControlGuidance(
    string GroupNameTurkish,
    string ControlCode,
    string ReasonTurkish,
    string HowToCompleteStepTurkish);

/// <summary>
/// E01 - E04 — Sürümlü Genel Ekspertiz Kararı ve Raporu.
/// Ekran, PDF ve dışa aktarılan paylaşım veri dosyası (JSON) birebir bu tekil sürüm kaydını kullanır!
/// </summary>
public sealed class OverallGeneralReportRecord
{
    public required string GeneralReportId { get; init; }
    public required int VersionNumber { get; init; }
    public required string SessionId { get; init; }
    public required string RuleVersion { get; init; }
    public required DateTimeOffset GeneratedAtUtc { get; init; }

    public double TotalApplicableWeight { get; init; }
    public double TotalEvaluatedWeight { get; init; }
    public double TotalEarnedWeight { get; init; }

    /// <summary>
    /// Hiç ölçüm yoksa null (puan gösterilmez!).
    /// Örn: 29 / 35 kazanım -> 83 / 100.
    /// </summary>
    public int? OverallScoreOutOf100 { get; init; }

    /// <summary>
    /// Örn: 35 / 100 -> %35 kapsam.
    /// </summary>
    public int OverallCoveragePercent { get; init; }

    public bool HasSafetyStopInSession { get; init; }
    public bool HasCriticalAlert { get; init; }

    /// <summary>
    /// E03 Kuralı: Güvenlik nedeniyle durdurulan oturumda genel sağlamlık etiketi üretilmez!
    /// Ayrıca kritik uyarı yüksek bir puanla kapatılamaz!
    /// </summary>
    public string DecisionHeadlineLabel { get; init; } = string.Empty;

    public List<string> CriticalFindingsTopList { get; init; } = new();
    public List<string> TopThreePriorityActions { get; init; } = new();
    public List<DecisionGroupBreakdown> GroupBreakdowns { get; init; } = new();
    public List<CorrelatedTimelineEvent> TimelineEvents { get; init; } = new();
    public List<MissingControlGuidance> MissingControls { get; init; } = new();

    public string? ExportedGeneralPdfPath { get; set; }
    public string? ExportedRedactedDataJsonPath { get; set; }
}

/// <summary>
/// E05 — Bakım Öncesi ve Bakım Sonrası İki Oturum Kıyaslama Sonucu.
/// Değişmiş parçaya eski sonuç taşınmaz; koşul farkları açıkça işaretlenir.
/// </summary>
public sealed record GroupComparisonDelta(
    string GroupCode,
    string GroupNameTurkish,
    bool HardwareChangedBetweenSessions,
    string HardwareChangeNotice,
    double? BeforeEarnedRatioPercent,
    double? AfterEarnedRatioPercent,
    string DeltaSummaryTurkish);

public sealed class SessionComparisonReport
{
    public required string BeforeSessionId { get; init; }
    public required string AfterSessionId { get; init; }
    public required DateTimeOffset ComparedAtUtc { get; init; }

    public int? BeforeScoreOutOf100 { get; init; }
    public int? AfterScoreOutOf100 { get; init; }
    public int BeforeCoveragePercent { get; init; }
    public int AfterCoveragePercent { get; init; }

    public List<string> ConditionDifferences { get; init; } = new();
    public List<string> ChangedHardwareWarnings { get; init; } = new();
    public List<GroupComparisonDelta> GroupDeltas { get; init; } = new();
}
