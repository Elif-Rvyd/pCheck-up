using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ekspertiz.Application.Services;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using LiveChartsCore;
using LiveChartsCore.Kernel.Sketches;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Microsoft.UI.Dispatching;
using SkiaSharp;

namespace Ekspertiz.Desktop.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly InspectionCoordinator _coordinator;
    private readonly DispatcherQueue _dispatcherQueue;

    // A03: Ortak cihaz listesi
    public ObservableCollection<DeviceItemViewModel> Devices { get; } = new();

    // A04 & Faz B seçili parça koleksiyonları
    public ObservableCollection<PropertyRowViewModel> SelectedDeviceProperties { get; } = new();
    public ObservableCollection<SupportedTestDescriptor> SelectedDeviceSupportedTests { get; } = new();
    public ObservableCollection<ControlBreakdownItemViewModel> SelectedDeviceScoreBreakdowns { get; } = new();
    public ObservableCollection<AttemptSummaryViewModel> SelectedDeviceAttempts { get; } = new();
    public ObservableCollection<FindingItemViewModel> SelectedDeviceLatestFindings { get; } = new();
    public ObservableCollection<UserAttachmentItemViewModel> SelectedDeviceAttachments { get; } = new();
    public ObservableCollection<ExportedReportItemViewModel> SelectedDeviceReports { get; } = new();
    public ObservableCollection<string> SystemWarnings { get; } = new();

    // B04: LiveCharts2 grafik serisi ve eksenleri (Saat ve birim içerir, eksik örnekler null bırakılır!)
    [ObservableProperty]
    private IEnumerable<ISeries> _measurementSeries = Array.Empty<ISeries>();

    [ObservableProperty]
    private IEnumerable<ICartesianAxis> _measurementXAxes = new ICartesianAxis[] { new Axis { Name = "Adım / Saat" } };

    [ObservableProperty]
    private IEnumerable<ICartesianAxis> _measurementYAxes = new ICartesianAxis[] { new Axis { Name = "Gözlem (adet)", MinLimit = 0 } };

    [ObservableProperty]
    private bool _hasChartData;

    [ObservableProperty]
    private string _chartCaptionText = "Tamamlanan ölçüm olduğunda saat ve birim içeren grafik burada gösterilir (atlanan adımlar sıfıra çevrilmez).";

    // Üst başlık ve durum bandı
    [ObservableProperty]
    private string _computerHeaderTitle = "Hoş geldin • Bilgisayar taranıyor...";

    [ObservableProperty]
    private string _sessionSubtitle = "Oturum hazırlanıyor...";

    [ObservableProperty]
    private string _lastScanTimeText = "Son tarama: Henüz tamamlanmadı";

    [ObservableProperty]
    private string _storageLocationText = string.Empty;

    [ObservableProperty]
    private string _statusHeadline = "Donanımlar taranıyor...";

    [ObservableProperty]
    private string _statusDescription = "Okunan parçalar bekletilmeden listelenir.";

    [ObservableProperty]
    private DashboardScanState _scanState = DashboardScanState.Scanning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseToolbar))]
    private bool _isScanning;
    [ObservableProperty] private string _flightSummary = "Envanter bekleniyor…";
    [ObservableProperty] private string _benchmarkSummary = "";
    [ObservableProperty] private double _testedPercent;
    [ObservableProperty] private string _testedLabel = "—";
    public bool CanUseToolbar => !IsScanning;

    [ObservableProperty]
    private bool _isOverviewVisible = true;

    [ObservableProperty]
    private bool _isDetailVisible;

    [ObservableProperty]
    private bool _isEmptyStateVisible;

    [ObservableProperty]
    private bool _hasSystemWarnings;

    [ObservableProperty]
    private DeviceItemViewModel? _selectedDevice;

    [ObservableProperty]
    private bool _canRunDisplayFiveColorTest;

    // B05: Parça puanı, kapsam ve gerekçe alanları
    [ObservableProperty]
    private string _selectedScoreDisplayText = "Ölçüm Yok";

    [ObservableProperty]
    private string _selectedCoverageDisplayText = "%0";

    [ObservableProperty]
    private string _selectedRuleVersionText = "Kural: B-0.2";

    [ObservableProperty]
    private string _selectedUncertaintyText = string.Empty;

    [ObservableProperty]
    private bool _hasSelectedUncertainty;

    [ObservableProperty]
    private string _recentInterruptionBannerText = string.Empty;

    [ObservableProperty]
    private bool _hasRecentInterruptionBanner;

    [ObservableProperty]
    private bool _isScoreBreakdownExpanded;

    [ObservableProperty]
    private string _selectedDeviceFindingsSummary = string.Empty;

    // B04: Kullanıcı notu ve yerel fotoğraf giriş alanları
    [ObservableProperty]
    private string _newNoteInputText = string.Empty;

    [ObservableProperty]
    private string _selectedPhotoPathInput = string.Empty;

    [ObservableProperty]
    private bool _excludeNoteFromSharedReport = true;

    public Action<HardwareDevice>? DeviceDetailsRefreshed { get; set; }
    public Func<HardwareDevice, Task>? LaunchDisplayColorTestRequested { get; set; }
    public Func<HardwareDevice, Task>? IdentifyMonitorBannerRequested { get; set; }
    public Func<Task<string?>>? PickLocalPhotoFileRequested { get; set; }

    [ObservableProperty]
    private string _selectedDeviceCategoryName = string.Empty;

    [ObservableProperty]
    private string _selectedDeviceTitle = string.Empty;

    [ObservableProperty]
    private string _selectedDeviceStatusBadge = string.Empty;

    [ObservableProperty]
    private bool _selectedDeviceHasAmbiguousMatch;

    [ObservableProperty]
    private bool _hasQuickSummaryBanner;

    [ObservableProperty]
    private string _quickSummaryBannerText = string.Empty;

    public MainViewModel(InspectionCoordinator coordinator, DispatcherQueue dispatcherQueue)
    {
        _coordinator = coordinator;
        _dispatcherQueue = dispatcherQueue;
        StorageLocationText = $"Yerel Kayıt Konumu: {_coordinator.StorageDirectoryPath}";
    }

    partial void OnSelectedDeviceChanged(DeviceItemViewModel? value)
    {
        if (value is null)
        {
            IsOverviewVisible = true;
            IsDetailVisible = false;
            CanRunDisplayFiveColorTest = false;
            SelectedDeviceCategoryName = string.Empty;
            SelectedDeviceTitle = string.Empty;
            SelectedDeviceStatusBadge = string.Empty;
            SelectedDeviceHasAmbiguousMatch = false;
            return;
        }

        IsOverviewVisible = false;
        IsDetailVisible = true;
        PopulateSelectedDeviceDetails(value);
    }

    public async Task InitializeAsync()
    {
        await RunScanInternalAsync(forceNewSession: false, rescanOnly: false);
    }

    [RelayCommand]
    private void ShowOverview()
    {
        SelectedDevice = null;
        IsOverviewVisible = true;
        IsDetailVisible = false;
    }

    [RelayCommand]
    private void SelectDeviceCard(DeviceItemViewModel? item)
    {
        if (item is not null)
        {
            SelectedDevice = item;
        }
    }

    [RelayCommand]
    private void ToggleScoreBreakdown()
    {
        IsScoreBreakdownExpanded = !IsScoreBreakdownExpanded;
    }

    [RelayCommand]
    private async Task RescanAsync()
    {
        await RunScanInternalAsync(forceNewSession: false, rescanOnly: true);
    }

    [RelayCommand]
    private async Task StartFreshSessionAsync()
    {
        SelectedDevice = null;
        await RunScanInternalAsync(forceNewSession: true, rescanOnly: false);
    }

    public void RefreshFromCoordinatorSession()
    {
        if (_coordinator.CurrentSession is not null)
        {
            ApplySnapshotOnUiThread(new SessionSnapshotProgress(
                _coordinator.CurrentSession,
                _coordinator.CurrentAmbiguousMatches,
                "Sonuçlar güncellendi.",
                "Tamamlanan kontrol sonuçları parça kartlarına ve oturum dosyasına işlendi."));
        }
    }

    /// <summary>
    /// B03 — Ön koşulları denetleyerek tek kontrolü (E1) veya parçanın tüm uygun kontrollerini başlatır.
    /// </summary>
    [RelayCommand]
    private async Task StartDisplayColorTestAsync()
    {
        if (SelectedDevice is null)
        {
            return;
        }

        var prereq = _coordinator.CheckPrerequisitesAndBuildQueue(SelectedDevice.Model, singleTestCode: "E1");
        if (!prereq.CanStart)
        {
            StatusHeadline = "Test başlatılamadı (Ön koşul engeli)";
            StatusDescription = prereq.BlockingReasonTurkish ?? "Ön koşullar karşılanmadı.";
            return;
        }

        if (LaunchDisplayColorTestRequested is not null)
        {
            await LaunchDisplayColorTestRequested.Invoke(SelectedDevice.Model);
        }
    }

    [RelayCommand]
    private async Task RunAllEligibleTestsForDeviceAsync()
    {
        if (SelectedDevice is null)
        {
            return;
        }

        var prereq = _coordinator.CheckPrerequisitesAndBuildQueue(SelectedDevice.Model, singleTestCode: null);
        if (!prereq.CanStart)
        {
            StatusHeadline = "Uygun kontrol başlatılamadı";
            StatusDescription = prereq.BlockingReasonTurkish ?? "Bu aşamada hazır kontrol bulunmuyor.";
            return;
        }

        foreach (var control in prereq.QueuedControls)
        {
            if (control.TestCode == "E1" && LaunchDisplayColorTestRequested is not null)
            {
                await LaunchDisplayColorTestRequested.Invoke(SelectedDevice.Model);
            }
        }
    }

    [RelayCommand]
    private async Task IdentifySelectedDisplayAsync()
    {
        if (SelectedDevice is null || !SelectedDevice.IsDisplayDevice || !SelectedDevice.IsConnected)
        {
            return;
        }

        if (IdentifyMonitorBannerRequested is not null)
        {
            await IdentifyMonitorBannerRequested.Invoke(SelectedDevice.Model);
        }
    }

    [RelayCommand]
    private async Task ConfirmAmbiguousMatchForSelectedAsync()
    {
        if (SelectedDevice is null || string.IsNullOrWhiteSpace(SelectedDevice.Model.PendingAmbiguousSourceDeviceId))
        {
            return;
        }

        var currentId = SelectedDevice.DeviceId;
        var prevId = SelectedDevice.Model.PendingAmbiguousSourceDeviceId!;
        await _coordinator.ConfirmAmbiguousDeviceMatchAsync(currentId, prevId);

        if (_coordinator.CurrentSession is not null)
        {
            ApplySnapshotOnUiThread(new SessionSnapshotProgress(
                _coordinator.CurrentSession,
                _coordinator.CurrentAmbiguousMatches,
                "Eşleşme kullanıcı tarafından doğrulandı",
                "Önceki gözlem bulguları seçtiğiniz ekrana bağlandı ve güvenli biçimde kaydedildi."));
        }
    }

    /// <summary>
    /// B04 — Yerel fotoğraf seçme ve kullanıcı notu kaydetme (varsayılan olarak paylaşım dışı / kişisel ek).
    /// </summary>
    [RelayCommand]
    private async Task PickLocalPhotoAsync()
    {
        if (PickLocalPhotoFileRequested is null)
        {
            return;
        }

        var path = await PickLocalPhotoFileRequested.Invoke();
        if (!string.IsNullOrWhiteSpace(path))
        {
            SelectedPhotoPathInput = path;
            // Yerel fotoğraflar gizlilik kuralı gereği varsayılan olarak paylaşım dışı işaretlenir
            ExcludeNoteFromSharedReport = true;
        }
    }

    [RelayCommand]
    private async Task SaveUserNoteOrPhotoAsync()
    {
        if (SelectedDevice is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(NewNoteInputText) && string.IsNullOrWhiteSpace(SelectedPhotoPathInput))
        {
            return;
        }

        var hasPhoto = !string.IsNullOrWhiteSpace(SelectedPhotoPathInput);
        // Kural B04: Kişisel fotoğraf ekleri her zaman paylaşım kopyası dışında tutulur
        var excludeFlag = hasPhoto || ExcludeNoteFromSharedReport;

        await _coordinator.AddUserNoteOrPhotoAsync(
            SelectedDevice.DeviceId,
            NewNoteInputText,
            SelectedPhotoPathInput,
            excludeFromSharedReport: excludeFlag);

        NewNoteInputText = string.Empty;
        SelectedPhotoPathInput = string.Empty;
        ExcludeNoteFromSharedReport = true;

        PopulateSelectedDeviceDetails(SelectedDevice);
    }

    public async Task CompleteColorTestFromWindowAsync(CompleteDisplayColorTestRequest request)
    {
        await _coordinator.RecordDisplayColorTestAsync(request);

        if (_coordinator.CurrentSession is not null)
        {
            var statusMsg = request.ExecutionState == AttemptExecutionState.Completed
                ? "E1 Beş Renk Gözlem Kontrolü tamamlandı, puan/kapsam hesaplandı ve oturum dosyasına kaydedildi."
                : $"E1 Kontrolü tamamlanmadan durdu ({request.InterruptionReason ?? "Kullanıcı çıkışı"}). Önceki geçerli sonuç varsa korundu.";

            ApplySnapshotOnUiThread(new SessionSnapshotProgress(
                _coordinator.CurrentSession,
                _coordinator.CurrentAmbiguousMatches,
                "Ekran testi ve parça geçmişi güncellendi",
                statusMsg));
        }
    }

    private async Task RunScanInternalAsync(bool forceNewSession, bool rescanOnly)
    {
        if (IsScanning) return;
        IsScanning = true;
        var progress = new Progress<SessionSnapshotProgress>(ApplySnapshotOnUiThread);

        try
        {
            if (rescanOnly)
            {
                await _coordinator.RescanCurrentSessionAsync(progress);
            }
            else
            {
                await _coordinator.StartOrResumeStartupScanAsync(forceNewSession, progress);
            }
        }
        catch (Exception ex)
        {
            StatusHeadline = "Tarama başlatılamadı";
            StatusDescription = ex.Message;
        }
        finally
        {
            _dispatcherQueue.TryEnqueue(() => IsScanning = false);
        }
    }

    private void ApplySnapshotOnUiThread(SessionSnapshotProgress snapshot)
    {
        if (_dispatcherQueue.HasThreadAccess)
        {
            ApplySnapshotCore(snapshot);
        }
        else
        {
            _dispatcherQueue.TryEnqueue(() => ApplySnapshotCore(snapshot));
        }
    }

    private void ApplySnapshotCore(SessionSnapshotProgress snapshot)
    {
        var session = snapshot.Session;
        ScanState = session.ScanState;
        IsScanning = session.ScanState == DashboardScanState.Scanning;
        StatusHeadline = snapshot.StatusHeadline;
        StatusDescription = snapshot.StatusDescription;

        var mfg = session.ComputerManufacturer == "Bilgi okunamadı" ? "" : session.ComputerManufacturer;
        var mdl = session.ComputerModel == "Bilgi okunamadı" ? "Windows Bilgisayar" : session.ComputerModel;
        var combinedModel = $"{mfg} {mdl}".Trim();
        ComputerHeaderTitle = combinedModel.Replace("ASUSTeK COMPUTER INC.", "ASUS")
            .Replace("_ASUSLaptop", "").Replace("_", " ");
        ComputerHeaderTitle = string.Join(" ", ComputerHeaderTitle.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase));

        SessionSubtitle = $"Oturum No: {session.SessionId}";
        LastScanTimeText = session.LastScannedAtUtc.HasValue
            ? $"Son tarama: {session.LastScannedAtUtc.Value.ToLocalTime():HH:mm:ss}"
            : "Son tarama: Taranıyor...";

        if (!SystemWarnings.SequenceEqual(session.AccessWarnings))
        {
            SystemWarnings.Clear();
            foreach (var warn in session.AccessWarnings) SystemWarnings.Add(warn);
        }
        HasSystemWarnings = SystemWarnings.Count > 0;

        if (session.LatestQuickInspection is not null)
        {
            var q = session.LatestQuickInspection;
            HasQuickSummaryBanner = true;
            QuickSummaryBannerText = q.BlockedByHazardDeclaration
                ? $"Son hızlı test Engellendi: {q.HazardDeclarationDetail}"
                : $"Son hızlı test ({q.QuickRunId}) — Ön Puan: {(q.PreliminaryScoreOutOf100.HasValue ? $"{q.PreliminaryScoreOutOf100}/100" : "Ölçüm Yok")} • Tam Cihaz Kapsamı: %{q.OverallCoveragePercent} • 8 Kısa Kontrol: %{q.QuickChecklistCompletionPercent} • Süre: {q.ElapsedTotalSeconds} sn";
        }
        else
        {
            HasQuickSummaryBanner = false;
            QuickSummaryBannerText = string.Empty;
        }

        var previouslySelectedId = SelectedDevice?.DeviceId;
        var incomingIds = session.Devices.Select(d => d.DeviceId).ToHashSet();

        for (var i = Devices.Count - 1; i >= 0; i--)
        {
            if (!incomingIds.Contains(Devices[i].DeviceId))
            {
                Devices.RemoveAt(i);
            }
        }

        for (var idx = 0; idx < session.Devices.Count; idx++)
        {
            var model = session.Devices[idx];
            var existingVm = Devices.FirstOrDefault(vm => vm.DeviceId == model.DeviceId);
            if (existingVm is not null)
            {
                existingVm.RefreshFromModel(model);
                var currentIndex = Devices.IndexOf(existingVm);
                if (currentIndex != idx && idx < Devices.Count)
                {
                    Devices.Move(currentIndex, idx);
                }
            }
            else
            {
                Devices.Insert(Math.Min(idx, Devices.Count), new DeviceItemViewModel(model));
            }
        }

        var connected = Devices.Where(d => d.IsConnected).ToList();
        int tested = connected.Count(d => d.TestStatus is DeviceTestStatus.TestedPass or DeviceTestStatus.TestedWithObservations);
        TestedPercent = connected.Count == 0 ? 0 : 100d * tested / connected.Count;
        TestedLabel = $"{tested}/{connected.Count}";
        FlightSummary = $"{connected.Count} bağlı aygıt    •    {session.Attempts.Count} deneme    •    {session.GeneralReports.Count} rapor";
        var last = session.Attempts.LastOrDefault(a => a.TestCode == "İ2" && a.Benchmarks.Count == 3);
        BenchmarkSummary = last is null ? "Bilgisayarın hızını ölçmek için Benchmark sayfasını açın."
            : $"Son benchmark   /   FFT  {last.Benchmarks[0].Median:N0} → {last.Benchmarks[1].Median:N0} çift/sn    •    Bellek  {last.Benchmarks[2].Median:N2} GiB/sn";
        IsEmptyStateVisible = !IsScanning && Devices.Count == 0;

        if (previouslySelectedId is not null)
        {
            var match = Devices.FirstOrDefault(d => d.DeviceId == previouslySelectedId);
            if (match is not null)
            {
                if (SelectedDevice != match) SelectedDevice = match;
                else if (!IsScanning) PopulateSelectedDeviceDetails(match);
            }
        }
    }

    private void PopulateSelectedDeviceDetails(DeviceItemViewModel deviceVm)
    {
        var device = deviceVm.Model;
        SelectedDeviceCategoryName = deviceVm.CategoryName;
        SelectedDeviceTitle = deviceVm.Title;
        SelectedDeviceStatusBadge = deviceVm.StatusBadgeText;
        SelectedDeviceHasAmbiguousMatch = deviceVm.HasAmbiguousPendingMatch;

        DeviceDetailsRefreshed?.Invoke(device);

        // 1. Otomatik özellikler
        SelectedDeviceProperties.Clear();
        SelectedDeviceProperties.Add(new PropertyRowViewModel("Kategori", deviceVm.CategoryName, "Sistem Sınıflandırması"));
        SelectedDeviceProperties.Add(new PropertyRowViewModel("Üretici", deviceVm.ManufacturerText, deviceVm.DataSourceText));
        SelectedDeviceProperties.Add(new PropertyRowViewModel("Model / Tanım", device.Model, deviceVm.DataSourceText));
        SelectedDeviceProperties.Add(new PropertyRowViewModel("Bağlantı Durumu",
            device.ConnectionStatus == DeviceConnectionStatus.Connected ? "Bağlı (Aktif)" : "Bağlantı Kesildi",
            "Otomatik (Anlık Kontrol)"));
        SelectedDeviceProperties.Add(new PropertyRowViewModel("Kalıcı Aygıt Kimliği",
            $"{device.Identity.FingerprintKey} ({(device.Identity.Confidence == IdentityConfidence.Definite ? "Kesin Kimlik" : "Belirsiz Kimlik")})",
            "Domain Kimlik Kuralı"));

        foreach (var kv in device.Properties)
        {
            SelectedDeviceProperties.Add(new PropertyRowViewModel(kv.Key, kv.Value, "Otomatik (Windows / WMI)"));
        }

        if (!string.IsNullOrWhiteSpace(device.MissingDataReason))
        {
            SelectedDeviceProperties.Add(new PropertyRowViewModel(
                "Eksik Veri Açıklaması",
                device.MissingDataReason,
                "Kural: Okunamayan alan 0 veya arıza sayılmaz"));
        }

        // 2. Tanımlı kontroller (süre, aksesuar, izin dahil)
        SelectedDeviceSupportedTests.Clear();
        var tests = _coordinator.GetSupportedTestsForDevice(device);
        foreach (var t in tests)
        {
            SelectedDeviceSupportedTests.Add(t);
        }

        CanRunDisplayFiveColorTest = device.Category == HardwareCategory.Display &&
                                     device.ConnectionStatus == DeviceConnectionStatus.Connected &&
                                     device.DisplayInfo is not null;

        // 3. B05 Puan, Kapsam ve Gerekçe Değerlendirmesi
        var eval = _coordinator.EvaluateComponent(device);
        SelectedScoreDisplayText = eval.ScoreOutOf100.HasValue
            ? $"{eval.ScoreOutOf100.Value} / 100"
            : "Ölçüm Yok";
        SelectedCoverageDisplayText = $"%{eval.CoveragePercent}";
        SelectedRuleVersionText = $"Kural Sürümü: {eval.RuleVersion}";
        SelectedUncertaintyText = eval.UncertaintyExplanation ?? string.Empty;
        HasSelectedUncertainty = !string.IsNullOrWhiteSpace(eval.UncertaintyExplanation);

        HasRecentInterruptionBanner = eval.HasMoreRecentInterruption && !string.IsNullOrWhiteSpace(eval.RecentInterruptionNotice);
        RecentInterruptionBannerText = eval.RecentInterruptionNotice ?? string.Empty;

        SelectedDeviceScoreBreakdowns.Clear();
        foreach (var bd in eval.ControlBreakdowns)
        {
            var statusTr = bd.IsEvaluated ? FormatShortOutcome(bd.Outcome) : "Atlandı / Eksik";
            var weightTr = bd.IsEvaluated
                ? $"{bd.EarnedWeight:0.#} / {bd.ApplicableWeight:0.#} puan"
                : $"- / {bd.ApplicableWeight:0.#} puan";

            SelectedDeviceScoreBreakdowns.Add(new ControlBreakdownItemViewModel(
                bd.TestCode,
                bd.TestTitle,
                statusTr,
                weightTr,
                bd.ExplanationTurkish));
        }

        // 4. B01 Deneme Geçmişi (Son geçerli sonuç ile daha yeni kesintiyi ayrı etiketle!)
        SelectedDeviceAttempts.Clear();
        SelectedDeviceLatestFindings.Clear();

        var attempts = _coordinator.GetAttemptsForDevice(device.DeviceId);
        var latestValidAttempt = attempts.FirstOrDefault(a =>
            a.ExecutionState == AttemptExecutionState.Completed &&
            a.Outcome != FindingOutcome.Unmeasurable);

        foreach (var att in attempts)
        {
            var roleBadge = latestValidAttempt is not null && att.AttemptId == latestValidAttempt.AttemptId
                ? "Son geçerli sonuç, puan buna göre"
                : (att.ExecutionState != AttemptExecutionState.Completed &&
                   (latestValidAttempt is null || att.StartedAtUtc > latestValidAttempt.StartedAtUtc)
                    ? "Yarım kalan deneme, puanı etkilemez"
                    : "Eski kayıt");

            var findingVms = att.DisplayPointFindings
                .Select((f, i) => new FindingItemViewModel(
                    $"Nokta #{i + 1} ({f.FindingId})",
                    $"Piksel: ({f.ReferencePixelX}, {f.ReferencePixelY}) • Oransal: (%{f.NormalizedX * 100:0.0}, %{f.NormalizedY * 100:0.0})",
                    $"İşaretlenen renkler: {f.ObservedColorsTurkish}",
                    f.NormalizedX,
                    f.NormalizedY,
                    "Kaynak: Kullanıcı Gözlemi"))
                .ToList();

            var warningOrMissing = att.InterruptionReason ?? att.MissingDataReason;
            SelectedDeviceAttempts.Add(new AttemptSummaryViewModel(
                att.AttemptId,
                roleBadge,
                $"{att.TestCode} — {att.TestName} (Kural: {att.RuleVersion})",
                $"{att.StartedAtUtc.ToLocalTime():HH:mm:ss}",
                FormatExecutionState(att.ExecutionState),
                FormatOutcome(att.Outcome, att.DisplayPointFindings.Count),
                att.ConditionsSummary ?? "-",
                warningOrMissing,
                !string.IsNullOrWhiteSpace(warningOrMissing),
                findingVms));
        }

        // 5. Son geçerli bulgular ve B04 LiveCharts2 Grafiği
        if (latestValidAttempt is not null)
        {
            foreach (var f in latestValidAttempt.DisplayPointFindings.Select((f, i) => new FindingItemViewModel(
                         $"Nokta Bulgusu #{i + 1} ({f.FindingId})",
                         $"Konum: ({f.ReferencePixelX}, {f.ReferencePixelY}) px  [Oran: %{f.NormalizedX * 100:0.0} x %{f.NormalizedY * 100:0.0}]",
                         $"Gözlemlenen Renkler: {f.ObservedColorsTurkish}",
                         f.NormalizedX,
                         f.NormalizedY,
                         "Kullanıcı Gözlemi")))
            {
                SelectedDeviceLatestFindings.Add(f);
            }

            SelectedDeviceFindingsSummary = latestValidAttempt.MeasuredValueSummary ?? "Kontrol tamamlandı.";

            BuildChartForAttempt(latestValidAttempt);
        }
        else
        {
            SelectedDeviceFindingsSummary = "Henüz ölçüm yok.";
            HasChartData = false;
            MeasurementSeries = Array.Empty<ISeries>();
            ChartCaptionText = "Henüz tamamlanmış ölçüm bulunmadığı için grafik çizilmedi.";
        }

        // 6. B04 Kullanıcı notları ve yerel fotoğraf ekleri
        SelectedDeviceAttachments.Clear();
        foreach (var att in _coordinator.GetAttachmentsForDevice(device.DeviceId))
        {
            var hasPhoto = !string.IsNullOrWhiteSpace(att.LocalPhotoFilePath);
            SelectedDeviceAttachments.Add(new UserAttachmentItemViewModel(
                att.AttachmentId,
                att.CreatedAtUtc.ToLocalTime().ToString("HH:mm:ss"),
                string.IsNullOrWhiteSpace(att.UserNote) ? "(Metin notu yok)" : att.UserNote!,
                hasPhoto ? $"Yerel Fotoğraf: {att.LocalPhotoFilePath}" : string.Empty,
                hasPhoto,
                att.ExcludeFromSharedReport
                    ? "Kişisel, rapora girmez"
                    : "Raporda görünür"));
        }

        // 7. B02 Kaydedilen PDF Raporları listesi
        SelectedDeviceReports.Clear();
        foreach (var rpt in _coordinator.GetReportsForDevice(device.DeviceId))
        {
            var sc = rpt.ScoreOutOf100.HasValue ? $"{rpt.ScoreOutOf100}/100" : "Ölçüm Yok";
            SelectedDeviceReports.Add(new ExportedReportItemViewModel(
                $"{rpt.ReportNumber} • Sürüm v{rpt.VersionNumber} ({rpt.GeneratedAtUtc.ToLocalTime():HH:mm:ss})",
                $"Puan: {sc} • Kapsam: %{rpt.CoveragePercent} • Kural: {rpt.RuleVersion}",
                rpt.ExportedPdfFilePath ?? "-"));
        }
    }

    private void BuildChartForAttempt(DiagnosticAttempt attempt)
    {
        // Klavyede örnekler tuş, pil süresi ve Wi-Fi'de farklı birimlerdeki sonuçlardır; tek eksende çubuk grafik yanıltır.
        if (attempt.TimeSeriesSamples.Count < 2 || attempt.TestCode is "K1" or "B2" or "G2" or "W1")
        {
            HasChartData = false;
            MeasurementSeries = Array.Empty<ISeries>();
            return;
        }

        var labels = attempt.TimeSeriesSamples
            .Select(s => $"{s.ConditionLabel?.Split(' ').FirstOrDefault() ?? s.MetricName}\n({s.TimestampUtc.ToLocalTime():HH:mm:ss})")
            .ToArray();

        // Kural B04: Eksik örnek (Value == null) kesinlikle sıfıra çevrilmez; LiveCharts2 double? içinde null noktaları boşluk olarak bırakır!
        var values = attempt.TimeSeriesSamples
            .Select(s => s.Value)
            .ToArray();

        var unit = attempt.TimeSeriesSamples.FirstOrDefault()?.Unit ?? "birim";

        MeasurementSeries = new ISeries[]
        {
            new ColumnSeries<double?>
            {
                Name = $"{attempt.TestCode} ({unit})",
                Values = values,
                Fill = new SolidColorPaint(new SKColor(210, 137, 131))
            }
        };

        MeasurementXAxes = new ICartesianAxis[]
        {
            new Axis
            {
                Name = "Ölçüm zamanı",
                Labels = labels,
                LabelsPaint = new SolidColorPaint(new SKColor(95, 95, 97)),
                NamePaint = new SolidColorPaint(new SKColor(95, 95, 97)),
                SeparatorsPaint = null,
                TextSize = 11, NameTextSize = 12
            }
        };

        MeasurementYAxes = new ICartesianAxis[]
        {
            new Axis
            {
                Name = $"Ölçüm ({unit})",
                MinLimit = 0,
                LabelsPaint = new SolidColorPaint(new SKColor(95, 95, 97)),
                NamePaint = new SolidColorPaint(new SKColor(95, 95, 97)),
                SeparatorsPaint = new SolidColorPaint(new SKColor(228, 225, 216)),
                MinStep = 1,
                TextSize = 11, NameTextSize = 12
            }
        };

        var missingCount = attempt.TimeSeriesSamples.Count(s => s.Value is null);
        ChartCaptionText = missingCount > 0
            ? $"{attempt.TestName}  ·  {missingCount} eksik örnek"
            : $"{attempt.TestName}  ·  {unit}";
        HasChartData = true;
    }

    private static string FormatShortOutcome(FindingOutcome outcome) => outcome switch
    {
        FindingOutcome.Pass => "Geçti",
        FindingOutcome.ObservationNoted => "Uyarı (Gözlem)",
        FindingOutcome.Warning => "Uyarı",
        FindingOutcome.Issue => "Sorun",
        FindingOutcome.Unmeasurable => "Ölçülemedi",
        FindingOutcome.NotApplicable => "Uygulanamaz",
        _ => outcome.ToString()
    };

    private static string FormatExecutionState(AttemptExecutionState state) => state switch
    {
        AttemptExecutionState.Completed => "İşlem Durumu: Tamamlandı",
        AttemptExecutionState.Cancelled => "İşlem Durumu: İptal Edildi",
        AttemptExecutionState.TimedOut => "İşlem Durumu: Zaman Aşımı",
        AttemptExecutionState.InterruptedByHardwareChange => "İşlem Durumu: Kesildi (Bağlantı Değişti)",
        AttemptExecutionState.Failed => "İşlem Durumu: Hata",
        _ => "İşlem Durumu: Çalışıyor"
    };

    private static string FormatOutcome(FindingOutcome outcome, int findingCount) => outcome switch
    {
        FindingOutcome.Pass => "Bulgu Sonucu: Geçti (Kusur İşaretlenmedi)",
        FindingOutcome.ObservationNoted => $"Bulgu Sonucu: Uyarı ({findingCount} Tekil Nokta Gözlemi)",
        FindingOutcome.Unmeasurable => "Bulgu Sonucu: Ölçülemedi / Eksik",
        FindingOutcome.NotApplicable => "Bulgu Sonucu: Uygulanamaz",
        FindingOutcome.Warning => "Bulgu Sonucu: Uyarı",
        FindingOutcome.Issue => "Bulgu Sonucu: Sorun",
        _ => outcome.ToString()
    };
}
