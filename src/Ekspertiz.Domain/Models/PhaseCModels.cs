using Ekspertiz.Domain.Enums;

namespace Ekspertiz.Domain.Models;

public enum QuickInspectionState
{
    NotStarted,
    Preparation,
    Running,
    PausedAtPartialTimeout300s,
    BlockedByPhysicalHazard,
    CancelledByUser,
    Completed
}

public sealed record QuickStepProgressItem(
    string StepCode,      // C01..C08
    string ControlCode,   // Hazırlık, A1, D1/B1, İ1/R1, G1, E1, K1, Özet
    string Title,
    bool IsCompleted,
    bool IsSkippedOrUnmeasurable,
    FindingOutcome Outcome,
    string SummaryText);

public sealed class QuickInspectionSummary
{
    public required string QuickRunId { get; init; }
    public required string SessionId { get; init; }
    public string RuleVersion { get; init; } = "C-0.3";
    public required DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset? SummaryOpenedAtUtc { get; set; }
    public int ElapsedTotalSeconds { get; set; }
    public int TargetSeconds { get; init; } = 275;
    public int PartialReportDeadlineSeconds { get; init; } = 300;
    public QuickInspectionState State { get; set; } = QuickInspectionState.NotStarted;
    public bool IsPartialAt300Seconds { get; set; }
    public bool BlockedByHazardDeclaration { get; set; }
    public string? HazardDeclarationDetail { get; set; }

    /// <summary>
    /// 8 kısa kontrol üzerinden ön puan (hiç geçerli ölçüm yoksa null).
    /// </summary>
    public int? PreliminaryScoreOutOf100 { get; set; }

    /// <summary>
    /// Cihazın tam ekspertiz ağırlığına (100; masaüstünde pil çıkınca 92) oranla değerlendirilen kapsam yüzdesi.
    /// </summary>
    public int OverallCoveragePercent { get; set; }

    /// <summary>
    /// Yalnızca Faz C'deki uygulanabilir 8 kısa kontrolün tamamlanma oranı.
    /// </summary>
    public int QuickChecklistCompletionPercent { get; set; }

    public List<string> PriorityRisks { get; init; } = new();
    public List<string> RemainingLongAndMissingTests { get; init; } = new();
    public List<QuickStepProgressItem> StepItems { get; init; } = new();
    public string? ExportedQuickPdfPath { get; set; }
}

/// <summary>
/// K1 — Klavye kontrolü için tekil tuş doğrulama durumu.
/// Gizlilik kuralı: Kullanıcının yazdığı metin veya serbest karakter dizisi ASLA saklanmaz!
/// Yalnızca hedef kontrol tuşlarının basma (KeyDown) ve bırakma (KeyUp) durumları tutulur.
/// </summary>
public sealed record KeyboardKeyCheckResult(
    string KeyGroup,
    string KeyLabel,
    int VirtualKeyCode,
    bool KeyDownVerified,
    bool KeyUpVerified,
    bool WasRetriedAsSuspicious,
    bool WasSkippedByUser)
{
    /// <summary>Kullanıcı bastığı hâlde sinyal gelmediğini bildirdi.</summary>
    public bool ReportedDead { get; init; }
    /// <summary>Tek basış iki kez algılanıyor.</summary>
    public bool Bounces { get; init; }
    public bool IsFullyVerified => KeyDownVerified && KeyUpVerified && !Bounces;
}
