using Ekspertiz.Domain.Enums;

namespace Ekspertiz.Domain.Models;

/// <summary>
/// B04 — Saat ve birim içeren zaman serisi ölçüm noktası.
/// Eksik örnek (Value = null) kesinlikle sıfıra çevrilmez!
/// </summary>
public sealed record TimeSeriesSample(
    DateTimeOffset TimestampUtc,
    string MetricName,
    double? Value,
    string Unit,
    DataSourceKind Source,
    string? ConditionLabel = null,
    string? MissingSampleReason = null);

/// <summary>
/// B04 — Kullanıcı notu veya yerel fotoğraf eki.
/// IsPersonalPrivate = true olan yerel fotoğraflar ve özel notlar PDF/paylaşım kopyasından otomatik ayıklanır!
/// </summary>
public sealed class LocalUserAttachment
{
    public required string AttachmentId { get; init; }
    public required string DeviceId { get; init; }
    public string? AttemptId { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public string? UserNote { get; set; }
    public string? LocalPhotoFilePath { get; set; }
    public bool ExcludeFromSharedReport { get; set; } = true;
}

/// <summary>
/// B05 — Tek bir kontrolün (örn: E1, E2, E3) parça puanı ve kapsam hesabındaki katkısı.
/// </summary>
public sealed record ControlEvaluationBreakdown(
    string TestCode,
    string TestTitle,
    double ApplicableWeight,
    bool IsEvaluated,
    double EarnedWeight,
    AttemptExecutionState? LatestValidExecutionState,
    FindingOutcome Outcome,
    string? ReferencedAttemptId,
    string RuleVersion,
    string ExplanationTurkish);

/// <summary>
/// B05 — Parça puanı, kapsam yüzdesi, açık kritik/uyarı bulguları ve belirsizlik gerekçesi.
/// </summary>
public sealed class ComponentEvaluationSummary
{
    public required string DeviceId { get; init; }
    public required string RuleVersion { get; init; }
    public required DateTimeOffset EvaluatedAtUtc { get; init; }

    public double TotalApplicableWeight { get; init; }
    public double EvaluatedWeight { get; init; }
    public double EarnedWeight { get; init; }

    /// <summary>
    /// Hiç ölçüm yoksa puan gösterilmez (null döner).
    /// Değerlendirilen ağırlık > 0 ise (Kazanılan / Değerlendirilen) * 100 olarak hesaplanır.
    /// </summary>
    public int? ScoreOutOf100 { get; init; }

    /// <summary>
    /// (Değerlendirilen Ağırlık / Uygulanabilir Ağırlık) * 100
    /// </summary>
    public int CoveragePercent { get; init; }

    public bool HasMoreRecentInterruption { get; init; }
    public string? RecentInterruptionNotice { get; init; }
    public bool HasUnverifiedOpenCriticalOrObservation { get; init; }
    public string? UncertaintyExplanation { get; init; }
    public List<ControlEvaluationBreakdown> ControlBreakdowns { get; init; } = new();
}

/// <summary>
/// B02 — Kaydedilen sürümlü Parça Raporu üst verisi.
/// </summary>
public sealed class ComponentReportRecord
{
    public required string ReportNumber { get; init; }
    public required int VersionNumber { get; init; }
    public required string SessionId { get; init; }
    public required string DeviceId { get; init; }
    public required string DeviceDisplayTitle { get; init; }
    public required DateTimeOffset GeneratedAtUtc { get; init; }
    public required string RuleVersion { get; init; }
    public int? ScoreOutOf100 { get; init; }
    public int CoveragePercent { get; init; }
    public List<string> LinkedAttemptIds { get; init; } = new();
    public List<string> LinkedFindingIds { get; init; } = new();
    public string AiCommentaryStatus { get; init; } = "Henüz yapay zekâ yorumu üretilmedi (Faz F kapsamında isteğe bağlı ve çevrim dışı rapordan bağımsızdır).";
    public string? ExportedPdfFilePath { get; set; }
    public bool PersonalFieldsRedactedForSharing { get; init; } = true;
}
