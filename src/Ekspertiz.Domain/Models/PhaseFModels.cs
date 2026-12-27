namespace Ekspertiz.Domain.Models;

public enum AiProviderKind
{
    Gemini,
    OpenAi
}

/// <summary>
/// F05 — Satıcı ilanı iddiası ile gerçek donanım ölçümünün karşılaştırma sonucu.
/// Plandaki 5 durum: Uyuyor, Uyuşmuyor, Yoruma Açık, Doğrulanamadı, Belirtilmedi.
/// </summary>
public enum ListingClaimMatchStatus
{
    Matches,            // Uyuyor
    Mismatch,           // Uyuşmuyor (Örn: İlanda 32 GB, cihazda kurulu 16 GB RAM)
    OpenToInterpretation, // Yoruma açık / Ayar farkı (Örn: İlanda 144 Hz, panel şu an 60 Hz etkin modda ve maksimum Hz desteği bilinmiyor)
    Unverifiable,       // Doğrulanamadı (Örn: "2 yıl garantili", "hiç oyun oynanmadı" gibi sistemden okunamayan iddia)
    NotSpecified        // Belirtilmedi
}

public enum ListingInputSourceKind
{
    UrlLink,
    PastedText,
    ScreenshotImage
}

/// <summary>
/// F01 — Kullanıcıya gönderim öncesinde gösterilen, tüm kişisel alanlardan (seri no, cihaz/kullanıcı/ağ adı, özel ek) arındırılmış onaylı veri özeti.
/// </summary>
public sealed record RedactedAiPromptPayload(
    string PayloadId,
    string SessionId,
    int ReferencedReportVersion,
    string? TargetDeviceId,
    string SanitizedSummaryForUserReview,
    IReadOnlyList<string> AllowedEvidenceIds);

/// <summary>
/// F02 & F03 — Kanıt denetiminden geçmiş Parça veya Genel Öncelik Yorumu.
/// Kurallar:
/// - Yapay zekâ hiçbir zaman parça puanını veya genel puanı DEĞİŞTİREMEZ!
/// - Her yorum dayandığı AttemptId / FindingId kaydını ve rapor sürümünü taşır.
/// - Yeni bir ölçüm yapıldığında önceki yorum IsStale = true ("Güncelliğini Yitirmiş") olarak işaretlenir!
/// </summary>
public sealed class AiCommentaryRecord
{
    public required string CommentaryId { get; init; }
    public required string SessionId { get; init; }
    public string? TargetDeviceId { get; init; } // null ise F03 Genel Cihaz Öncelik Yorumu, dolu ise F02 Parça Yorumu
    public required int LinkedReportVersion { get; init; }
    public required int AttemptCountAtGeneration { get; init; }
    public required AiProviderKind ProviderUsed { get; init; }
    public required DateTimeOffset GeneratedAtUtc { get; init; }

    public required string FindingSummary { get; init; }
    public required string DailyUsageImpact { get; init; }
    public required string ProbableCause { get; init; }
    public required string PriorityLevel { get; init; }
    public required string NextRecommendedCheck { get; init; }
    public string? FollowUpQuestionAsked { get; init; }
    public string? FollowUpAnswer { get; init; }

    public List<string> GroundedEvidenceIds { get; init; } = new();
    public bool IsStale { get; set; }
    public string? StaleReason { get; set; }
}

/// <summary>
/// F04 — İlandan çıkarılan (ve kullanıcının düzeltebileceği) tekil satıcı iddiası.
/// </summary>
public sealed class SellerListingClaim
{
    public required string ClaimId { get; init; }
    public required string CategoryKey { get; init; } // RAM_GB, STORAGE_GB, CPU_MODEL, GPU_MODEL, DISPLAY_HZ, DISPLAY_RES, BATTERY_HEALTH, OTHER
    public required string ClaimTitleTurkish { get; set; }
    public required string ClaimedValueText { get; set; }
    public double? ClaimedNumericValue { get; set; }
    public required string SourceQuoteFromListing { get; set; }
    public required DateTimeOffset ExtractedAtUtc { get; init; }
}

/// <summary>
/// F05 — Satıcı iddiası, cihazdaki gerçek ölçüm ve karşılaştırma sonucu.
/// İlan farkı hiçbir zaman cihazın donanım sağlık puanını DEĞİŞTİRMEZ!
/// </summary>
public sealed record ListingClaimComparisonItem(
    string ClaimId,
    string CategoryKey,
    string SellerClaimText,
    string SourceQuote,
    string MeasuredHardwareText,
    ListingClaimMatchStatus Status,
    bool IsImportantDiscrepancy,
    string ExplanationTurkish);

public sealed class ListingVerificationSessionRecord
{
    public required string VerificationId { get; init; }
    public required DateTimeOffset VerifiedAtUtc { get; init; }
    public required ListingInputSourceKind InputSourceKind { get; init; }
    public string? SourceReference { get; init; } // URL veya ekran görüntüsü dosya adı (anahtar/gizli veri içermez)
    public List<SellerListingClaim> EditableClaims { get; init; } = new();
    public List<ListingClaimComparisonItem> ComparisonResults { get; init; } = new();
}
