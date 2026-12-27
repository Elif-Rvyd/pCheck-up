using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Application.Interfaces;

public sealed record ComputerSystemHeader(
    string ComputerFingerprint,
    string Manufacturer,
    string Model,
    string? WarningMessage);

public sealed record HardwareBatchUpdate(
    ComputerSystemHeader? SystemHeader,
    HardwareDevice? DiscoveredDevice,
    string? AccessWarning);

// C02 — A1: Etkin aygıt sorunları ve izinli hata geçmişi özeti (tarih aralığı ile)
public sealed record SystemDeviceHealthSnapshot(
    int ProblematicPnpDeviceCount,
    IReadOnlyList<string> ProblematicDevicesSummary,
    int RecentCriticalOrErrorEventCount,
    DateTimeOffset? EventHistoryOldestUtc,
    DateTimeOffset? EventHistoryNewestUtc,
    string MissingHistoryPeriodNote,
    string? AccessRestrictionNote);

// C03 — D1: Diske yazma yapmadan salt okunur disk sağlık bildirimi
public sealed record DiskReadOnlyHealthRecord(
    string Model,
    string? SerialNumber,
    string HealthStatusText,
    string OperationalStatusText,
    bool HasCriticalWarning,
    bool IsReadable,
    string DataSourceDetail,
    string? MissingReason,
    long? TotalBytes = null,
    long? FreeBytes = null);

/// <summary>Çizilen renklerin geri okunup karşılaştırılması. Panelin kendisini değil, ekran kartının ürettiği görüntüyü denetler.</summary>
public sealed record GraphicsRenderCheck(int CheckedPixels, int WrongPixels);

// C03 — B1: Batarya tasarım kapasitesi, son tam dolum kapasitesi ve ayrı anlık şarj yüzdesi
public sealed record BatteryHealthSnapshot(
    bool BatteryPresent,
    int? EstimatedChargeRemainingPercent,
    bool? IsChargingOrOnAc,
    uint? DesignCapacityMilliWattHours,
    uint? FullChargeCapacityMilliWattHours,
    double? WearRatioFullToDesignPercent,
    string DataSourceDetail,
    string? UnreadableReason);

public interface IHardwareInventoryProbe
{
    IAsyncEnumerable<HardwareBatchUpdate> ScanInventoryStreamAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DisplayDescriptor>> GetActiveDisplaysAsync(CancellationToken cancellationToken = default);

    // Faz C (A1, D1, B1) salt okunur sistem probları
    Task<SystemDeviceHealthSnapshot> ProbeSystemDeviceAndErrorHistoryAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DiskReadOnlyHealthRecord>> ProbeReadOnlyDiskHealthAsync(CancellationToken cancellationToken = default);
    Task<BatteryHealthSnapshot> ProbeBatteryCapacityRatioAsync(CancellationToken cancellationToken = default);

    // Faz D (D01, D02, D06, D07) telemetri, ses/kamera ve port keşif probları
    Task<SynchronizedTelemetrySample> ProbeSynchronizedTelemetryAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> DiscoverAudioAndCameraEndpointsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PortCheckEntry>> DiscoverPortsAndConnectionsAsync(CancellationToken cancellationToken = default);

    /// <summary>Bu bilgisayarda bulunmayan parçalar (MissingPart adlarıyla). Emin olunamayan parça listeye girmez.</summary>
    Task<IReadOnlyList<string>> DiscoverMissingPartsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);
}

public interface ISessionRepository
{
    string StorageDirectoryPath { get; }
    Task SaveSessionAtomicallyAsync(InspectionSession session, CancellationToken cancellationToken = default);
    Task ExportRedactedShareableSessionJsonAsync(InspectionSession redactedCopy, string targetJsonPath, CancellationToken cancellationToken = default);
    Task<InspectionSession?> LoadLatestSessionAsync(CancellationToken cancellationToken = default);
    Task<InspectionSession?> LoadSessionByIdAsync(string sessionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InspectionSession>> ListRecentSessionsAsync(int maxCount = 10, CancellationToken cancellationToken = default);
}

public interface IDisplayColorTestEngine
{
    IReadOnlyList<DisplayTestColor> GetStandardFiveColorSequence();
    IReadOnlyList<SupportedTestDescriptor> GetSupportedTestsForDevice(HardwareDevice device);

    DiagnosticAttempt EvaluateAndBuildColorTestAttempt(
        string sessionId,
        HardwareDevice displayDevice,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endedAtUtc,
        IReadOnlyCollection<DisplayTestColor> shownColors,
        IReadOnlyCollection<DisplayTestColor> skippedColors,
        IReadOnlyCollection<RawColorMark> rawMarks,
        IReadOnlyCollection<TimeSeriesSample> stepSamples,
        string? generalObservationNote,
        AttemptExecutionState executionState,
        string? interruptionReason = null);

    // Faz C (A1, D1, B1, İ1, R1, G1, K1) kısa tanılama yöntemleri
    DiagnosticAttempt EvaluateSystemHealthA1(string sessionId, HardwareDevice motherboardDevice, SystemDeviceHealthSnapshot snapshot, DateTimeOffset startedAtUtc);
    DiagnosticAttempt EvaluateDiskHealthD1(string sessionId, HardwareDevice storageDevice, IReadOnlyList<DiskReadOnlyHealthRecord> records, DateTimeOffset startedAtUtc);
    DiagnosticAttempt EvaluateBatteryHealthB1(string sessionId, HardwareDevice powerDevice, BatteryHealthSnapshot snapshot, DateTimeOffset startedAtUtc);
    Task<DiagnosticAttempt> RunCpuMathVerificationI1Async(string sessionId, HardwareDevice cpuDevice, CancellationToken cancellationToken = default);
    Task<DiagnosticAttempt> RunMemoryReadWriteVerificationR1Async(string sessionId, HardwareDevice ramDevice, int megabytesToTest = 64, CancellationToken cancellationToken = default);
    DiagnosticAttempt EvaluateGraphicsSceneG1(
        string sessionId,
        HardwareDevice gpuDevice,
        DisplayDescriptor? activeDisplay,
        double measuredAverageFps,
        bool userConfirmedSmoothScene,
        bool userReportedArtifact,
        bool adapterToDisplayMappingAmbiguous,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endedAtUtc,
        GraphicsRenderCheck? renderCheck = null);
    DiagnosticAttempt EvaluateKeyboardCheckK1(
        string sessionId,
        HardwareDevice keyboardDevice,
        IReadOnlyList<KeyboardKeyCheckResult> keyResults,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endedAtUtc,
        double? reportRateHz = null);
}

public interface IComponentReportGenerator
{
    string BuildTurkishReportPreviewText(
        InspectionSession session,
        HardwareDevice device,
        ComponentEvaluationSummary evaluation,
        IReadOnlyList<DiagnosticAttempt> attempts,
        ComponentReportRecord reportHeader);

    Task ExportComponentReportPdfAtomicallyAsync(
        string targetPdfPath,
        InspectionSession session,
        HardwareDevice device,
        ComponentEvaluationSummary evaluation,
        IReadOnlyList<DiagnosticAttempt> attempts,
        ComponentReportRecord reportHeader,
        CancellationToken cancellationToken = default);

    // C08 — Hızlı Ekspertiz (3-5 dk) Özet Önizleme ve Çevrim Dışı PDF Raporu
    string BuildQuickInspectionPreviewText(InspectionSession session, QuickInspectionSummary summary);

    Task ExportQuickInspectionPdfAtomicallyAsync(
        string targetPdfPath,
        InspectionSession session,
        QuickInspectionSummary summary,
        CancellationToken cancellationToken = default);

    // E04 & E05 — Sürümlü Genel Ekspertiz Raporu (Önizleme + Çevrim Dışı PDF) ve Kıyas Önizlemesi
    string BuildOverallGeneralReportPreviewText(InspectionSession session, OverallGeneralReportRecord generalReport);

    Task ExportOverallGeneralReportPdfAtomicallyAsync(
        string targetPdfPath,
        InspectionSession session,
        OverallGeneralReportRecord generalReport,
        CancellationToken cancellationToken = default);

    string BuildSessionComparisonPreviewText(SessionComparisonReport comparison);
}

public interface IDeepDiagnosticsExecutor
{
    Task<IReadOnlyList<DiagnosticAttempt>> RunControlledComputeAndThermalLoadAsync(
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
        CancellationToken cancellationToken = default);

    Task<DiagnosticAttempt> RunExtendedDiskCheckAsync(
        string sessionId,
        HardwareDevice storageDevice,
        bool hasCriticalDiskWarning,
        bool includeWriteVerificationD3,
        bool separateWriteConsentGranted,
        bool anotherLoadRunning,
        string scratchDirectoryForOptionalWrite,
        CancellationToken cancellationToken = default);

    DiagnosticAttempt EvaluatePhysicalChassisChecklistF1(
        string sessionId,
        HardwareDevice motherboardOrChassisDevice,
        IReadOnlyList<PhysicalChecklistEntry> entries,
        DateTimeOffset startedAtUtc);

    DiagnosticAttempt EvaluateMouseCheckK3(
        string sessionId,
        HardwareDevice pointingDevice,
        MousePrecisionAnalysis analysis,
        DateTimeOffset startedAtUtc);

    IReadOnlyList<DiagnosticAttempt> EvaluateAudioAndCameraM1M2(
        string sessionId,
        HardwareDevice mediaDevice,
        AudioCameraCheckInput input,
        DateTimeOffset startedAtUtc);

    DiagnosticAttempt EvaluatePortsAndConnectivityP1P3(
        string sessionId,
        HardwareDevice motherboardDevice,
        IReadOnlyList<PortCheckEntry> entries,
        DateTimeOffset startedAtUtc);
}
