using Ekspertiz.Application.Interfaces;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;

namespace Ekspertiz.Application.Services;

public sealed record SessionSnapshotProgress(
    InspectionSession Session,
    IReadOnlyList<AmbiguousDeviceMatchCandidate> AmbiguousMatches,
    string StatusHeadline,
    string StatusDescription);

public sealed record CompleteDisplayColorTestRequest(
    string DeviceId,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset EndedAtUtc,
    IReadOnlyCollection<DisplayTestColor> ShownColors,
    IReadOnlyCollection<DisplayTestColor> SkippedColors,
    IReadOnlyCollection<RawColorMark> RawMarks,
    string? GeneralObservationNote,
    AttemptExecutionState ExecutionState,
    string? InterruptionReason = null,
    IReadOnlyCollection<TimeSeriesSample>? StepSamples = null);

public sealed record PrerequisiteCheckResult(
    bool CanStart,
    string? BlockingReasonTurkish,
    IReadOnlyList<SupportedTestDescriptor> QueuedControls);

/// <summary>
/// Faz A & B Uygulama Orkestrasyon Katmanı.
/// - B01: Her denemeyi ayrı saklar; son geçerli sonucu ve daha yeni bir kesintiyi ayrı tutar.
/// - B02: Çevrim dışı PDF parça raporu önizleme ve dışa aktarma (dışa aktarma hatasında ölçümleri korur ve yeniden denenebilir tutar).
/// - B03: Tek kontrolü veya parçanın tüm uygun kontrollerini ön koşul denetimiyle sıraya alır, iptal/zaman aşımı/bağlantı kesilmesini ayrı kaydeder.
/// - B04: Zaman serisi ölçümlerini, kullanıcı notlarını ve yerel fotoğraf eklerini (paylaşım dışı tutarak) saklar.
/// - B05: Son geçerli deneme ve kural sürümüyle parça puanı + kapsamı hesaplar.
/// </summary>
public sealed class InspectionCoordinator
{
    private readonly IHardwareInventoryProbe _hardwareProbe;
    private readonly ISessionRepository _sessionRepository;
    private readonly IDisplayColorTestEngine _diagnosticsEngine;
    private readonly IComponentReportGenerator? _reportGenerator;
    private readonly SemaphoreSlim _publishLock = new(1, 1);
    private readonly SemaphoreSlim _stateLock = new(1, 1);

    private CancellationTokenSource? _activeScanCts;
    private long _scanGeneration;

    public InspectionSession? CurrentSession { get; private set; }
    public IReadOnlyList<AmbiguousDeviceMatchCandidate> CurrentAmbiguousMatches { get; private set; } = Array.Empty<AmbiguousDeviceMatchCandidate>();
    public string StorageDirectoryPath => _sessionRepository.StorageDirectoryPath;

    public InspectionCoordinator(
        IHardwareInventoryProbe hardwareProbe,
        ISessionRepository sessionRepository,
        IDisplayColorTestEngine diagnosticsEngine,
        IComponentReportGenerator? reportGenerator = null)
    {
        _hardwareProbe = hardwareProbe;
        _sessionRepository = sessionRepository;
        _diagnosticsEngine = diagnosticsEngine;
        _reportGenerator = reportGenerator;
    }

    public async Task StartOrResumeStartupScanAsync(
        bool forceNewSession,
        IProgress<SessionSnapshotProgress>? progress = null,
        CancellationToken externalToken = default)
    {
        if (IsHeavyLoadCurrentlyRunning) throw new InvalidOperationException("Önce etkin yük testini bitirin.");
        var myGeneration = Interlocked.Increment(ref _scanGeneration);
        _activeScanCts?.Cancel();
        _activeScanCts?.Dispose();
        _activeScanCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        var scanToken = _activeScanCts.Token;

        InspectionSession workingSession;
        bool resumedExisting = false;

        await _stateLock.WaitAsync(scanToken).ConfigureAwait(false);
        try
        {
            var latest = !forceNewSession
                ? await _sessionRepository.LoadLatestSessionAsync(scanToken).ConfigureAwait(false)
                : null;

            if (latest is not null)
            {
                workingSession = latest;
                resumedExisting = true;
            }
            else
            {
                workingSession = CreateSession();
            }

            workingSession.ScanState = DashboardScanState.Scanning;
            workingSession.AccessWarnings.Clear();
            CurrentSession = workingSession;
            CurrentAmbiguousMatches = Array.Empty<AmbiguousDeviceMatchCandidate>();
        }
        finally
        {
            _stateLock.Release();
        }

        ReportIfCurrent(progress, workingSession, Array.Empty<AmbiguousDeviceMatchCandidate>(),
            "Donanımlar taranıyor...",
            "Okunan parçalar bekletilmeden aşağıda anında listelenir.");

        var discoveredDevices = new List<HardwareDevice>();

        try
        {
            await foreach (var update in _hardwareProbe.ScanInventoryStreamAsync(scanToken).ConfigureAwait(false))
            {
                if (myGeneration != Interlocked.Read(ref _scanGeneration) || scanToken.IsCancellationRequested)
                {
                    return;
                }

                await _stateLock.WaitAsync(scanToken).ConfigureAwait(false);
                try
                {
                    if (update.SystemHeader is { } header)
                    {
                        // Bilgi eksik okunduysa kimlik güvenilir değildir; eldeki kayıtla devam edilir.
                        bool known = resumedExisting && workingSession.ComputerFingerprint != "SCANNING";
                        bool reliable = string.IsNullOrWhiteSpace(header.WarningMessage);
                        if (known && reliable && workingSession.ComputerFingerprint != header.ComputerFingerprint)
                        {
                            // Uygulama USB bellekle başka bir bilgisayara taşınmış: önceki bilgisayarın kaydı değiştirilmez.
                            var saved = await _sessionRepository.ListRecentSessionsAsync(SavedSessionSearchLimit, scanToken).ConfigureAwait(false);
                            var own = saved.FirstOrDefault(s => s.ComputerFingerprint == header.ComputerFingerprint);
                            resumedExisting = own is not null;
                            workingSession = own ?? CreateSession();
                            workingSession.ScanState = DashboardScanState.Scanning;
                            workingSession.AccessWarnings.Clear();
                            CurrentSession = workingSession;
                        }
                        if (!known || reliable) workingSession.ComputerFingerprint = header.ComputerFingerprint;
                        workingSession.ComputerManufacturer = update.SystemHeader.Manufacturer;
                        workingSession.ComputerModel = update.SystemHeader.Model;
                        if (!string.IsNullOrWhiteSpace(update.SystemHeader.WarningMessage) &&
                            !workingSession.AccessWarnings.Contains(update.SystemHeader.WarningMessage))
                        {
                            workingSession.AccessWarnings.Add(update.SystemHeader.WarningMessage);
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(update.AccessWarning) &&
                        !workingSession.AccessWarnings.Contains(update.AccessWarning))
                    {
                        workingSession.AccessWarnings.Add(update.AccessWarning);
                    }

                    if (update.DiscoveredDevice is not null)
                    {
                        discoveredDevices.Add(update.DiscoveredDevice);

                        if (!resumedExisting)
                        {
                            workingSession.Devices.Clear();
                            workingSession.Devices.AddRange(discoveredDevices);
                            DeviceIdentityReconciliationRule.ApplyDisambiguatorLabels(workingSession.Devices);
                        }
                    }
                }
                finally
                {
                    _stateLock.Release();
                }

                if (!resumedExisting)
                {
                    ReportIfCurrent(progress, workingSession, Array.Empty<AmbiguousDeviceMatchCandidate>(),
                        "Donanımlar taranıyor...",
                        $"{discoveredDevices.Count} bileşen okundu; tarama devam ediyor...");
                }
            }

            if (myGeneration != Interlocked.Read(ref _scanGeneration) || scanToken.IsCancellationRequested)
            {
                return;
            }

            IReadOnlyList<AmbiguousDeviceMatchCandidate> ambiguous;

            await _stateLock.WaitAsync(scanToken).ConfigureAwait(false);
            try
            {
                workingSession.LastScannedAtUtc = DateTimeOffset.UtcNow;
                workingSession.MissingParts = [.. await _hardwareProbe.DiscoverMissingPartsAsync(scanToken).ConfigureAwait(false)];

                var reconciliation = DeviceIdentityReconciliationRule.ReconcileWithExistingSession(workingSession, discoveredDevices);
                workingSession.Devices.Clear();
                workingSession.Devices.AddRange(reconciliation.Devices);
                ambiguous = reconciliation.AmbiguousMatches;
                CurrentAmbiguousMatches = ambiguous;

                UpdateSessionScanState(workingSession, ambiguous);
                await _sessionRepository.SaveSessionAtomicallyAsync(workingSession, scanToken).ConfigureAwait(false);
            }
            finally
            {
                _stateLock.Release();
            }

            var (headline, desc) = BuildStatusText(workingSession, ambiguous);
            ReportIfCurrent(progress, workingSession, ambiguous, headline, desc);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (myGeneration != Interlocked.Read(ref _scanGeneration))
            {
                return;
            }

            workingSession.ScanState = DashboardScanState.Error;
            if (!workingSession.AccessWarnings.Contains(ex.Message))
            {
                workingSession.AccessWarnings.Add(ex.Message);
            }

            ReportIfCurrent(progress, workingSession, CurrentAmbiguousMatches,
                "Tarama sırasında yerel bir hata oluştu.",
                $"Önceki geçerli kayıtlarınız korundu. Ayrıntı: {ex.Message}");
        }
    }

    private static InspectionSession CreateSession() => new()
    {
        SessionId = $"SES-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}",
        ComputerFingerprint = "SCANNING",
        CreatedAtUtc = DateTimeOffset.UtcNow,
        ScanState = DashboardScanState.Scanning
    };

    public async Task RescanCurrentSessionAsync(
        IProgress<SessionSnapshotProgress>? progress = null,
        CancellationToken externalToken = default)
    {
        if (CurrentSession is null)
        {
            await StartOrResumeStartupScanAsync(forceNewSession: true, progress, externalToken).ConfigureAwait(false);
            return;
        }

        if (IsHeavyLoadCurrentlyRunning) throw new InvalidOperationException("Önce etkin yük testini bitirin.");
        var myGeneration = Interlocked.Increment(ref _scanGeneration);
        _activeScanCts?.Cancel();
        _activeScanCts?.Dispose();
        _activeScanCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        var scanToken = _activeScanCts.Token;

        var session = CurrentSession;
        session.ScanState = DashboardScanState.Scanning;
        session.AccessWarnings.Clear();

        ReportIfCurrent(progress, session, CurrentAmbiguousMatches,
            "Donanımlar yeniden taranıyor...",
            "Takılı veya çıkarılmış aygıtlar güncelleniyor.");

        var discovered = new List<HardwareDevice>();

        try
        {
            await foreach (var update in _hardwareProbe.ScanInventoryStreamAsync(scanToken).ConfigureAwait(false))
            {
                if (myGeneration != Interlocked.Read(ref _scanGeneration) || scanToken.IsCancellationRequested)
                {
                    return;
                }

                if (update.SystemHeader is not null)
                {
                    session.ComputerManufacturer = update.SystemHeader.Manufacturer;
                    session.ComputerModel = update.SystemHeader.Model;
                }

                if (!string.IsNullOrWhiteSpace(update.AccessWarning) &&
                    !session.AccessWarnings.Contains(update.AccessWarning))
                {
                    session.AccessWarnings.Add(update.AccessWarning);
                }

                if (update.DiscoveredDevice is not null)
                {
                    discovered.Add(update.DiscoveredDevice);
                }
            }

            if (myGeneration != Interlocked.Read(ref _scanGeneration) || scanToken.IsCancellationRequested)
            {
                return;
            }

            IReadOnlyList<AmbiguousDeviceMatchCandidate> ambiguous;
            await _stateLock.WaitAsync(scanToken).ConfigureAwait(false);
            try
            {
                session.LastScannedAtUtc = DateTimeOffset.UtcNow;
                session.MissingParts = [.. await _hardwareProbe.DiscoverMissingPartsAsync(scanToken).ConfigureAwait(false)];
                var reconciliation = DeviceIdentityReconciliationRule.ReconcileWithExistingSession(session, discovered);
                session.Devices.Clear();
                session.Devices.AddRange(reconciliation.Devices);
                ambiguous = reconciliation.AmbiguousMatches;
                CurrentAmbiguousMatches = ambiguous;

                UpdateSessionScanState(session, ambiguous);
                await _sessionRepository.SaveSessionAtomicallyAsync(session, scanToken).ConfigureAwait(false);
            }
            finally
            {
                _stateLock.Release();
            }

            var (headline, desc) = BuildStatusText(session, ambiguous);
            ReportIfCurrent(progress, session, ambiguous, headline, desc);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            session.ScanState = DashboardScanState.Error;
            ReportIfCurrent(progress, session, CurrentAmbiguousMatches,
                "Yeniden tarama sırasında hata oluştu.",
                $"Önceki geçerli kayıtlar korundu. Ayrıntı: {ex.Message}");
        }
    }

    /// <summary>
    /// B03 — Ön koşulları denetler ve seçilen tek kontrolü veya tüm uygun kontrolleri sıraya alır.
    /// </summary>
    public PrerequisiteCheckResult CheckPrerequisitesAndBuildQueue(
        HardwareDevice device,
        string? singleTestCode = null)
    {
        if (device.ConnectionStatus != DeviceConnectionStatus.Connected)
        {
            return new PrerequisiteCheckResult(
                CanStart: false,
                BlockingReasonTurkish: "Aygıtın bağlantısı kesilmiş görünüyor. Lütfen bağlantıyı kontrol edip 'Yeniden Tara' yapın.",
                QueuedControls: Array.Empty<SupportedTestDescriptor>());
        }

        if (device.TestStatus == DeviceTestStatus.AmbiguousPendingConfirmation)
        {
            return new PrerequisiteCheckResult(
                CanStart: false,
                BlockingReasonTurkish: "Bu parçada belirsiz eşleşme onayı bekliyor. Önce önceki kaydın bu parçaya ait olup olmadığını doğrulayın.",
                QueuedControls: Array.Empty<SupportedTestDescriptor>());
        }

        var allDefined = _diagnosticsEngine.GetSupportedTestsForDevice(device);
        var candidates = string.IsNullOrWhiteSpace(singleTestCode)
            ? allDefined.Where(t => t.IsAvailableInCurrentPhase).ToList()
            : allDefined.Where(t => string.Equals(t.TestCode, singleTestCode, StringComparison.OrdinalIgnoreCase) && t.IsAvailableInCurrentPhase).ToList();

        if (candidates.Count == 0)
        {
            return new PrerequisiteCheckResult(
                CanStart: false,
                BlockingReasonTurkish: "Bu parça için mevcut aşamada çalıştırılabilecek hazır kontrol bulunmuyor.",
                QueuedControls: Array.Empty<SupportedTestDescriptor>());
        }

        return new PrerequisiteCheckResult(CanStart: true, BlockingReasonTurkish: null, QueuedControls: candidates);
    }

    public IReadOnlyList<SupportedTestDescriptor> GetSupportedTestsForDevice(HardwareDevice device) =>
        _diagnosticsEngine.GetSupportedTestsForDevice(device);

    public IReadOnlyList<DisplayTestColor> GetStandardFiveColors() =>
        _diagnosticsEngine.GetStandardFiveColorSequence();

    public IReadOnlyList<DiagnosticAttempt> GetAttemptsForDevice(string deviceId)
    {
        if (CurrentSession is null)
        {
            return Array.Empty<DiagnosticAttempt>();
        }

        return CurrentSession.Attempts
            .Where(a => a.DeviceId == deviceId)
            .OrderByDescending(a => a.StartedAtUtc)
            .ToList();
    }

    /// <summary>
    /// B05 — Seçili parçanın son geçerli denemelerine göre puanını, kapsam yüzdesini ve gerekçelerini hesaplar.
    /// </summary>
    public ComponentEvaluationSummary EvaluateComponent(HardwareDevice device)
    {
        var controls = _diagnosticsEngine.GetSupportedTestsForDevice(device);
        var attempts = GetAttemptsForDevice(device.DeviceId);
        return ComponentScoringRule.EvaluateDevice(device, controls, attempts);
    }

    public async Task<DiagnosticAttempt> RecordDisplayColorTestAsync(
        CompleteDisplayColorTestRequest request,
        CancellationToken cancellationToken = default)
    {
        if (CurrentSession is null)
        {
            throw new InvalidOperationException("Aktif bir test oturumu bulunamadı.");
        }

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var device = CurrentSession.Devices.FirstOrDefault(d => d.DeviceId == request.DeviceId)
                         ?? throw new InvalidOperationException("Seçilen ekran aygıtı oturumda bulunamadı.");

            var attempt = _diagnosticsEngine.EvaluateAndBuildColorTestAttempt(
                CurrentSession.SessionId,
                device,
                request.StartedAtUtc,
                request.EndedAtUtc,
                request.ShownColors,
                request.SkippedColors,
                request.RawMarks,
                request.StepSamples ?? Array.Empty<TimeSeriesSample>(),
                request.GeneralObservationNote,
                request.ExecutionState,
                request.InterruptionReason);

            CurrentSession.Attempts.Add(attempt);
            DeviceIdentityReconciliationRule.UpdateDeviceTestStatusFromAttempts(device, CurrentSession.Attempts);

            await _sessionRepository.SaveSessionAtomicallyAsync(CurrentSession, cancellationToken).ConfigureAwait(false);
            return attempt;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>
    /// B04 — Kullanıcı notu ve/veya yerel fotoğraf ekini kaydeder. Kişisel ekler varsayılan olarak PDF paylaşım kopyası dışında tutulur.
    /// </summary>
    public async Task<LocalUserAttachment> AddUserNoteOrPhotoAsync(
        string deviceId,
        string? userNote,
        string? localPhotoFilePath,
        bool excludeFromSharedReport = true,
        CancellationToken cancellationToken = default)
    {
        if (CurrentSession is null)
        {
            throw new InvalidOperationException("Aktif oturum bulunamadı.");
        }

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var latestValidAttemptId = CurrentSession.Attempts
                .Where(a => a.DeviceId == deviceId && a.ExecutionState == AttemptExecutionState.Completed)
                .OrderByDescending(a => a.StartedAtUtc)
                .Select(a => a.AttemptId)
                .FirstOrDefault();

            var attachment = new LocalUserAttachment
            {
                AttachmentId = $"NOTE-{DateTimeOffset.UtcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}",
                DeviceId = deviceId,
                AttemptId = latestValidAttemptId,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                UserNote = string.IsNullOrWhiteSpace(userNote) ? null : userNote.Trim(),
                LocalPhotoFilePath = string.IsNullOrWhiteSpace(localPhotoFilePath) ? null : localPhotoFilePath.Trim(),
                ExcludeFromSharedReport = excludeFromSharedReport
            };

            CurrentSession.UserAttachments.Add(attachment);
            await _sessionRepository.SaveSessionAtomicallyAsync(CurrentSession, cancellationToken).ConfigureAwait(false);
            return attachment;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public IReadOnlyList<LocalUserAttachment> GetAttachmentsForDevice(string deviceId)
    {
        if (CurrentSession is null)
        {
            return Array.Empty<LocalUserAttachment>();
        }

        return CurrentSession.UserAttachments
            .Where(a => a.DeviceId == deviceId)
            .OrderByDescending(a => a.CreatedAtUtc)
            .ToList();
    }

    /// <summary>
    /// B02 — Parça Raporu önizlemesini oluşturur (henüz diske PDF yazmadan ekranda incelemek için).
    /// </summary>
    public (ComponentReportRecord Header, string PreviewText) BuildComponentReportPreview(HardwareDevice device)
    {
        if (CurrentSession is null)
        {
            throw new InvalidOperationException("Aktif oturum yok.");
        }

        var evaluation = EvaluateComponent(device);
        var attempts = GetAttemptsForDevice(device.DeviceId);
        var header = CreateNextReportRecord(CurrentSession, device, evaluation, attempts);

        var preview = _reportGenerator is not null
            ? _reportGenerator.BuildTurkishReportPreviewText(CurrentSession, device, evaluation, attempts, header)
            : $"Parça Raporu: {device.DisplayTitle} | Puan: {(evaluation.ScoreOutOf100?.ToString() ?? "Ölçüm Yok")} | Kapsam: %{evaluation.CoveragePercent}";

        return (header, preview);
    }

    /// <summary>
    /// B02 & Kabul Kriteri 3 — Çevrim dışı PDF parça raporunu kaydeder ve oturuma rapor sürümünü işler.
    /// Dışa aktarma hatasında (ör. kilitli dosya, erişim reddi, geçersiz yol) mevcut oturumdaki tüm ölçümler korunur ve işlem yeniden denenebilir!
    /// </summary>
    public async Task<ComponentReportRecord> ExportComponentReportPdfAsync(
        HardwareDevice device,
        string? customTargetPdfPath = null,
        CancellationToken cancellationToken = default)
    {
        if (CurrentSession is null)
        {
            throw new InvalidOperationException("Aktif oturum bulunamadı.");
        }

        if (_reportGenerator is null)
        {
            throw new InvalidOperationException("PDF rapor üretici servisi yapılandırılmamış.");
        }

        var evaluation = EvaluateComponent(device);
        var attempts = GetAttemptsForDevice(device.DeviceId);
        var reportHeader = CreateNextReportRecord(CurrentSession, device, evaluation, attempts);

        var reportsDir = Path.Combine(StorageDirectoryPath, "Reports");
        if (customTargetPdfPath is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(customTargetPdfPath);

        var targetPdfPath = !string.IsNullOrWhiteSpace(customTargetPdfPath)
            ? customTargetPdfPath
            : Path.Combine(reportsDir, $"{reportHeader.ReportNumber}_v{reportHeader.VersionNumber}.pdf");

        // Önce PDF üretmeyi dene. Hata olursa CurrentSession.ComponentReports içine bozuk kayıt eklenmez ve ölçümler %100 korunur!
        await _reportGenerator.ExportComponentReportPdfAtomicallyAsync(
            targetPdfPath,
            CurrentSession,
            device,
            evaluation,
            attempts,
            reportHeader,
            cancellationToken).ConfigureAwait(false);

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            reportHeader.ExportedPdfFilePath = targetPdfPath;
            CurrentSession.ComponentReports.Add(reportHeader);
            await _sessionRepository.SaveSessionAtomicallyAsync(CurrentSession, cancellationToken).ConfigureAwait(false);
            return reportHeader;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public IReadOnlyList<ComponentReportRecord> GetReportsForDevice(string deviceId)
    {
        if (CurrentSession is null)
        {
            return Array.Empty<ComponentReportRecord>();
        }

        return CurrentSession.ComponentReports
            .Where(r => r.DeviceId == deviceId)
            .OrderByDescending(r => r.VersionNumber)
            .ToList();
    }

    // =========================================================================
    // FAZ C — SATICI YANINDA 3-5 DAKİKALIK HIZLI EKSPERTİZ (C01 - C08)
    // =========================================================================

    private string? _activeQuickRunId;
    private DateTimeOffset? _activeQuickStartedAtUtc;
    private int _accumulatedQuickSecondsBeforeResume;

    /// <summary>
    /// C01 — Hızlı Ekspertiz hazırlık ve güvenlik kontrolü.
    /// Tehlike beyanında (şişmiş batarya, yanık kokusu, sıvı teması, açıkta kablo vb.) testi KESİNLİKLE engeller!
    /// </summary>
    public async Task<QuickInspectionSummary> StartOrResumeQuickInspectionAsync(
        bool visiblePhysicalHazardDeclared,
        string? hazardNote = null,
        bool resumeFromPartial = false,
        CancellationToken cancellationToken = default)
    {
        if (CurrentSession is null)
        {
            throw new InvalidOperationException("Önce donanım taramasının başlamış olması gerekir.");
        }

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;

            if (visiblePhysicalHazardDeclared)
            {
                var blockedSummary = new QuickInspectionSummary
                {
                    QuickRunId = $"QRK-BLOCKED-{now:HHmmss}",
                    SessionId = CurrentSession.SessionId,
                    StartedAtUtc = now,
                    SummaryOpenedAtUtc = now,
                    ElapsedTotalSeconds = 0,
                    State = QuickInspectionState.BlockedByPhysicalHazard,
                    BlockedByHazardDeclaration = true,
                    HazardDeclarationDetail = string.IsNullOrWhiteSpace(hazardNote)
                        ? "Görünür fiziksel tehlike (şişmiş pil / sıvı teması / aşırı ısınma veya koku) beyan edildiği için güvenlik kuralı gereği testler engellendi."
                        : hazardNote.Trim()
                };
                blockedSummary.PriorityRisks.Add($"Güvenlik: {blockedSummary.HazardDeclarationDetail}");
                CurrentSession.LatestQuickInspection = blockedSummary;
                await _sessionRepository.SaveSessionAtomicallyAsync(CurrentSession, cancellationToken).ConfigureAwait(false);
                return blockedSummary;
            }

            if (resumeFromPartial && CurrentSession.LatestQuickInspection is not null)
            {
                _activeQuickRunId = CurrentSession.LatestQuickInspection.QuickRunId;
                _accumulatedQuickSecondsBeforeResume = CurrentSession.LatestQuickInspection.ElapsedTotalSeconds;
                _activeQuickStartedAtUtc = now;
                CurrentSession.LatestQuickInspection.State = QuickInspectionState.Running;
                return CurrentSession.LatestQuickInspection;
            }

            _activeQuickRunId = $"QRK-{now:HHmmss}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
            _accumulatedQuickSecondsBeforeResume = 0;
            _activeQuickStartedAtUtc = now;

            var initial = new QuickInspectionSummary
            {
                QuickRunId = _activeQuickRunId,
                SessionId = CurrentSession.SessionId,
                StartedAtUtc = now,
                State = QuickInspectionState.Running
            };

            CurrentSession.LatestQuickInspection = initial;
            await _sessionRepository.SaveSessionAtomicallyAsync(CurrentSession, cancellationToken).ConfigureAwait(false);
            return initial;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public int GetQuickInspectionElapsedSeconds()
    {
        if (!_activeQuickStartedAtUtc.HasValue)
        {
            return CurrentSession?.LatestQuickInspection?.ElapsedTotalSeconds ?? 0;
        }

        var delta = (int)Math.Max(0, (DateTimeOffset.UtcNow - _activeQuickStartedAtUtc.Value).TotalSeconds);
        return _accumulatedQuickSecondsBeforeResume + delta;
    }

    private static HardwareDevice? ValidateTarget(InspectionSession session, HardwareDevice? target,
        HardwareCategory category)
    {
        if (target is null) return null;
        if (!session.Devices.Contains(target) || target.Category != category ||
            target.ConnectionStatus != DeviceConnectionStatus.Connected)
            throw new InvalidOperationException("Seçilen aygıt bu oturumda kullanılamıyor.");
        return target;
    }

    public async Task<DiagnosticAttempt> RunDeviceCheckAsync(HardwareDevice device,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _activeHeavyLoadFlag, 1, 0) != 0)
            throw new InvalidOperationException("Devam eden testi bekleyin.");
        try
        {
            var session = CurrentSession ?? throw new InvalidOperationException("Oturum bulunamadı.");
            if (!session.Devices.Contains(device) || device.ConnectionStatus != DeviceConnectionStatus.Connected)
                throw new InvalidOperationException("Aygıt bağlı değil. Yeniden tarayın.");

            var id = session.SessionId;
            var started = DateTimeOffset.UtcNow;
            var result = device.Category switch
            {
                HardwareCategory.Motherboard => _diagnosticsEngine.EvaluateSystemHealthA1(id, device,
                    await _hardwareProbe.ProbeSystemDeviceAndErrorHistoryAsync(cancellationToken).ConfigureAwait(false), started),
                HardwareCategory.Storage => _diagnosticsEngine.EvaluateDiskHealthD1(id, device,
                    await _hardwareProbe.ProbeReadOnlyDiskHealthAsync(cancellationToken).ConfigureAwait(false), started),
                HardwareCategory.PowerAndBattery => _diagnosticsEngine.EvaluateBatteryHealthB1(id, device,
                    await _hardwareProbe.ProbeBatteryCapacityRatioAsync(cancellationToken).ConfigureAwait(false), started),
                HardwareCategory.Processor => await _diagnosticsEngine.RunCpuMathVerificationI1Async(
                    id, device, cancellationToken).ConfigureAwait(false),
                HardwareCategory.Memory => await _diagnosticsEngine.RunMemoryReadWriteVerificationR1Async(
                    id, device, 64, cancellationToken).ConfigureAwait(false),
                _ => throw new NotSupportedException("Bu aygıt için etkileşimli test gerekiyor.")
            };
            await AppendAttemptAndSaveAsync(device, result, cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally { Interlocked.Exchange(ref _activeHeavyLoadFlag, 0); }
    }

    /// <summary>
    /// C02 (A1), C03 (D1 + B1) ve C04 (İ1 + R1) otomatik adımlarını sırayla çalıştırır.
    /// Daha önce aynı oturumda tamamlanmış geçerli deneme varsa ve skipAlreadyCompleted=true ise onu korur (Kabul Kriteri 2: Devam edildiğinde tamamlanan testler korunur!).
    /// </summary>
    public async Task RunQuickAutomatedStepsC02ToC04Async(
        bool skipAlreadyCompleted,
        IProgress<string>? stepStatusProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _activeHeavyLoadFlag, 1, 0) != 0)
            throw new InvalidOperationException("Önce devam eden performans testini tamamlayın.");
        try
        {
            if (CurrentSession is null)
            {
                throw new InvalidOperationException("Aktif oturum bulunamadı.");
            }

            // C02 — A1: Anakart ve etkin aygıt uyarıları + hata geçmişi
            if (!skipAlreadyCompleted || !HasValidCompletedAttempt("A1"))
            {
                stepStatusProgress?.Report("C02 (A1): Anakart, etkin aygıt uyarıları ve izinli hata geçmişi taranıyor...");
                var mb = CurrentSession.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Motherboard)
                         ?? CurrentSession.Devices.First();
                var started = DateTimeOffset.UtcNow;
                var snap = await _hardwareProbe.ProbeSystemDeviceAndErrorHistoryAsync(cancellationToken).ConfigureAwait(false);
                var attA1 = _diagnosticsEngine.EvaluateSystemHealthA1(CurrentSession.SessionId, mb, snap, started);
                await AppendAttemptAndSaveAsync(mb, attA1, cancellationToken).ConfigureAwait(false);
            }

            // C03 — D1: Salt okunur disk sağlık bildirimi (Diske yazma yapılmaz!)
            if (!skipAlreadyCompleted || !HasValidCompletedAttempt("D1"))
            {
                stepStatusProgress?.Report("C03 (D1): Fiziksel disk sağlık bildirimleri salt okunur okunuyor (diske yazılmaz)...");
                var diskRecords = await _hardwareProbe.ProbeReadOnlyDiskHealthAsync(cancellationToken).ConfigureAwait(false);
                var storageDevices = CurrentSession.Devices.Where(d => d.Category == HardwareCategory.Storage).ToList();
                if (storageDevices.Count == 0 && CurrentSession.Devices.Count > 0)
                {
                    storageDevices.Add(CurrentSession.Devices[0]);
                }

                foreach (var diskDev in storageDevices)
                {
                    var attD1 = _diagnosticsEngine.EvaluateDiskHealthD1(CurrentSession.SessionId, diskDev, diskRecords, DateTimeOffset.UtcNow);
                    await AppendAttemptAndSaveAsync(diskDev, attD1, cancellationToken).ConfigureAwait(false);
                }
            }

            // C03 — B1: Batarya tasarım / tam dolum kapasite oranı ve anlık şarj ayrımı
            if (!skipAlreadyCompleted || !HasValidCompletedAttempt("B1"))
            {
                stepStatusProgress?.Report("C03 (B1): Batarya kapasite oranı ve güç durumu kontrol ediliyor...");
                var batSnap = await _hardwareProbe.ProbeBatteryCapacityRatioAsync(cancellationToken).ConfigureAwait(false);
                var pwrDev = CurrentSession.Devices.FirstOrDefault(d => d.Category == HardwareCategory.PowerAndBattery)
                             ?? CurrentSession.Devices.First();
                var attB1 = _diagnosticsEngine.EvaluateBatteryHealthB1(CurrentSession.SessionId, pwrDev, batSnap, DateTimeOffset.UtcNow);
                await AppendAttemptAndSaveAsync(pwrDev, attB1, cancellationToken).ConfigureAwait(false);
            }

            // C04 — İ1: Kısa işlemci hesap doğrulaması
            if (!skipAlreadyCompleted || !HasValidCompletedAttempt("İ1"))
            {
                stepStatusProgress?.Report("C04 (İ1): İşlemci çok çekirdekli matematiksel doğruluk kontrolü çalışıyor...");
                var cpuDev = CurrentSession.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Processor)
                             ?? CurrentSession.Devices.First();
                var attI1 = await _diagnosticsEngine.RunCpuMathVerificationI1Async(CurrentSession.SessionId, cpuDev, cancellationToken)
                    .ConfigureAwait(false);
                await AppendAttemptAndSaveAsync(cpuDev, attI1, cancellationToken).ConfigureAwait(false);
            }

            // C04 — R1: Güvenli bellek alanında yazma ve geri okuma (64 MB)
            if (!skipAlreadyCompleted || !HasValidCompletedAttempt("R1"))
            {
                stepStatusProgress?.Report("C04 (R1): Güvenli 64 MB bellek alanında yazma ve geri okuma doğrulanıyor...");
                var ramDev = CurrentSession.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Memory)
                             ?? CurrentSession.Devices.First();
                var attR1 = await _diagnosticsEngine.RunMemoryReadWriteVerificationR1Async(CurrentSession.SessionId, ramDev, 64, cancellationToken)
                    .ConfigureAwait(false);
                await AppendAttemptAndSaveAsync(ramDev, attR1, cancellationToken).ConfigureAwait(false);
            }
        }
        finally { Interlocked.Exchange(ref _activeHeavyLoadFlag, 0); }
    }

    /// <summary>
    /// C05 — G1: Hafif grafik sahnesi sonucunu kaydeder.
    /// </summary>
    public async Task<DiagnosticAttempt> RecordGraphicsQuickCheckG1Async(
        double measuredAverageFps,
        bool userConfirmedSmooth,
        bool userReportedArtifact,
        DateTimeOffset startedAtUtc,
        CancellationToken cancellationToken = default,
        BenchmarkSeries? frameTimes = null,
        HardwareDevice? selectedDevice = null,
        GraphicsRenderCheck? renderCheck = null)
    {
        if (CurrentSession is null)
        {
            throw new InvalidOperationException("Aktif oturum bulunamadı.");
        }

        var gpus = CurrentSession.Devices.Where(d => d.Category == HardwareCategory.Graphics && d.ConnectionStatus == DeviceConnectionStatus.Connected).ToList();
        var primaryGpu = ValidateTarget(CurrentSession, selectedDevice, HardwareCategory.Graphics)
            ?? gpus.FirstOrDefault() ?? CurrentSession.Devices.First();
        var primaryDisplay = CurrentSession.Devices
            .Where(d => d.Category == HardwareCategory.Display && d.DisplayInfo is not null)
            .Select(d => d.DisplayInfo)
            .FirstOrDefault(di => di!.IsPrimary)
            ?? CurrentSession.Devices.FirstOrDefault(d => d.DisplayInfo is not null)?.DisplayInfo;

        var isAmbiguousMultiGpu = gpus.Count > 1;
        var attG1 = _diagnosticsEngine.EvaluateGraphicsSceneG1(
            CurrentSession.SessionId,
            primaryGpu,
            primaryDisplay,
            measuredAverageFps,
            userConfirmedSmooth,
            userReportedArtifact,
            isAmbiguousMultiGpu,
            startedAtUtc,
            DateTimeOffset.UtcNow,
            renderCheck);

        if (frameTimes != null && (userConfirmedSmooth || userReportedArtifact))
        {
            attG1.Benchmarks.Add(frameTimes);
            attG1.MeasuredValueSummary += $" {frameTimes.Describe()} • P99 {BenchmarkSeries.Percentile(frameTimes.Samples, .99):0.00} ms.";
        }
        await AppendAttemptAndSaveAsync(primaryGpu, attG1, cancellationToken).ConfigureAwait(false);
        return attG1;
    }

    /// <summary>
    /// C07 — K1: Klavye basma ve bırakma sonucunu kaydeder (yazılan metin kesinlikle alınmaz ve saklanmaz!).
    /// </summary>
    public async Task<DiagnosticAttempt> RecordKeyboardQuickCheckK1Async(
        IReadOnlyList<KeyboardKeyCheckResult> keyResults,
        DateTimeOffset startedAtUtc,
        CancellationToken cancellationToken = default,
        HardwareDevice? selectedDevice = null,
        double? reportRateHz = null)
    {
        if (CurrentSession is null)
        {
            throw new InvalidOperationException("Aktif oturum bulunamadı.");
        }

        var kbDev = ValidateTarget(CurrentSession, selectedDevice, HardwareCategory.Peripheral)
            ?? CurrentSession.Devices.FirstOrDefault(d =>
                        d.Category == HardwareCategory.Peripheral &&
                        (d.Model.Contains("Keyboard", StringComparison.OrdinalIgnoreCase) ||
                         d.Model.Contains("Klavye", StringComparison.OrdinalIgnoreCase) ||
                         d.CapacityOrSpec == "Klavye"))
                    ?? CurrentSession.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Peripheral)
                    ?? CurrentSession.Devices.First();

        var attK1 = _diagnosticsEngine.EvaluateKeyboardCheckK1(
            CurrentSession.SessionId,
            kbDev,
            keyResults,
            startedAtUtc,
            DateTimeOffset.UtcNow,
            reportRateHz);

        await AppendAttemptAndSaveAsync(kbDev, attK1, cancellationToken).ConfigureAwait(false);
        return attK1;
    }

    /// <summary>
    /// G2 — Ağır grafik testini aynı anda başka yük çalışmayacak şekilde yürütür ve kaydeder.
    /// Kullanıcı sonuç çıkmadan durdurursa deneme null döner ve kayıt oluşmaz.
    /// </summary>
    public async Task<(GpuLoadTest Test, DiagnosticAttempt? Attempt)> RunGpuLoadG2Async(HardwareDevice card,
        Func<LoadSafetyPolicy, Func<CancellationToken, Task<SynchronizedTelemetrySample>>, CancellationToken, Task<GpuLoadTest>> run,
        CancellationToken cancellationToken = default)
    {
        var session = CurrentSession ?? throw new InvalidOperationException("Aktif oturum bulunamadı.");
        if (session.LatestQuickInspection?.BlockedByHazardDeclaration == true)
            throw new InvalidOperationException("Fiziksel risk bildirilen oturumda yük başlatılamaz.");
        if (Interlocked.CompareExchange(ref _activeHeavyLoadFlag, 1, 0) != 0)
            throw new InvalidOperationException("Başka bir ağır test çalışıyor. Önce onun bitmesini bekleyin.");
        try
        {
            var device = ValidateTarget(session, card, HardwareCategory.Graphics) ?? card;
            var startedAt = DateTimeOffset.UtcNow;
            GpuLoadTest test;
            if (await HasCriticalDiskWarningInSessionOrLiveAsync(cancellationToken).ConfigureAwait(false))
                test = new GpuLoadTest { Stop = SafetyStopReason.CriticalDiskHealthWarning, StopMessage = "Disk kritik uyarı verdiği için ağır test başlatılmadı." };
            else
                test = await run(new LoadSafetyPolicy(), _hardwareProbe.ProbeSynchronizedTelemetryAsync, cancellationToken).ConfigureAwait(false);
            if (test.Stop == SafetyStopReason.UserCancelled && !test.HasResult) return (test, null);
            if (CurrentSession != session) throw new InvalidOperationException("Oturum değişti. Ölçüm yeni oturuma eklenmedi.");
            var attempt = test.ToAttempt(session.SessionId, device, startedAt, DateTimeOffset.UtcNow);
            await AppendAttemptAndSaveAsync(device, attempt, CancellationToken.None).ConfigureAwait(false);
            return (test, attempt);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (new GpuLoadTest { Stop = SafetyStopReason.UserCancelled }, null);
        }
        finally { Interlocked.Exchange(ref _activeHeavyLoadFlag, 0); }
    }

    /// <summary>W1 — Wi-Fi ölçümünü kaydeder.</summary>
    public async Task<DiagnosticAttempt> RecordWifiW1Async(WifiRunTest test, HardwareDevice adapter, DateTimeOffset startedAtUtc)
    {
        if (CurrentSession is null) throw new InvalidOperationException("Aktif oturum bulunamadı.");
        var device = ValidateTarget(CurrentSession, adapter, HardwareCategory.Peripheral) ?? adapter;
        var attempt = test.ToAttempt(CurrentSession.SessionId, device, startedAtUtc, DateTimeOffset.UtcNow);
        await AppendAttemptAndSaveAsync(device, attempt, CancellationToken.None).ConfigureAwait(false);
        return attempt;
    }

    /// <summary>B2 — Pil süresi ölçümünü kaydeder.</summary>
    public async Task<DiagnosticAttempt> RecordBatteryRunB2Async(BatteryRunTest test, HardwareDevice battery, DateTimeOffset startedAtUtc)
    {
        if (CurrentSession is null) throw new InvalidOperationException("Aktif oturum bulunamadı.");
        var device = ValidateTarget(CurrentSession, battery, HardwareCategory.PowerAndBattery) ?? battery;
        var health = ExpectedResultRule.SelectAttempt(CurrentSession.Attempts.Where(a => a.DeviceId == device.DeviceId), "B1")?
            .TimeSeriesSamples.LastOrDefault(s => s.MetricName == "Tam Dolum / Tasarım Oranı")?.Value;
        var attempt = test.ToAttempt(CurrentSession.SessionId, device, startedAtUtc, DateTimeOffset.UtcNow, health);
        await AppendAttemptAndSaveAsync(device, attempt, CancellationToken.None).ConfigureAwait(false);
        return attempt;
    }

    /// <summary>
    /// C08 — Sekiz kısa kontrolün geçerli sonuçlarını toplar; kullanıcı beklemeleri dahil geçen süreyi kaydeder.
    /// 300. saniyede bitmemiş oturum için otomatik olarak isPartialAt300s=true ile kısmi özet üretir. Yapay zekâyı beklemez.
    /// </summary>
    public async Task<QuickInspectionSummary> FinalizeOrOpenQuickSummaryAsync(
        bool isPartialAt300s,
        bool wasCancelledByUser = false,
        int? overrideElapsedSecondsForTesting = null,
        CancellationToken cancellationToken = default)
    {
        if (CurrentSession is null)
        {
            throw new InvalidOperationException("Aktif oturum bulunamadı.");
        }

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var elapsed = overrideElapsedSecondsForTesting ?? GetQuickInspectionElapsedSeconds();
            var runId = _activeQuickRunId
                        ?? CurrentSession.LatestQuickInspection?.QuickRunId
                        ?? $"QRK-{now:HHmmss}";
            var startedAt = CurrentSession.LatestQuickInspection?.StartedAtUtc ?? _activeQuickStartedAtUtc ?? now;

            // Sayaç duraklatılır (devam edilirse kaldığı saniyeden devam eder)
            _accumulatedQuickSecondsBeforeResume = elapsed;
            _activeQuickStartedAtUtc = null;

            var summary = QuickInspectionScoringRule.ComputeSummary(
                CurrentSession,
                runId,
                startedAt,
                now,
                elapsed,
                isPartialAt300s,
                wasCancelledByUser);

            CurrentSession.LatestQuickInspection = summary;
            await _sessionRepository.SaveSessionAtomicallyAsync(CurrentSession, cancellationToken).ConfigureAwait(false);
            return summary;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public string BuildQuickSummaryPreviewText()
    {
        if (CurrentSession?.LatestQuickInspection is null)
        {
            return "Henüz oluşturulmuş bir hızlı test özeti yok.";
        }

        return _reportGenerator is not null
            ? _reportGenerator.BuildQuickInspectionPreviewText(CurrentSession, CurrentSession.LatestQuickInspection)
            : $"Ön Puan: {CurrentSession.LatestQuickInspection.PreliminaryScoreOutOf100?.ToString() ?? "Ölçüm Yok"} | Kapsam: %{CurrentSession.LatestQuickInspection.OverallCoveragePercent}";
    }

    public async Task<string> ExportQuickInspectionPdfAsync(
        string? customTargetPdfPath = null,
        CancellationToken cancellationToken = default)
    {
        if (CurrentSession?.LatestQuickInspection is null)
        {
            throw new InvalidOperationException("Önce hızlı test özetinin oluşturulması gerekir.");
        }

        if (_reportGenerator is null)
        {
            throw new InvalidOperationException("PDF rapor üretici yapılandırılmamış.");
        }

        var summary = CurrentSession.LatestQuickInspection;
        var reportsDir = Path.Combine(StorageDirectoryPath, "Reports");
        var pdfPath = !string.IsNullOrWhiteSpace(customTargetPdfPath)
            ? customTargetPdfPath
            : Path.Combine(reportsDir, $"HizliRapor_{summary.QuickRunId}.pdf");

        await _reportGenerator.ExportQuickInspectionPdfAtomicallyAsync(
            pdfPath,
            CurrentSession,
            summary,
            cancellationToken).ConfigureAwait(false);

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            summary.ExportedQuickPdfPath = pdfPath;
            await _sessionRepository.SaveSessionAtomicallyAsync(CurrentSession, cancellationToken).ConfigureAwait(false);
            return pdfPath;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    /// <summary>Bu oturumda bütün klavye denendiyse hızlı testin 14 tuşluk kontrolü o sonucun yerine geçmemelidir.</summary>
    public bool HasFullKeyboardResult => CurrentSession?.Attempts.Any(a =>
        a.TestCode == "K1" && a.ExecutionState == AttemptExecutionState.Completed &&
        a.TimeSeriesSamples.Count(s => s.Value.HasValue) >= FullKeyboardTest.FullTestMinimumKeys) == true;

    public bool HasValidCompletedAttempt(string testCode)
    {
        if (CurrentSession is null)
        {
            return false;
        }

        return CurrentSession.Attempts.Any(a =>
            string.Equals(a.TestCode, testCode, StringComparison.OrdinalIgnoreCase) &&
            a.ExecutionState == AttemptExecutionState.Completed &&
            a.Outcome != FindingOutcome.Unmeasurable);
    }

    // =========================================================================
    // FAZ D — TAM EKSPERTİZ VE GÜVENLİ DERİN DONANIM DEĞERLENDİRME (D01 - D07)
    // =========================================================================

    private int _activeHeavyLoadFlag; // D01: Aynı anda birbirini etkileyen yükler çalıştırılmaz (0 = boş, 1 = meşgul)
    public bool IsHeavyLoadCurrentlyRunning => Volatile.Read(ref _activeHeavyLoadFlag) == 1;

    public Task<SynchronizedTelemetrySample> ProbeTelemetryOnceAsync(CancellationToken cancellationToken = default) =>
        _hardwareProbe.ProbeSynchronizedTelemetryAsync(cancellationToken);

    public Task<IReadOnlyList<string>> DiscoverAudioCameraEndpointsAsync(CancellationToken cancellationToken = default) =>
        _hardwareProbe.DiscoverAudioAndCameraEndpointsAsync(cancellationToken);

    public Task<IReadOnlyList<PortCheckEntry>> DiscoverPortsAsync(CancellationToken cancellationToken = default) =>
        _hardwareProbe.DiscoverPortsAndConnectionsAsync(cancellationToken);

    public async Task<bool> HasCriticalDiskWarningInSessionOrLiveAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentSession is not null &&
            CurrentSession.Attempts.Any(a => a.TestCode == "D1" && a.ExecutionState == AttemptExecutionState.Completed && a.Outcome == FindingOutcome.Issue))
        {
            return true;
        }

        var live = await _hardwareProbe.ProbeReadOnlyDiskHealthAsync(cancellationToken).ConfigureAwait(false);
        return live.Any(r => r.HasCriticalWarning);
    }

    /// <summary>
    /// D01 + D02 — Kontrollü İşlemci/Grafik Yükü, Fan (S1) ve Isıl Kısıtlama (S2) çalıştırıcısı.
    /// </summary>
    /// <summary>
    /// Yeni kapanan programlardan ısınmış işlemcinin normale dönmesini bekler. Sıcaklık artık düşmüyorsa veya okunamıyorsa beklemez.
    /// </summary>
    public async Task WaitForCoolDownAsync(IProgress<double> celsius, CancellationToken cancellationToken = default)
    {
        const double ready = 55, longest = 45, stillFor = 12;
        double lowest = double.MaxValue, lowestAt = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < longest)
        {
            var sample = await _hardwareProbe.ProbeSynchronizedTelemetryAsync(cancellationToken).ConfigureAwait(false);
            if (sample.CpuTemperatureCelsius is not { } now || now <= ready) return;
            if (now <= lowest - 1) (lowest, lowestAt) = (now, clock.Elapsed.TotalSeconds);
            else if (clock.Elapsed.TotalSeconds - lowestAt >= stillFor) return;
            celsius.Report(now);
            await Task.Delay(1500, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<DiagnosticAttempt>> RunDeepComputeAndThermalGroupD02Async(
        int durationSeconds,
        bool userExplicitlyConsented,
        LoadSafetyPolicy? customPolicy,
        IProgress<SynchronizedTelemetrySample>? liveProgress = null,
        Func<CancellationToken, Task<SynchronizedTelemetrySample>>? customTelemetryOverrideForTesting = null,
        Func<CancellationToken, Task<bool>>? customCriticalDiskOverrideForTesting = null,
        CancellationToken cancellationToken = default)
    {
        if (CurrentSession is null)
        {
            throw new InvalidOperationException("Aktif oturum bulunamadı.");
        }

        var session = CurrentSession;
        if (session.LatestQuickInspection?.BlockedByHazardDeclaration == true)
            throw new InvalidOperationException("Fiziksel risk bildirilen oturumda yük başlatılamaz.");
        var alreadyBusy = Interlocked.CompareExchange(ref _activeHeavyLoadFlag, 1, 0) != 0;
        try
        {
            var cpu = session.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Processor && d.ConnectionStatus == DeviceConnectionStatus.Connected) ?? throw new InvalidOperationException("Bağlı işlemci bulunamadı.");
            var gpu = session.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Graphics);
            var cooling = session.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Cooling);

            var attempts = await ExecuteDeepEngineAsync(engine =>
                engine.RunControlledComputeAndThermalLoadAsync(
                    session.SessionId,
                    cpu,
                    gpu,
                    cooling,
                    durationSeconds,
                    userExplicitlyConsented,
                    anotherLoadRunning: alreadyBusy,
                    safetyPolicy: customPolicy ?? new LoadSafetyPolicy(),
                    telemetryReader: customTelemetryOverrideForTesting ?? (ct => _hardwareProbe.ProbeSynchronizedTelemetryAsync(ct)),
                    criticalDiskAlertChecker: customCriticalDiskOverrideForTesting ?? HasCriticalDiskWarningInSessionOrLiveAsync,
                    liveTelemetryProgress: liveProgress,
                    cancellationToken: cancellationToken)).ConfigureAwait(false);

            await _stateLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (CurrentSession != session)
                    throw new InvalidOperationException("Oturum değişti. Ölçümler yeni oturuma eklenmedi.");
                session.Attempts.AddRange(attempts);
                foreach (var dev in session.Devices.Where(d => attempts.Any(a => a.DeviceId == d.DeviceId)))
                    DeviceIdentityReconciliationRule.UpdateDeviceTestStatusFromAttempts(dev, session.Attempts);
                await _sessionRepository.SaveSessionAtomicallyAsync(session, CancellationToken.None).ConfigureAwait(false);
            }
            finally { _stateLock.Release(); }

            return attempts;
        }
        finally
        {
            if (!alreadyBusy)
            {
                Interlocked.Exchange(ref _activeHeavyLoadFlag, 0);
            }
        }
    }

    /// <summary>
    /// D03 — Geniş Bellek (R2) ve Geniş Disk (D2 Salt Okunur / D3 Ayrı Onaylı Yazma).
    /// </summary>
    public async Task<DiagnosticAttempt> RunExtendedMemoryR2Async(int megabytes = 192, CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _activeHeavyLoadFlag, 1, 0) != 0)
            throw new InvalidOperationException("Önce devam eden performans testini tamamlayın.");
        try
        {
            if (CurrentSession is null) throw new InvalidOperationException("Aktif oturum yok.");
            var ram = CurrentSession.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Memory) ?? CurrentSession.Devices.First();
            var att = await _diagnosticsEngine.RunMemoryReadWriteVerificationR1Async(CurrentSession.SessionId, ram, megabytes, cancellationToken).ConfigureAwait(false);

            var r2Attempt = new DiagnosticAttempt
            {
                AttemptId = $"ATT-R2-{DateTimeOffset.UtcNow:HHmmss}",
                SessionId = CurrentSession.SessionId,
                DeviceId = ram.DeviceId,
                DeviceIdentitySnapshot = ram.Identity,
                TestCode = "R2",
                TestName = "Geniş Bellek Kapsam Doğrulaması",
                RuleVersion = "D-0.2",
                StartedAtUtc = att.StartedAtUtc,
                EndedAtUtc = att.EndedAtUtc,
                ExecutionState = att.ExecutionState,
                Outcome = att.Outcome,
                Source = att.Source,
                MeasurementUnit = att.MeasurementUnit,
                ConditionsSummary = att.ConditionsSummary,
                MeasuredValueSummary = att.MeasuredValueSummary
            };
            r2Attempt.TimeSeriesSamples.AddRange(att.TimeSeriesSamples);

            await AppendAttemptAndSaveAsync(ram, r2Attempt, cancellationToken).ConfigureAwait(false);
            return r2Attempt;
        }
        finally { Interlocked.Exchange(ref _activeHeavyLoadFlag, 0); }
    }

    public async Task<DiagnosticAttempt> RunExtendedDiskD2OrD3Async(
        HardwareDevice? targetDisk,
        bool includeWriteD3,
        bool separateWriteConsentGranted,
        bool? forceCriticalDiskWarningForTesting = null,
        CancellationToken cancellationToken = default)
    {
        if (CurrentSession is null) throw new InvalidOperationException("Aktif oturum yok.");

        var alreadyBusy = Interlocked.CompareExchange(ref _activeHeavyLoadFlag, 1, 0) != 0;
        try
        {
            var disks = CurrentSession.Devices.Where(d => d.Category == HardwareCategory.Storage &&
                d.ConnectionStatus == DeviceConnectionStatus.Connected).ToList();
            HardwareDevice? disk = targetDisk ?? disks.FirstOrDefault();
            if (_hardwareProbe is IDiskVolumeResolver resolver)
            {
                var path = includeWriteD3 ? StorageDirectoryPath : Environment.SystemDirectory;
                var drive = await resolver.ResolvePhysicalDriveAsync(path, cancellationToken).ConfigureAwait(false);
                disk = drive is null ? null : disks.SingleOrDefault(d =>
                    string.Equals(d.Identity.PhysicalPathOrBus, drive, StringComparison.OrdinalIgnoreCase));
                if (targetDisk != null && targetDisk.DeviceId != disk?.DeviceId)
                    throw new InvalidOperationException("Seçilen disk ölçüm diziniyle eşleşmiyor.");
            }
            if (disk == null) throw new InvalidOperationException("Fiziksel disk doğrulanamadı. Envanteri yeniden tarayın.");

            var criticalDisk = forceCriticalDiskWarningForTesting
                               ?? await HasCriticalDiskWarningInSessionOrLiveAsync(cancellationToken).ConfigureAwait(false);

            var scratchDir = Path.Combine(StorageDirectoryPath, "ScratchVerify");
            var att = await ExecuteDeepEngineAsync(engine =>
                engine.RunExtendedDiskCheckAsync(
                    CurrentSession.SessionId,
                    disk,
                    criticalDisk,
                    includeWriteD3,
                    separateWriteConsentGranted,
                    alreadyBusy,
                    scratchDir,
                    cancellationToken)).ConfigureAwait(false);

            await AppendAttemptAndSaveAsync(disk, att, CancellationToken.None).ConfigureAwait(false);
            return att;
        }
        finally
        {
            if (!alreadyBusy)
            {
                Interlocked.Exchange(ref _activeHeavyLoadFlag, 0);
            }
        }
    }

    /// <summary>
    /// D04 — Fiziksel Kasa, Menteşe, Adaptör, Soket, Hava Çıkışı ve Tamir İzi Rehberi (F1).
    /// </summary>
    public async Task<DiagnosticAttempt> RecordPhysicalChassisInspectionF1Async(
        IReadOnlyList<PhysicalChecklistEntry> entries,
        CancellationToken cancellationToken = default)
    {
        if (CurrentSession is null) throw new InvalidOperationException("Aktif oturum yok.");
        var mb = CurrentSession.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Motherboard) ?? CurrentSession.Devices.First();

        var att = await ExecuteDeepEngineAsync(engine =>
            Task.FromResult(engine.EvaluatePhysicalChassisChecklistF1(CurrentSession.SessionId, mb, entries, DateTimeOffset.UtcNow))).ConfigureAwait(false);

        await AppendAttemptAndSaveAsync(mb, att, cancellationToken).ConfigureAwait(false);
        return att;
    }

    /// <summary>
    /// D05 — Fare Düğmeleri, Tekerlek, Bildirim Hızı (Hz) ve 3 Mesafe Denemesinden DPI + Sapma Tahmini (K3).
    /// </summary>
    public async Task<DiagnosticAttempt> RecordMousePrecisionCheckK3Async(
        MousePrecisionAnalysis analysis,
        CancellationToken cancellationToken = default,
        HardwareDevice? selectedDevice = null)
    {
        if (CurrentSession is null) throw new InvalidOperationException("Aktif oturum yok.");
        var ptr = ValidateTarget(CurrentSession, selectedDevice, HardwareCategory.Peripheral)
            ?? CurrentSession.Devices.FirstOrDefault(d =>
                      d.Category == HardwareCategory.Peripheral &&
                      (d.CapacityOrSpec?.Contains("Fare", StringComparison.OrdinalIgnoreCase) == true ||
                       d.Model.Contains("Mouse", StringComparison.OrdinalIgnoreCase) ||
                       d.Model.Contains("İşaretleme", StringComparison.OrdinalIgnoreCase)))
                  ?? CurrentSession.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Peripheral)
                  ?? CurrentSession.Devices.First();

        var att = await ExecuteDeepEngineAsync(engine =>
            Task.FromResult(engine.EvaluateMouseCheckK3(CurrentSession.SessionId, ptr, analysis, DateTimeOffset.UtcNow))).ConfigureAwait(false);

        await AppendAttemptAndSaveAsync(ptr, att, cancellationToken).ConfigureAwait(false);
        return att;
    }

    /// <summary>
    /// D06 — İzinli Hoparlör/Mikrofon (M1) ve Kamera + Sahip Beyanlı Biyometrik (M2) Kontrolü.
    /// </summary>
    public async Task<IReadOnlyList<DiagnosticAttempt>> RecordAudioAndCameraM1M2Async(
        AudioCameraCheckInput input,
        CancellationToken cancellationToken = default,
        HardwareDevice? selectedDevice = null)
    {
        if (CurrentSession is null) throw new InvalidOperationException("Aktif oturum yok.");
        var mediaDev = ValidateTarget(CurrentSession, selectedDevice, HardwareCategory.Peripheral)
            ?? CurrentSession.Devices.FirstOrDefault(d =>
                           d.Category == HardwareCategory.Peripheral &&
                           (d.CapacityOrSpec?.Contains("Ses", StringComparison.OrdinalIgnoreCase) == true ||
                            d.Model.Contains("Audio", StringComparison.OrdinalIgnoreCase) ||
                            d.Model.Contains("Sound", StringComparison.OrdinalIgnoreCase)))
                       ?? CurrentSession.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Peripheral)
                       ?? CurrentSession.Devices.First();

        // Hoparlör ve mikrofon ayrı ayrı denenebilir; bu sefer denenmeyen yarının önceki sonucu korunur.
        if (input.SpeakerPermissionGranted || input.MicrophonePermissionGranted)
        {
            var last = ExpectedResultRule.SelectAttempt(CurrentSession.Attempts.Where(a => a.DeviceId == mediaDev.DeviceId), "M1");
            if (input.SpeakerAudibleAndClean is null && ExpectedResultRule.SpeakerAnswer(last) is ({ } clean, var problem))
                input = input with { SpeakerPermissionGranted = true, SpeakerAudibleAndClean = clean, SpeakerProblemDetail = problem };
            if (input.MicrophonePeakLevelPercent is null && ExpectedResultRule.MicrophonePeak(last) is { } peak)
                input = input with { MicrophonePermissionGranted = true, MicrophonePeakLevelPercent = peak };
        }

        var attempts = await ExecuteDeepEngineAsync(engine =>
            Task.FromResult(engine.EvaluateAudioAndCameraM1M2(CurrentSession.SessionId, mediaDev, input, DateTimeOffset.UtcNow))).ConfigureAwait(false);

        // Yalnızca hoparlör denendiyse önceki kamera sonucu "denenmedi" ile ezilmez; yalnızca kamera denendiyse ses sonucu da.
        bool sound = input.SpeakerPermissionGranted || input.MicrophonePermissionGranted;
        bool camera = input.CameraPermissionGranted || input.BiometricOwnerDeclaration != "Denenmedi";
        foreach (var att in attempts)
        {
            if (sound != camera && (att.TestCode == "M1" ? !sound : !camera)) continue;
            await AppendAttemptAndSaveAsync(mediaDev, att, cancellationToken).ConfigureAwait(false);
        }

        return attempts;
    }

    /// <summary>
    /// D07 — USB, Kart Okuyucu, Ağ, Bluetooth ve Görüntü Çıkışı Portları (P1-P3).
    /// </summary>
    public async Task<DiagnosticAttempt> RecordPortsAndConnectivityP1Async(
        IReadOnlyList<PortCheckEntry> entries,
        CancellationToken cancellationToken = default)
    {
        if (CurrentSession is null) throw new InvalidOperationException("Aktif oturum yok.");
        var mb = CurrentSession.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Motherboard) ?? CurrentSession.Devices.First();

        var att = await ExecuteDeepEngineAsync(engine =>
            Task.FromResult(engine.EvaluatePortsAndConnectivityP1P3(CurrentSession.SessionId, mb, entries, DateTimeOffset.UtcNow))).ConfigureAwait(false);

        await AppendAttemptAndSaveAsync(mb, att, cancellationToken).ConfigureAwait(false);
        return att;
    }

    private Func<IDeepDiagnosticsExecutor>? _deepExecutorFactory;
    public void RegisterDeepDiagnosticsExecutor(IDeepDiagnosticsExecutor executor) => _deepExecutorFactory = () => executor;

    private Task<T> ExecuteDeepEngineAsync<T>(Func<IDeepDiagnosticsExecutor, Task<T>> action)
    {
        if (_deepExecutorFactory is null)
        {
            throw new InvalidOperationException("Faz D derin tanılama yürütücüsü (IDeepDiagnosticsExecutor) kaydedilmemiş.");
        }
        return action(_deepExecutorFactory());
    }

    // =========================================================================
    // FAZ E — GENEL SONUÇ, SÜRÜMLÜ GENEL RAPOR, PAYLAŞIM KOPYASI VE İKİ OTURUM KIYASI (E01 - E05)
    // =========================================================================

    /// <summary>
    /// E01 - E03 — Mevcut oturumun anlık 12 gruplu açıklanabilir genel kararını hesaplar (diske yeni sürüm yazmadan ekranda göstermek için).
    /// </summary>
    /// <summary>Bağlı her parça için olması gereken değerler; aynı türden birden fazla aygıt ayrı satırlarda kalır.</summary>
    public IReadOnlyList<ExpectedResultRow> BuildSessionExpectations() =>
        CurrentSession is { } session ? ExpectedResultRule.BuildForSession(session) : [];

    public IReadOnlyList<ExpectedResultRow> BuildDeviceExpectations(HardwareDevice device) =>
        ExpectedResultRule.BuildMany(
            CurrentSession?.Attempts.Where(a => a.DeviceId == device.DeviceId) ?? [],
            ExpectedResultRule.CodesForDevice(device),
            CurrentSession is { } session ? ExpectedResultRule.MissingFor(session, device) : null);

    public (OverallGeneralReportRecord DraftReport, string PreviewText) BuildCurrentOverallDecisionPreview()
    {
        if (CurrentSession is null)
        {
            throw new InvalidOperationException("Aktif oturum bulunamadı.");
        }

        var nextVer = CurrentSession.GeneralReports.Count + 1;
        var draft = OverallDecisionRule.BuildGeneralDecisionReport(CurrentSession, nextVer);
        var preview = _reportGenerator is not null
            ? _reportGenerator.BuildOverallGeneralReportPreviewText(CurrentSession, draft)
            : $"{draft.DecisionHeadlineLabel} | Puan: {draft.OverallScoreOutOf100?.ToString() ?? "Ölçüm Yok"} | Kapsam: %{draft.OverallCoveragePercent}";

        return (draft, preview);
    }

    public Task<(OverallGeneralReportRecord Report, string Preview,
        IReadOnlyDictionary<string, string> Measurements)> LoadDecisionViewAsync(CancellationToken token) =>
        Task.Run(async () =>
        {
            await _stateLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var (report, preview) = BuildCurrentOverallDecisionPreview();
                var ids = report.GroupBreakdowns.SelectMany(g => g.ReferencedAttemptIds).ToHashSet();
                var measurements = new Dictionary<string, string>();
                foreach (var attempt in CurrentSession!.Attempts)
                {
                    token.ThrowIfCancellationRequested();
                    if (!ids.Contains(attempt.AttemptId)) continue;
                    var summary = attempt.MeasuredValueSummary ?? attempt.TestName;
                    measurements[attempt.AttemptId] =
                        $"{attempt.StartedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss}  •  {attempt.TestCode}  •  {summary}";
                }
                return (report, preview, (IReadOnlyDictionary<string, string>)measurements);
            }
            finally
            {
                _stateLock.Release();
            }
        }, token);

    /// <summary>
    /// E04 — Yeni bir sürümlü Genel Raporu hem çevrim dışı PDF hem de kişisel alanları (seri no, kullanıcı/ağ adı, özel not, yerel fotoğraf)
    /// ayıklanmış paylaşım JSON veri dosyası olarak kaydeder.
    /// Ekran, PDF ve veri dosyasındaki aynı sürümün bulguları ve puanı birebir eşleşir!
    /// </summary>
    public async Task<OverallGeneralReportRecord> PublishVersionedGeneralReportAndRedactedDataAsync(
        string? customPdfPath = null,
        string? customRedactedJsonPath = null,
        CancellationToken cancellationToken = default,
        string? expectedSessionId = null,
        int? expectedVersion = null,
        OverallGeneralReportRecord? preview = null)
    {
        await _publishLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await PublishCoreAsync(customPdfPath, customRedactedJsonPath, cancellationToken,
                expectedSessionId, expectedVersion, preview).ConfigureAwait(false);
        }
        finally
        {
            _publishLock.Release();
        }
    }

    private async Task<OverallGeneralReportRecord> PublishCoreAsync(
        string? customPdfPath, string? customRedactedJsonPath, CancellationToken cancellationToken,
        string? expectedSessionId, int? expectedVersion, OverallGeneralReportRecord? preview)
    {
        if (_reportGenerator is null)
            throw new InvalidOperationException("Rapor üretici yapılandırılmamış.");

        InspectionSession session;
        InspectionSession redactedSessionCopy;
        OverallGeneralReportRecord reportRecord;
        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            session = CurrentSession ?? throw new InvalidOperationException("Aktif oturum bulunamadı.");
            var nextVer = session.GeneralReports.Count + 1;
            if ((expectedSessionId != null && expectedSessionId != session.SessionId) ||
                (expectedVersion.HasValue && expectedVersion != nextVer))
                throw new InvalidOperationException("Oturum veya sürüm değişti. Genel sonucu yeniden açın.");
            reportRecord = OverallDecisionRule.BuildGeneralDecisionReport(session, nextVer, preview?.GeneratedAtUtc);
            if (preview != null && System.Text.Json.JsonSerializer.Serialize(preview) !=
                                   System.Text.Json.JsonSerializer.Serialize(reportRecord))
                throw new InvalidOperationException("Ölçümler değişti. Genel sonucu yeniden açın.");
            redactedSessionCopy = SessionComparisonAndRedactionRule.CreateRedactedShareableCopy(session, reportRecord);
        }
        finally
        {
            _stateLock.Release();
        }

        var reportsDir = Path.Combine(StorageDirectoryPath, "Reports");
        var pdfPath = !string.IsNullOrWhiteSpace(customPdfPath)
            ? customPdfPath
            : Path.Combine(reportsDir, $"{reportRecord.GeneralReportId}_v{reportRecord.VersionNumber}.pdf");

        var shareJsonPath = !string.IsNullOrWhiteSpace(customRedactedJsonPath)
            ? customRedactedJsonPath
            : Path.Combine(reportsDir, $"{reportRecord.GeneralReportId}_v{reportRecord.VersionNumber}_PaylasimVerisi.json");

        // 1. Önce kişisel alanları ayıklanmış paylaşım JSON kopyasını oluştur ve yaz
        await _sessionRepository.ExportRedactedShareableSessionJsonAsync(redactedSessionCopy, shareJsonPath, cancellationToken)
            .ConfigureAwait(false);

        // 2. Aynı reportRecord üzerinden PDF'i atomik olarak üret
        await _reportGenerator.ExportOverallGeneralReportPdfAtomicallyAsync(
            pdfPath,
            redactedSessionCopy,
            reportRecord,
            cancellationToken).ConfigureAwait(false);

        // 3. Başarılıysa bu sürümü oturuma kalıcı olarak ekle
        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            reportRecord.ExportedGeneralPdfPath = pdfPath;
            reportRecord.ExportedRedactedDataJsonPath = shareJsonPath;
            if (CurrentSession != session || session.GeneralReports.Count + 1 != reportRecord.VersionNumber)
                throw new InvalidOperationException("Oturum değişti. Genel sonucu yeniden açın.");
            session.GeneralReports.Add(reportRecord);
            try
            {
                await _sessionRepository.SaveSessionAtomicallyAsync(session, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                session.GeneralReports.Remove(reportRecord);
                throw;
            }
            return reportRecord;
        }
        finally
        {
            _stateLock.Release();
        }
    }

    private const int SavedSessionSearchLimit = 50;

    public Task<IReadOnlyList<InspectionSession>> ListSavedSessionsForComparisonAsync(int maxCount = 15, CancellationToken cancellationToken = default) =>
        _sessionRepository.ListRecentSessionsAsync(maxCount, cancellationToken);

    /// <summary>
    /// E05 — İki oturumu (Bakım Öncesi ve Bakım Sonrası) karşılaştırır. Eski oturum dosyasını sabit tutar!
    /// </summary>
    public (SessionComparisonReport Comparison, string PreviewText) CompareTwoSessions(
        InspectionSession beforeSession,
        InspectionSession afterSession)
    {
        var cmp = SessionComparisonAndRedactionRule.CompareBeforeAndAfterSessions(beforeSession, afterSession);
        var text = _reportGenerator is not null
            ? _reportGenerator.BuildSessionComparisonPreviewText(cmp)
            : $"Önce: {cmp.BeforeScoreOutOf100} -> Sonra: {cmp.AfterScoreOutOf100}";
        return (cmp, text);
    }

    private async Task AppendAttemptAndSaveAsync(HardwareDevice device, DiagnosticAttempt attempt, CancellationToken cancellationToken)
    {
        if (CurrentSession is null)
        {
            return;
        }

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CurrentSession.Attempts.Add(attempt);
            DeviceIdentityReconciliationRule.UpdateDeviceTestStatusFromAttempts(device, CurrentSession.Attempts);
            await _sessionRepository.SaveSessionAtomicallyAsync(CurrentSession, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task ConfirmAmbiguousDeviceMatchAsync(
        string currentDeviceId,
        string previousDeviceId,
        CancellationToken cancellationToken = default)
    {
        if (CurrentSession is null)
        {
            return;
        }

        await _stateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = CurrentSession.Devices.FirstOrDefault(d => d.DeviceId == currentDeviceId);
            var previous = CurrentSession.Devices.FirstOrDefault(d => d.DeviceId == previousDeviceId);
            if (current is null || previous is null)
            {
                return;
            }

            foreach (var attempt in CurrentSession.Attempts.Where(a => a.DeviceId == previous.DeviceId))
            {
                attempt.DeviceId = current.DeviceId;
            }

            current.PendingAmbiguousSourceDeviceId = null;
            CurrentSession.Devices.Remove(previous);
            DeviceIdentityReconciliationRule.UpdateDeviceTestStatusFromAttempts(current, CurrentSession.Attempts);

            CurrentAmbiguousMatches = CurrentAmbiguousMatches
                .Where(m => m.CurrentDeviceId != currentDeviceId && m.PreviousDeviceId != previousDeviceId)
                .ToList();

            await _sessionRepository.SaveSessionAtomicallyAsync(CurrentSession, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task<bool> IsDisplayStillConnectedAsync(HardwareDevice displayDevice, CancellationToken cancellationToken = default)
    {
        if (displayDevice.DisplayInfo is null)
        {
            return false;
        }

        var activeDisplays = await _hardwareProbe.GetActiveDisplaysAsync(cancellationToken).ConfigureAwait(false);
        return activeDisplays.Any(d =>
            string.Equals(d.WindowsDeviceName, displayDevice.DisplayInfo.WindowsDeviceName, StringComparison.OrdinalIgnoreCase) &&
            d.WidthPx == displayDevice.DisplayInfo.WidthPx &&
            d.HeightPx == displayDevice.DisplayInfo.HeightPx);
    }

    private static ComponentReportRecord CreateNextReportRecord(
        InspectionSession session,
        HardwareDevice device,
        ComponentEvaluationSummary evaluation,
        IReadOnlyList<DiagnosticAttempt> attempts)
    {
        var existingCount = session.ComponentReports.Count(r => r.DeviceId == device.DeviceId);
        var nextVersion = existingCount + 1;

        var referencedAttemptIds = evaluation.ControlBreakdowns
            .Where(b => !string.IsNullOrWhiteSpace(b.ReferencedAttemptId))
            .Select(b => b.ReferencedAttemptId!)
            .Distinct()
            .ToList();

        var referencedFindingIds = attempts
            .Where(a => referencedAttemptIds.Contains(a.AttemptId))
            .SelectMany(a => a.DisplayPointFindings.Select(f => f.FindingId))
            .Distinct()
            .ToList();

        return new ComponentReportRecord
        {
            ReportNumber = $"RPR-{device.DeviceId}",
            VersionNumber = nextVersion,
            SessionId = session.SessionId,
            DeviceId = device.DeviceId,
            DeviceDisplayTitle = device.DisplayTitle,
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            RuleVersion = evaluation.RuleVersion,
            ScoreOutOf100 = evaluation.ScoreOutOf100,
            CoveragePercent = evaluation.CoveragePercent,
            LinkedAttemptIds = referencedAttemptIds,
            LinkedFindingIds = referencedFindingIds,
            PersonalFieldsRedactedForSharing = true
        };
    }

    private static void UpdateSessionScanState(InspectionSession session, IReadOnlyList<AmbiguousDeviceMatchCandidate> ambiguous)
    {
        if (session.Devices.Count == 0)
        {
            session.ScanState = DashboardScanState.Empty;
        }
        else if (session.Devices.Any(d => d.ConnectionStatus == DeviceConnectionStatus.Disconnected) || ambiguous.Count > 0)
        {
            session.ScanState = DashboardScanState.DisconnectedWarning;
        }
        else if (session.AccessWarnings.Count > 0 || session.Devices.Any(d => !string.IsNullOrWhiteSpace(d.MissingDataReason)))
        {
            session.ScanState = DashboardScanState.PartialAccess;
        }
        else
        {
            session.ScanState = DashboardScanState.Ready;
        }
    }

    private static (string Headline, string Description) BuildStatusText(
        InspectionSession session,
        IReadOnlyList<AmbiguousDeviceMatchCandidate> ambiguous)
    {
        if (ambiguous.Count > 0)
        {
            return (
                "Belirsiz aygıt eşleşmesi — Kullanıcı doğrulaması bekleniyor",
                "Monitör/aygıt sırası değişmiş ve donanım seri numarası ayırt edici değil. Bulgular otomatik taşınmadı; lütfen ilgili parçayı seçip eşleşmeyi doğrulayın.");
        }

        return session.ScanState switch
        {
            DashboardScanState.Scanning => (
                "Donanımlar taranıyor...",
                "Okunan parçalar aşağıda anında listelenir."),
            DashboardScanState.Ready => (
                "Tarama tamamlandı — Sistem kontrollere ve parça raporuna hazır",
                "İncelemek, test etmek veya çevrim dışı PDF parça raporu almak istediğiniz parçayı seçebilirsiniz."),
            DashboardScanState.PartialAccess => (
                "Bazı sensör ve aygıt bilgilerine erişilemedi.",
                "Okunamayan alanlar '0' veya 'Arızalı' sayılmaz. Mevcut parçalarla kontrollere ve PDF raporlamaya devam edebilirsiniz."),
            DashboardScanState.Empty => (
                "Henüz hiçbir donanım bilgisi alınamadı",
                "Windows donanım sorgusu boş döndü. 'Yeniden Tara' düğmesiyle tekrar deneyebilirsiniz."),
            DashboardScanState.DisconnectedWarning => (
                "Donanım bağlantısı değişti",
                "Daha önce taranan en az bir aygıtın bağlantısı kesildi. Önceki kayıtlar korundu."),
            DashboardScanState.Error => (
                "Tarama sırasında yerel bir hata oluştu",
                "Önceki geçerli kayıtlarınız güvende. 'Yeniden Tara' ile işlemi tekrarlayabilirsiniz."),
            _ => ("Hazır", "Parça seçerek devam edin.")
        };
    }

    private static void ReportIfCurrent(
        IProgress<SessionSnapshotProgress>? progress,
        InspectionSession session,
        IReadOnlyList<AmbiguousDeviceMatchCandidate> ambiguous,
        string headline,
        string description)
    {
        if (progress is null) return;
        // The dispatcher may read this update after the next batch mutates the live lists.
        if (session.ScanState == DashboardScanState.Scanning)
        {
            session = new InspectionSession
            {
                SessionId = session.SessionId, ComputerFingerprint = session.ComputerFingerprint,
                ComputerManufacturer = session.ComputerManufacturer, ComputerModel = session.ComputerModel,
                CreatedAtUtc = session.CreatedAtUtc, LastScannedAtUtc = session.LastScannedAtUtc,
                ScanState = session.ScanState, LatestQuickInspection = session.LatestQuickInspection,
                Devices = new(session.Devices), AccessWarnings = new(session.AccessWarnings),
                Attempts = new(session.Attempts), ComponentReports = new(session.ComponentReports),
                GeneralReports = new(session.GeneralReports), UserAttachments = new(session.UserAttachments)
            };
        }
        progress.Report(new SessionSnapshotProgress(session, ambiguous, headline, description));
    }
}
