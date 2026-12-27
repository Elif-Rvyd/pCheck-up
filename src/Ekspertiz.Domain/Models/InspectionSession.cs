using Ekspertiz.Domain.Enums;

namespace Ekspertiz.Domain.Models;

/// <summary>
/// Kullanıcının tek bir renkte tıkladığı ham işaret.
/// </summary>
public sealed record RawColorMark(
    DisplayTestColor Color,
    int PixelX,
    int PixelY,
    int PanelWidthPx,
    int PanelHeightPx,
    DateTimeOffset MarkedAtUtc)
{
    public double NormalizedX => PanelWidthPx > 0 ? Math.Clamp((double)PixelX / PanelWidthPx, 0d, 1d) : 0d;
    public double NormalizedY => PanelHeightPx > 0 ? Math.Clamp((double)PixelY / PanelHeightPx, 0d, 1d) : 0d;
}

/// <summary>
/// Birleştirilmiş fiziksel ekran noktası gözlemi.
/// Aynı noktaya birden fazla renkte işaret konulursa tek bulgu olarak tutulur.
/// Renk testiyle toplam çalışan piksel sayısı hesaplanmaz veya iddia edilmez.
/// </summary>
public sealed class DisplayPointObservationFinding
{
    public required string FindingId { get; init; }
    public required double NormalizedX { get; set; }
    public required double NormalizedY { get; set; }
    public required int ReferencePixelX { get; set; }
    public required int ReferencePixelY { get; set; }
    public required List<DisplayTestColor> ObservedColors { get; init; }
    public DataSourceKind Source { get; init; } = DataSourceKind.UserObservation;
    public string? UserNote { get; set; }

    public string ObservedColorsTurkish =>
        string.Join(", ", ObservedColors.Select(ToTurkishColorName));

    public static string ToTurkishColorName(DisplayTestColor color) => color switch
    {
        DisplayTestColor.Black => "Siyah",
        DisplayTestColor.White => "Beyaz",
        DisplayTestColor.Red => "Kırmızı",
        DisplayTestColor.Green => "Yeşil",
        DisplayTestColor.Blue => "Mavi",
        _ => color.ToString()
    };
}

public sealed class DiagnosticAttempt
{
    public required string AttemptId { get; init; }
    public required string SessionId { get; init; }
    public required string DeviceId { get; set; }
    public required PersistentHardwareIdentity DeviceIdentitySnapshot { get; init; }
    public required string TestCode { get; init; } // Örn: "E1"
    public required string TestName { get; init; }
    public string RuleVersion { get; init; } = "B-0.2";
    public required DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset? EndedAtUtc { get; set; }
    public AttemptExecutionState ExecutionState { get; set; } = AttemptExecutionState.Running;
    public FindingOutcome Outcome { get; set; } = FindingOutcome.Unmeasurable;
    public DataSourceKind Source { get; init; } = DataSourceKind.UserObservation;
    public string? MeasurementUnit { get; init; }
    public string? ConditionsSummary { get; set; }
    public string? MissingDataReason { get; set; }
    public string? InterruptionReason { get; set; }
    public SafetyStopReason? SafetyStop { get; init; }

    // E1 (Beş Renk Kontrolü) özel alanları
    public int? PanelWidthPx { get; set; }
    public int? PanelHeightPx { get; set; }
    public int? RefreshRateHz { get; set; }
    public List<DisplayTestColor> ShownColors { get; init; } = new();
    public List<DisplayTestColor> SkippedColors { get; init; } = new();
    public List<DisplayPointObservationFinding> DisplayPointFindings { get; init; } = new();
    public string? GeneralObservationNote { get; set; }
    public string? MeasuredValueSummary { get; set; }

    // B04 — Zaman serisi örnekleri (Saat ve birim içerir; eksik örnek null tutulur, sıfıra çevrilmez)
    public List<BenchmarkSeries> Benchmarks { get; init; } = new();
    public List<TimeSeriesSample> TimeSeriesSamples { get; init; } = new();
}

public sealed record SupportedTestDescriptor(
    string TestCode,
    string Title,
    string Description,
    bool IsAvailableInCurrentPhase,
    string? UnavailableReason,
    DataSourceKind PrimaryDataSource,
    double ControlWeight = 10.0,
    int EstimatedDurationSeconds = 45,
    string RequiredAccessoryText = "Ek aksesuar gerekmez",
    string PermissionRequirementText = "Standart kullanıcı yetkisi (ek izin gerekmez)");

public sealed class InspectionSession
{
    public string SchemaVersion { get; init; } = "1.3-PhaseE";
    public required string SessionId { get; init; }
    public required string ComputerFingerprint { get; set; }
    public string ComputerManufacturer { get; set; } = "Taranıyor...";
    public string ComputerModel { get; set; } = "Taranıyor...";
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? LastScannedAtUtc { get; set; }
    public DashboardScanState ScanState { get; set; } = DashboardScanState.Idle;
    public List<string> AccessWarnings { get; init; } = new();
    public List<HardwareDevice> Devices { get; init; } = new();

    /// <summary>Son taramada bu bilgisayarda bulunmayan parçalar (MissingPart adlarıyla).</summary>
    public List<string> MissingParts { get; set; } = new();

    public List<DiagnosticAttempt> Attempts { get; init; } = new();

    // Faz B alanları
    public List<LocalUserAttachment> UserAttachments { get; init; } = new();
    public List<ComponentReportRecord> ComponentReports { get; init; } = new();

    // Faz C hızlı ekspertiz oturum özeti
    public QuickInspectionSummary? LatestQuickInspection { get; set; }

    // Faz E sürümlü genel raporlar (her sürüm sabit korunur)
    public List<OverallGeneralReportRecord> GeneralReports { get; init; } = new();

    // Faz F izinli yapay zekâ yorumları ve ilan karşılaştırma kayıtları (API anahtarı ASLA burada tutulmaz!)
    public List<AiCommentaryRecord> AiCommentaries { get; init; } = new();
    public ListingVerificationSessionRecord? LatestListingVerification { get; set; }
}
