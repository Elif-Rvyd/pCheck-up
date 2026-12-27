using System.Diagnostics;
using System.Security.Cryptography;
using Ekspertiz.Application.Interfaces;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;

namespace Ekspertiz.Diagnostics.Display;

/// <summary>
/// Faz A, B ve C — Desteklenen test kataloğu ve 8 Hızlı Kontrol (A1, D1, B1, İ1, R1, G1, E1, K1) değerlendirme motoru.
/// </summary>
public sealed class DisplayColorTestEngine : IDisplayColorTestEngine
{
    private static readonly IReadOnlyList<DisplayTestColor> FiveColors = new[]
    {
        DisplayTestColor.Black,
        DisplayTestColor.White,
        DisplayTestColor.Red,
        DisplayTestColor.Green,
        DisplayTestColor.Blue
    };

    public IReadOnlyList<DisplayTestColor> GetStandardFiveColorSequence() => FiveColors;

    public IReadOnlyList<SupportedTestDescriptor> GetSupportedTestsForDevice(HardwareDevice device)
    {
        var isConnected = device.ConnectionStatus == DeviceConnectionStatus.Connected;

        return device.Category switch
        {
            HardwareCategory.Display => new[]
            {
                new SupportedTestDescriptor(
                    TestCode: "E1",
                    Title: "Beş Renk Gözlem Kontrolü (Siyah, Beyaz, Kırmızı, Yeşil, Mavi)",
                    Description: "Seçilen monitörde tam ekran 5 ana renk gösterilir. Gözle fark edilen piksel/leke noktalarını fareyle işaretleyebilirsiniz. Toplam çalışan piksel sayısı iddia edilmez.",
                    IsAvailableInCurrentPhase: isConnected && device.DisplayInfo is not null,
                    UnavailableReason: !isConnected
                        ? "Monitör bağlantısı kesildiği için test başlatılamaz."
                        : (device.DisplayInfo is null ? "Aktif ekran koordinat bilgisi okunamadı." : null),
                    PrimaryDataSource: DataSourceKind.UserObservation,
                    ControlWeight: 6.0,
                    EstimatedDurationSeconds: 45),
                new SupportedTestDescriptor(
                    TestCode: "E2",
                    Title: "Ekran Homojenlik ve Işık Sızması Rehberi",
                    Description: "Karanlık ortam homojenlik ve gri tonlama gözlem kontrolü.",
                    IsAvailableInCurrentPhase: isConnected,
                    UnavailableReason: null,
                    PrimaryDataSource: DataSourceKind.UserObservation,
                    ControlWeight: 3.0,
                    EstimatedDurationSeconds: 40),
                new SupportedTestDescriptor(
                    TestCode: "E3",
                    Title: "Hareket ve Yenileme Akıcılığı Kontrolü",
                    Description: "Etkin Hz doğrulaması ve hareket izi gözlemi.",
                    IsAvailableInCurrentPhase: isConnected,
                    UnavailableReason: null,
                    PrimaryDataSource: DataSourceKind.UserObservation,
                    ControlWeight: 3.0,
                    EstimatedDurationSeconds: 30)
            },
            HardwareCategory.Storage => new[]
            {
                new SupportedTestDescriptor(
                    "D1",
                    "Disk Sağlık Bildirimi (Salt Okunur)",
                    "Diske hiçbir veri yazmadan Windows Storage / SMART sağlık durumunu ve kritik uyarıları denetler.",
                    IsAvailableInCurrentPhase: isConnected,
                    UnavailableReason: !isConnected ? "Disk bağlantısı kesildi." : null,
                    PrimaryDataSource: DataSourceKind.WindowsSystemApi,
                    ControlWeight: 10.0,
                    EstimatedDurationSeconds: 10),
                new SupportedTestDescriptor(
                    "D2",
                    "Geniş Yüzey Okuma ve Sayaç Kontrolü",
                    "Fiziksel yüzey okuma kararlılığı değerlendirmesi.",
                    IsAvailableInCurrentPhase: false,
                    UnavailableReason: "Faz D uzun kontrolüdür (Hızlı test sonrası açık kalır).",
                    PrimaryDataSource: DataSourceKind.WindowsSystemApi,
                    ControlWeight: 6.0,
                    EstimatedDurationSeconds: 90)
            },
            HardwareCategory.Processor => new[]
            {
                new SupportedTestDescriptor(
                    "İ1",
                    "Kısa İşlemci Hesap Doğrulaması",
                    "Çok çekirdekli deterministik asal/hash matematik doğrulaması ile işlemci aritmetik bütünlüğünü sınar.",
                    IsAvailableInCurrentPhase: isConnected,
                    UnavailableReason: null,
                    PrimaryDataSource: DataSourceKind.WindowsSystemApi,
                    ControlWeight: 6.0,
                    EstimatedDurationSeconds: 12),
                new SupportedTestDescriptor(
                    "İ2",
                    "Kontrollü Yük ve Isıl Kısıtlama (Throttling) Testi",
                    "Sıcaklık ve kararlılık eğrisi analizi.",
                    IsAvailableInCurrentPhase: false,
                    UnavailableReason: "Faz D uzun kontrolüdür.",
                    PrimaryDataSource: DataSourceKind.WindowsSystemApi,
                    ControlWeight: 6.0,
                    EstimatedDurationSeconds: 120,
                    PermissionRequirementText: "Derin sıcaklık sensörü için isteğe bağlı yönetici izni")
            },
            HardwareCategory.Memory => new[]
            {
                new SupportedTestDescriptor(
                    "R1",
                    "Hızlı Bellek Yazma / Geri Okuma Doğrulaması",
                    "Ayrılmış güvenli bellek alanında bit desenleri (0x55/0xAA/tersleyen desen) yazıp geri okuyarak doğruluk sınar.",
                    IsAvailableInCurrentPhase: isConnected,
                    UnavailableReason: null,
                    PrimaryDataSource: DataSourceKind.WindowsSystemApi,
                    ControlWeight: 5.0,
                    EstimatedDurationSeconds: 12),
                new SupportedTestDescriptor(
                    "R2",
                    "Geniş Bellek Kapsam Kontrolü",
                    "Genişletilmiş bellek alanı doğrulaması.",
                    IsAvailableInCurrentPhase: false,
                    UnavailableReason: "Faz D uzun kontrolüdür.",
                    PrimaryDataSource: DataSourceKind.WindowsSystemApi,
                    ControlWeight: 5.0,
                    EstimatedDurationSeconds: 90)
            },
            HardwareCategory.Graphics => new[]
            {
                new SupportedTestDescriptor(
                    "G1",
                    "Hafif Sahne, Çözünürlük ve Etkin Hz Doğrulaması",
                    "Çalışan grafik bağdaştırıcısı ile hafif hareketli sahneyi, çözünürlüğü, kare hızını ve kullanıcı gözlemini doğrular.",
                    IsAvailableInCurrentPhase: isConnected,
                    UnavailableReason: null,
                    PrimaryDataSource: DataSourceKind.WindowsSystemApi,
                    ControlWeight: 6.0,
                    EstimatedDurationSeconds: 20),
                new SupportedTestDescriptor(
                    "G2",
                    "Ağır Grafik Testi",
                    "Yük altında hesap doğruluğu, ekran belleği, yavaşlama ve sıcaklık.",
                    IsAvailableInCurrentPhase: isConnected,
                    UnavailableReason: null,
                    PrimaryDataSource: DataSourceKind.WindowsSystemApi,
                    ControlWeight: 6.0,
                    EstimatedDurationSeconds: 120)
            },
            HardwareCategory.PowerAndBattery => new[]
            {
                new SupportedTestDescriptor(
                    "B1",
                    "Batarya Tasarım / Tam Dolum Kapasite Oranı",
                    "Tam dolum kapasitesini tasarım kapasitesine oranlar; anlık şarj yüzdesini ayrı gösterir.",
                    IsAvailableInCurrentPhase: isConnected,
                    UnavailableReason: null,
                    PrimaryDataSource: DataSourceKind.WindowsSystemApi,
                    ControlWeight: 5.0,
                    EstimatedDurationSeconds: 8),
                new SupportedTestDescriptor(
                    "B2",
                    "Batarya Boşalma ve Adaptör Kararlılığı",
                    "Kullanım altında pil eğrisi kontrolü.",
                    IsAvailableInCurrentPhase: false,
                    UnavailableReason: "Faz D uzun kontrolüdür.",
                    PrimaryDataSource: DataSourceKind.WindowsSystemApi,
                    ControlWeight: 3.0,
                    EstimatedDurationSeconds: 120)
            },
            HardwareCategory.Cooling => new[]
            {
                new SupportedTestDescriptor(
                    "S1",
                    "Fan Tepkisi ve Soğutma Gözlemi",
                    "Desteklenen sensörlerle ve kullanıcı ses/ısı gözlemiyle soğutma kontrolü.",
                    IsAvailableInCurrentPhase: false,
                    UnavailableReason: "Faz D kapsamında etkinleşecektir.",
                    PrimaryDataSource: DataSourceKind.WindowsSystemApi,
                    ControlWeight: 10.0,
                    EstimatedDurationSeconds: 60)
            },
            HardwareCategory.Peripheral when device.CapacityOrSpec == "Wi-Fi" => new[]
            {
                new SupportedTestDescriptor(
                    "W1",
                    "Wi-Fi Sinyali, Hızı ve Kopma",
                    "Bağlı ağda sinyali, bağlantı hızını, kopmaları ve yanıt süresini ölçer.",
                    IsAvailableInCurrentPhase: isConnected,
                    UnavailableReason: null,
                    PrimaryDataSource: DataSourceKind.WindowsSystemApi,
                    ControlWeight: 3.0,
                    EstimatedDurationSeconds: 60)
            },
            HardwareCategory.Peripheral => new[]
            {
                new SupportedTestDescriptor(
                    "K1",
                    "Hızlı Klavye Tuş Basma / Bırakma Kontrolü",
                    "Harf, rakam, boşluk, Enter, silme, Shift ve yön tuşlarında basma ve bırakmayı doğrular (yazılan metin saklanmaz).",
                    IsAvailableInCurrentPhase: isConnected,
                    UnavailableReason: null,
                    PrimaryDataSource: DataSourceKind.UserObservation,
                    ControlWeight: 3.0,
                    EstimatedDurationSeconds: 40),
                new SupportedTestDescriptor(
                    "K2",
                    "Tam Klavye, Fare Hz/DPI ve Dokunmatik Harita",
                    "Tüm tuşlar ve işaretleme aygıtı hassasiyet kontrolü.",
                    IsAvailableInCurrentPhase: false,
                    UnavailableReason: "Faz D uzun kontrolüdür.",
                    PrimaryDataSource: DataSourceKind.UserObservation,
                    ControlWeight: 2.0,
                    EstimatedDurationSeconds: 90)
            },
            _ => new[]
            {
                new SupportedTestDescriptor(
                    "A1",
                    "Etkin Aygıt Durumu ve İzinli Hata Geçmişi Taraması",
                    "Anakart/PnP aygıt uyarılarını ve izinli sistem hata geçmişini kapsadığı tarih aralığıyla özetler.",
                    IsAvailableInCurrentPhase: isConnected,
                    UnavailableReason: null,
                    PrimaryDataSource: DataSourceKind.WmiCim,
                    ControlWeight: 5.0,
                    EstimatedDurationSeconds: 10),
                new SupportedTestDescriptor(
                    "A2",
                    "Güç Koşulu ve Fiziksel Kasa / Soket Rehberi",
                    "Kasa, menteşe, tamir izi ve soket incelemesi.",
                    IsAvailableInCurrentPhase: false,
                    UnavailableReason: "Faz D kapsamında etkinleşecektir.",
                    PrimaryDataSource: DataSourceKind.UserObservation,
                    ControlWeight: 3.0,
                    EstimatedDurationSeconds: 60)
            }
        };
    }

    public DiagnosticAttempt EvaluateAndBuildColorTestAttempt(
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
        string? interruptionReason = null)
    {
        var mergedFindings = DisplayPointDeduplicationRule.MergeMarksIntoFindings(rawMarks);
        var display = displayDevice.DisplayInfo;

        var outcome = FindingOutcome.Unmeasurable;
        if (executionState == AttemptExecutionState.Completed)
        {
            outcome = mergedFindings.Count > 0
                ? FindingOutcome.ObservationNoted
                : (skippedColors.Count >= FiveColors.Count ? FindingOutcome.Unmeasurable : FindingOutcome.Pass);
        }

        var resolutionText = display is not null
            ? $"{display.WidthPx}x{display.HeightPx} @ {display.RefreshRateHz} Hz"
            : "Çözünürlük bilgisi yok";

        var conditions = $"Panel: {displayDevice.DisplayTitle} | Mod: {resolutionText} | İncelenen renk: {shownColors.Count}/5 | Atlanan renk: {skippedColors.Count}";
        var valueSummary = executionState != AttemptExecutionState.Completed
            ? "Ekran kontrolü tamamlanmadı."
            : shownColors.Count == 0 ? "Renk kontrolü atlandı."
            : DisplayPointDeduplicationRule.DescribeMarks(mergedFindings.Count, display?.WidthPx, display?.HeightPx)
              + $" ({shownColors.Count}/5 renk incelendi).";

        var attempt = new DiagnosticAttempt
        {
            AttemptId = NewAttemptId("E1"),
            SessionId = sessionId,
            DeviceId = displayDevice.DeviceId,
            DeviceIdentitySnapshot = displayDevice.Identity,
            TestCode = "E1",
            TestName = "Beş Renk Gözlem Kontrolü",
            RuleVersion = QuickInspectionScoringRule.CurrentRuleVersion,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = endedAtUtc,
            ExecutionState = executionState,
            Outcome = outcome,
            Source = DataSourceKind.UserObservation,
            MeasurementUnit = "İşaretlenen nokta (adet)",
            ConditionsSummary = conditions,
            MeasuredValueSummary = valueSummary,
            MissingDataReason = skippedColors.Count > 0
                ? $"Onaylanmayan/atlanan desenler ({string.Join(", ", skippedColors.Select(DisplayPointObservationFinding.ToTurkishColorName))}) eksik kaydedildi."
                : null,
            InterruptionReason = interruptionReason,
            PanelWidthPx = display?.WidthPx,
            PanelHeightPx = display?.HeightPx,
            RefreshRateHz = display?.RefreshRateHz,
            GeneralObservationNote = string.IsNullOrWhiteSpace(generalObservationNote) ? null : generalObservationNote.Trim()
        };

        attempt.ShownColors.AddRange(shownColors.Distinct());
        attempt.SkippedColors.AddRange(skippedColors.Distinct());
        attempt.DisplayPointFindings.AddRange(mergedFindings);

        if (stepSamples.Count > 0)
        {
            attempt.TimeSeriesSamples.AddRange(stepSamples);
        }
        else
        {
            var stepOffset = 0;
            foreach (var color in FiveColors)
            {
                stepOffset++;
                var colorTr = DisplayPointObservationFinding.ToTurkishColorName(color);
                var isSkipped = skippedColors.Contains(color) && !rawMarks.Any(m => m.Color == color);
                var sampleTime = startedAtUtc.AddSeconds(stepOffset * 2);

                if (isSkipped)
                {
                    attempt.TimeSeriesSamples.Add(new TimeSeriesSample(
                        sampleTime, $"E1 ({colorTr})", null, "adet", DataSourceKind.UserObservation,
                        $"{colorTr} (Atlandı)", "Onaylanmayan desen eksik kaydedildi"));
                }
                else if (shownColors.Contains(color))
                {
                    attempt.TimeSeriesSamples.Add(new TimeSeriesSample(
                        sampleTime, $"E1 ({colorTr})", rawMarks.Count(m => m.Color == color), "adet",
                        DataSourceKind.UserObservation, $"{colorTr} ({resolutionText})"));
                }
            }
        }

        return attempt;
    }

    public DiagnosticAttempt EvaluateSystemHealthA1(
        string sessionId,
        HardwareDevice motherboardDevice,
        SystemDeviceHealthSnapshot snapshot,
        DateTimeOffset startedAtUtc)
    {
        var now = DateTimeOffset.UtcNow;
        var hasDeviceWarnings = snapshot.ProblematicPnpDeviceCount > 0 || snapshot.RecentCriticalOrErrorEventCount > 0;
        var outcome = hasDeviceWarnings ? FindingOutcome.Warning : FindingOutcome.Pass;

        var rangeText = snapshot.EventHistoryOldestUtc.HasValue && snapshot.EventHistoryNewestUtc.HasValue
            ? $"Kapsanan tarih aralığı: {snapshot.EventHistoryOldestUtc.Value.ToLocalTime():dd.MM.yyyy} – {snapshot.EventHistoryNewestUtc.Value.ToLocalTime():dd.MM.yyyy}"
            : "Olay geçmişi tarih aralığı okunamadı";

        var summary = hasDeviceWarnings
            ? $"Etkin aygıt uyarısı: {snapshot.ProblematicPnpDeviceCount} adet | Donanım/Güç hata kaydı: {snapshot.RecentCriticalOrErrorEventCount} adet ({rangeText})."
            : $"Etkin aygıt sorunu görülmedi; kritik sistem hata kaydı yok ({rangeText}).";

        if (snapshot.ProblematicDevicesSummary.Count > 0)
        {
            summary += $" Aygıtlar: {string.Join("; ", snapshot.ProblematicDevicesSummary.Take(3))}";
        }

        var attempt = new DiagnosticAttempt
        {
            AttemptId = NewAttemptId("A1"),
            SessionId = sessionId,
            DeviceId = motherboardDevice.DeviceId,
            DeviceIdentitySnapshot = motherboardDevice.Identity,
            TestCode = "A1",
            TestName = "Anakart ve Etkin Aygıt Durumu",
            RuleVersion = QuickInspectionScoringRule.CurrentRuleVersion,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = now,
            ExecutionState = AttemptExecutionState.Completed,
            Outcome = outcome,
            Source = DataSourceKind.WmiCim,
            MeasurementUnit = "uyarı sayısı (adet)",
            ConditionsSummary = $"{rangeText} | {snapshot.MissingHistoryPeriodNote}",
            MeasuredValueSummary = summary,
            MissingDataReason = snapshot.AccessRestrictionNote ?? snapshot.MissingHistoryPeriodNote
        };

        attempt.TimeSeriesSamples.Add(new TimeSeriesSample(now, "PnP Aygıt Uyarıları", snapshot.ProblematicPnpDeviceCount, "adet", DataSourceKind.WmiCim, "Aygıt Yöneticisi"));
        attempt.TimeSeriesSamples.Add(new TimeSeriesSample(now, "Kritik Olay Kayıtları", snapshot.RecentCriticalOrErrorEventCount, "adet", DataSourceKind.WindowsSystemApi, rangeText));
        return attempt;
    }

    public DiagnosticAttempt EvaluateDiskHealthD1(
        string sessionId,
        HardwareDevice storageDevice,
        IReadOnlyList<DiskReadOnlyHealthRecord> records,
        DateTimeOffset startedAtUtc)
    {
        var now = DateTimeOffset.UtcNow;
        var matched = records.FirstOrDefault(r =>
                          !string.IsNullOrWhiteSpace(r.SerialNumber) &&
                          string.Equals(r.SerialNumber, storageDevice.Identity.SerialNumber, StringComparison.OrdinalIgnoreCase))
                      ?? records.FirstOrDefault(r =>
                          !string.IsNullOrWhiteSpace(r.Model) &&
                          storageDevice.Model.Contains(r.Model, StringComparison.OrdinalIgnoreCase))
                      ?? records.FirstOrDefault();

        FindingOutcome outcome;
        string summary;
        string? missing = null;

        if (matched is null || !matched.IsReadable)
        {
            outcome = FindingOutcome.Unmeasurable;
            summary = "Disk sağlık bildirimi standart kullanıcı yetkisiyle okunamadı (Arızalı sayılmaz; diske yazma yapılmadı).";
            missing = matched?.MissingReason ?? "Denetleyici SMART/HealthStatus verisini paylaşmadı.";
        }
        else if (matched.HasCriticalWarning)
        {
            outcome = FindingOutcome.Issue;
            summary = $"Kritik disk sağlık uyarısı algılandı: {matched.HealthStatusText} ({matched.OperationalStatusText}) — Diske yazma yapılmadı.";
        }
        else
        {
            outcome = FindingOutcome.Pass;
            summary = $"Disk sağlık bildirimi: {matched.HealthStatusText} (Diske hiçbir veri yazılmadan salt okunur doğrulandı).";
        }

        var attempt = new DiagnosticAttempt
        {
            AttemptId = NewAttemptId("D1"),
            SessionId = sessionId,
            DeviceId = storageDevice.DeviceId,
            DeviceIdentitySnapshot = storageDevice.Identity,
            TestCode = "D1",
            TestName = "Disk Sağlık Bildirimi (Salt Okunur)",
            RuleVersion = QuickInspectionScoringRule.CurrentRuleVersion,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = now,
            ExecutionState = AttemptExecutionState.Completed,
            Outcome = outcome,
            Source = DataSourceKind.WindowsSystemApi,
            MeasurementUnit = "sağlık durumu",
            ConditionsSummary = $"Salt okunur mod (Diske yazma yok) | Kaynak: {matched?.DataSourceDetail ?? "WMI"}",
            MeasuredValueSummary = summary,
            MissingDataReason = missing
        };

        attempt.TimeSeriesSamples.Add(new TimeSeriesSample(
            now,
            "Kritik Uyarı Sayısı",
            matched is { IsReadable: true } ? (matched.HasCriticalWarning ? 1 : 0) : null,
            "adet",
            DataSourceKind.WindowsSystemApi,
            matched?.HealthStatusText ?? "Ölçülemedi",
            missing));
        if (matched is { TotalBytes: > 0, FreeBytes: >= 0 })
        {
            double free = matched.FreeBytes.Value / 1e9, total = matched.TotalBytes.Value / 1e9;
            attempt.TimeSeriesSamples.Add(new(now, "Boş Alan", free, "GB", DataSourceKind.WindowsSystemApi, "Bölümlerin toplamı"));
            attempt.TimeSeriesSamples.Add(new(now, "Toplam Alan", total, "GB", DataSourceKind.WindowsSystemApi, "Bölümlerin toplamı"));
            attempt.MeasuredValueSummary += $" {total:0} GB alanın {free:0.0} GB'ı boş.";
        }

        return attempt;
    }

    public DiagnosticAttempt EvaluateBatteryHealthB1(
        string sessionId,
        HardwareDevice powerDevice,
        BatteryHealthSnapshot snapshot,
        DateTimeOffset startedAtUtc)
    {
        var now = DateTimeOffset.UtcNow;
        FindingOutcome outcome;
        string summary;
        string? missing = null;

        if (!snapshot.BatteryPresent || powerDevice.DeviceId == "DEV-PWR-ACONLY")
        {
            outcome = FindingOutcome.NotApplicable;
            summary = "Batarya bulunmuyor (Masaüstü / yalnızca AC güç). 8 puanlık pil grubu kapsamdan çıkarıldı.";
        }
        else if (!snapshot.WearRatioFullToDesignPercent.HasValue)
        {
            // Kabul Kriteri 2: Okunamayan pil ASLA arızalı sayılmaz!
            outcome = FindingOutcome.Unmeasurable;
            var chargeText = snapshot.EstimatedChargeRemainingPercent.HasValue
                ? $"Anlık şarj: %{snapshot.EstimatedChargeRemainingPercent.Value}"
                : "Anlık şarj okunamadı";
            summary = $"Tam dolum / tasarım kapasitesi oranı okunamadı (Arızalı sayılmaz). {chargeText}.";
            missing = snapshot.UnreadableReason ?? "Pil kontrolcüsü mWh kapasite değerlerini raporlamadı.";
        }
        else
        {
            var ratio = snapshot.WearRatioFullToDesignPercent.Value;
            var chargePart = snapshot.EstimatedChargeRemainingPercent.HasValue
                ? $"Anlık Şarj: %{snapshot.EstimatedChargeRemainingPercent.Value} ({(snapshot.IsChargingOrOnAc == true ? "AC/Şarjda" : "Pilde")})"
                : "Anlık Şarj: Belirtilmedi";

            if (ratio >= 75.0)
            {
                outcome = FindingOutcome.Pass;
            }
            else if (ratio >= 55.0)
            {
                outcome = FindingOutcome.Warning;
            }
            else
            {
                outcome = FindingOutcome.Issue;
            }

            summary = $"Kapasite Oranı: %{ratio:0.0} (Tam Dolum: {snapshot.FullChargeCapacityMilliWattHours} mWh / Tasarım: {snapshot.DesignCapacityMilliWattHours} mWh) • {chargePart}";
        }

        var attempt = new DiagnosticAttempt
        {
            AttemptId = NewAttemptId("B1"),
            SessionId = sessionId,
            DeviceId = powerDevice.DeviceId,
            DeviceIdentitySnapshot = powerDevice.Identity,
            TestCode = "B1",
            TestName = "Batarya Kapasite Oranı Kontrolü",
            RuleVersion = QuickInspectionScoringRule.CurrentRuleVersion,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = now,
            ExecutionState = AttemptExecutionState.Completed,
            Outcome = outcome,
            Source = DataSourceKind.WindowsSystemApi,
            MeasurementUnit = "% kapasite sağlığı",
            ConditionsSummary = snapshot.DataSourceDetail,
            MeasuredValueSummary = summary,
            MissingDataReason = missing
        };

        if (snapshot.BatteryPresent)
        {
            attempt.TimeSeriesSamples.Add(new TimeSeriesSample(
                now, "Tam Dolum / Tasarım Oranı", snapshot.WearRatioFullToDesignPercent, "%",
                DataSourceKind.WindowsSystemApi, "Batarya Sağlığı", missing));
            attempt.TimeSeriesSamples.Add(new TimeSeriesSample(
                now, "Anlık Şarj Doluluğu", snapshot.EstimatedChargeRemainingPercent, "%",
                DataSourceKind.WindowsSystemApi, "Anlık Şarj (Ayrı Gösterim)"));
        }

        return attempt;
    }

    /// <summary>
    /// C04 — İ1: Tüm mantıksal çekirdeklerde deterministik SHA-256 ve kayan nokta / tamsayı matris doğrulaması çalıştırır.
    /// Her çekirdek aynı girdiden beklenen özeti üretmezse hesap hatası (Issue) bildirir.
    /// </summary>
    public Task<DiagnosticAttempt> RunCpuMathVerificationI1Async(
        string sessionId,
        HardwareDevice cpuDevice,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var started = DateTimeOffset.UtcNow;
            var sw = Stopwatch.StartNew();
            var logicalCores = Math.Max(1, Environment.ProcessorCount);

            // Referans özeti tek iş parçacığında hesapla
            var expectedDigest = ComputeDeterministicCpuBlock(seedOffset: 17, iterations: 18_000);
            var mismatchCount = 0;

            Parallel.For(0, logicalCores * 4, new ParallelOptions { CancellationToken = cancellationToken }, workerIndex =>
            {
                var actual = ComputeDeterministicCpuBlock(seedOffset: 17, iterations: 18_000);
                if (actual != expectedDigest)
                {
                    Interlocked.Increment(ref mismatchCount);
                }
            });

            sw.Stop();
            var ended = DateTimeOffset.UtcNow;
            var passed = mismatchCount == 0;

            var summary = passed
                ? $"Doğruluk testi geçti: {logicalCores} mantıksal işlemcide {logicalCores * 4} paralel matematik/SHA-256 bloğu hatasız doğrulandı ({sw.ElapsedMilliseconds} ms)."
                : $"KRİTİK: İşlemci hesap doğrulamasında {mismatchCount} adet tutarsız blok saptandı!";

            var attempt = new DiagnosticAttempt
            {
                AttemptId = NewAttemptId("I1"),
                SessionId = sessionId,
                DeviceId = cpuDevice.DeviceId,
                DeviceIdentitySnapshot = cpuDevice.Identity,
                TestCode = "İ1",
                TestName = "İşlemci Kısa Hesap Doğrulaması",
                RuleVersion = QuickInspectionScoringRule.CurrentRuleVersion,
                StartedAtUtc = started,
                EndedAtUtc = ended,
                ExecutionState = AttemptExecutionState.Completed,
                Outcome = passed ? FindingOutcome.Pass : FindingOutcome.Issue,
                Source = DataSourceKind.WindowsSystemApi,
                MeasurementUnit = "hatalı blok (adet)",
                ConditionsSummary = $"Mantıksal İşlemci: {logicalCores} | Blok: {logicalCores * 4} | Süre: {sw.ElapsedMilliseconds} ms",
                MeasuredValueSummary = summary
            };

            attempt.TimeSeriesSamples.Add(new TimeSeriesSample(
                ended, "Hesap Tutarsızlığı", mismatchCount, "adet", DataSourceKind.WindowsSystemApi, $"{logicalCores} çekirdek doğrulaması"));
            return attempt;
        }, cancellationToken);
    }

    /// <summary>
    /// C04 — R1: Ayrılmış güvenli bellek alanında (varsayılan 64 MB) 3 farklı bit deseni (0x55, 0xAA ve adres tabanlı yürüyen desen)
    /// yazıp geri okuyarak bellek bütünlüğünü doğrular ve alanı anında serbest bırakır.
    /// </summary>
    public Task<DiagnosticAttempt> RunMemoryReadWriteVerificationR1Async(
        string sessionId,
        HardwareDevice ramDevice,
        int megabytesToTest = 64,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var started = DateTimeOffset.UtcNow;
            var safeMb = Math.Clamp(megabytesToTest, 16, 256);
            var totalBytes = safeMb * 1024 * 1024;
            var ulongCount = totalBytes / sizeof(ulong);
            var sw = Stopwatch.StartNew();

            long bitErrorCount = 0;
            var samples = new List<TimeSeriesSample>();

            ulong[]? buffer = null;
            try
            {
                buffer = GC.AllocateUninitializedArray<ulong>(ulongCount, pinned: false);

                ulong[] patterns =
                {
                    0x5555555555555555UL,
                    0xAAAAAAAAAAAAAAAAUL,
                    0xF0F0F0F00F0F0F0FUL
                };

                for (var pIdx = 0; pIdx < patterns.Length; pIdx++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var basePattern = patterns[pIdx];
                    long passErrors = 0;

                    for (var i = 0; i < buffer.Length; i++)
                    {
                        buffer[i] = basePattern ^ (ulong)i;
                    }

                    for (var i = 0; i < buffer.Length; i++)
                    {
                        if (buffer[i] != (basePattern ^ (ulong)i))
                        {
                            passErrors++;
                        }
                    }

                    bitErrorCount += passErrors;
                    samples.Add(new TimeSeriesSample(
                        DateTimeOffset.UtcNow,
                        $"R1 Desen #{pIdx + 1}",
                        passErrors,
                        "hata",
                        DataSourceKind.WindowsSystemApi,
                        $"{safeMb} MB Yaz/Oku"));
                }
            }
            finally
            {
                buffer = null;
            }

            sw.Stop();
            var ended = DateTimeOffset.UtcNow;
            var passed = bitErrorCount == 0;

            // Hız yalnızca kısa kontrolde ölçülür; geniş kontrol doğruluk içindir.
            List<BenchmarkSeries> speeds = passed && safeMb <= 64 ? Ekspertiz.Diagnostics.Deep.ThroughputProbe.Memory(cancellationToken) : [];

            var summary = passed
                ? $"Denenen {safeMb} MB güvenli bellek alanında 3 ayrı bit deseni yazma ve geri okuma hatasız tamamlandı ({sw.ElapsedMilliseconds} ms)."
                : $"KRİTİK: {safeMb} MB bellek yazma/geri okuma sırasında {bitErrorCount} adet bit uyuşmazlığı saptandı!";

            var attempt = new DiagnosticAttempt
            {
                AttemptId = NewAttemptId("R1"),
                SessionId = sessionId,
                DeviceId = ramDevice.DeviceId,
                DeviceIdentitySnapshot = ramDevice.Identity,
                TestCode = "R1",
                TestName = "Bellek (RAM) Yazma ve Geri Okuma Kontrolü",
                RuleVersion = QuickInspectionScoringRule.CurrentRuleVersion,
                StartedAtUtc = started,
                EndedAtUtc = ended,
                ExecutionState = AttemptExecutionState.Completed,
                Outcome = passed ? FindingOutcome.Pass : FindingOutcome.Issue,
                Source = DataSourceKind.WindowsSystemApi,
                MeasurementUnit = "hata (adet)",
                ConditionsSummary = $"Denenen Bellek: {safeMb} MB (3 Desen) | Süre: {sw.ElapsedMilliseconds} ms",
                MeasuredValueSummary = summary
            };

            attempt.Benchmarks.AddRange(speeds);
            if (speeds.Count > 0)
                attempt.MeasuredValueSummary += " " + string.Join(" • ", speeds.Select(s => $"{s.Name} {s.Median:0.0} {s.Unit}")) + ".";
            attempt.TimeSeriesSamples.AddRange(samples);
            return attempt;
        }, cancellationToken);
    }

    /// <summary>
    /// C05 — G1: Çalışan grafik aygıtı, hafif sahne FPS ölçümü, çözünürlük, etkin Hz, kullanıcı gözlemi ve çift GPU varsa belirsiz eşleşme notunu kaydeder.
    /// </summary>
    public DiagnosticAttempt EvaluateGraphicsSceneG1(
        string sessionId,
        HardwareDevice gpuDevice,
        DisplayDescriptor? activeDisplay,
        double measuredAverageFps,
        bool userConfirmedSmoothScene,
        bool userReportedArtifact,
        bool adapterToDisplayMappingAmbiguous,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endedAtUtc,
        GraphicsRenderCheck? renderCheck = null)
    {
        // Yuvarlama ve renk yönetimi birkaç pikseli oynatabilir.
        bool wrongColors = renderCheck is { CheckedPixels: > 0 } && renderCheck.WrongPixels > renderCheck.CheckedPixels * .001;
        var resHz = activeDisplay is not null
            ? $"{activeDisplay.WidthPx}x{activeDisplay.HeightPx} @ {activeDisplay.RefreshRateHz} Hz"
            : "Çözünürlük okunamadı";

        FindingOutcome outcome;
        if (userReportedArtifact || wrongColors)
        {
            outcome = FindingOutcome.Issue;
        }
        else if (!userConfirmedSmoothScene)
        {
            outcome = FindingOutcome.Unmeasurable;
        }
        else if (!double.IsFinite(measuredAverageFps) || measuredAverageFps <= 0)
        {
            outcome = FindingOutcome.Unmeasurable;
        }
        else if (measuredAverageFps < 20.0)
        {
            outcome = FindingOutcome.Warning;
        }
        else
        {
            outcome = FindingOutcome.Pass;
        }

        var ambiguityText = adapterToDisplayMappingAmbiguous
            ? " (Not: Sistemde birden fazla grafik bağdaştırıcısı bulunduğu için masaüstü penceresini hangi GPU'nun işlediği Windows kompozitörüne bağlıdır; belirsiz eşleşme belirtildi.)"
            : string.Empty;

        var cadence = double.IsFinite(measuredAverageFps) && measuredAverageFps > 0
            ? $"WinUI {measuredAverageFps:0.0} kare/sn" : "Yeterli çizim örneği yok";
        var summary = userReportedArtifact
            ? $"Kullanıcı hafif grafik sahnesinde görüntü bozulması/titreme bildirdi ({resHz}, {cadence}).{ambiguityText}"
            : (!userConfirmedSmoothScene
                ? $"Grafik sahnesi gözlemi kullanıcı tarafından atlandı ({resHz})."
                : $"Sahne gözlemi olumlu: {gpuDevice.DisplayTitle} • {resHz} • {cadence}.{ambiguityText}");
        if (renderCheck is { CheckedPixels: > 0 } check)
        {
            if (!userReportedArtifact) summary = $"Otomatik ölçüm: {gpuDevice.DisplayTitle} • {resHz} • {cadence}.{ambiguityText}";
            summary += $" Renk denetimi: {check.CheckedPixels:N0} pikselin {check.WrongPixels:N0} tanesi yanlış.";
        }

        var attempt = new DiagnosticAttempt
        {
            AttemptId = NewAttemptId("G1"),
            SessionId = sessionId,
            DeviceId = gpuDevice.DeviceId,
            DeviceIdentitySnapshot = gpuDevice.Identity,
            TestCode = "G1",
            TestName = "Grafik Hafif Sahne ve Etkin Hz Doğrulaması",
            RuleVersion = QuickInspectionScoringRule.CurrentRuleVersion,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = endedAtUtc,
            ExecutionState = AttemptExecutionState.Completed,
            Outcome = outcome,
            Source = DataSourceKind.WindowsSystemApi,
            MeasurementUnit = "FPS",
            ConditionsSummary = $"Kart: {gpuDevice.DisplayTitle} | Çıkış: {resHz}{(adapterToDisplayMappingAmbiguous ? " | Çift GPU Eşleşmesi: Belirsiz" : "")}",
            MeasuredValueSummary = summary,
            MissingDataReason = !userConfirmedSmoothScene && !userReportedArtifact ? "Kullanıcı sahne gözlemini onaylamadan atladı." : null,
            PanelWidthPx = activeDisplay?.WidthPx,
            PanelHeightPx = activeDisplay?.HeightPx,
            RefreshRateHz = activeDisplay?.RefreshRateHz
        };

        attempt.TimeSeriesSamples.Add(new TimeSeriesSample(
            endedAtUtc, "Hafif Sahne Akıcılığı", measuredAverageFps > 0 ? Math.Round(measuredAverageFps, 1) : null, "FPS",
            DataSourceKind.WindowsSystemApi, resHz));
        if (renderCheck is { CheckedPixels: > 0 })
        {
            attempt.TimeSeriesSamples.Add(new(endedAtUtc, "Denetlenen Piksel", renderCheck.CheckedPixels, "adet", DataSourceKind.WindowsSystemApi, resHz));
            attempt.TimeSeriesSamples.Add(new(endedAtUtc, "Yanlış Piksel", renderCheck.WrongPixels, "adet", DataSourceKind.WindowsSystemApi, resHz));
        }
        return attempt;
    }

    /// <summary>
    /// C07 — K1: Klavyede harf, rakam, boşluk, Enter, silme, Shift ve yön tuşlarının basma (KeyDown) ve bırakma (KeyUp) doğrulaması.
    /// Kurallar:
    /// - Yazılan hiçbir metin saklanmaz!
    /// - Atlanan tuş ASLA arızalı sayılmaz (kapsamda eksik tutulur).
    /// - Yalnızca basılıp bırakılmayan (takılı kalan / şüpheli) tuş tekrar denendikten sonra hâlâ yarım kaldıysa Uyarı üretir.
    /// </summary>
    public DiagnosticAttempt EvaluateKeyboardCheckK1(
        string sessionId,
        HardwareDevice keyboardDevice,
        IReadOnlyList<KeyboardKeyCheckResult> keyResults,
        DateTimeOffset startedAtUtc,
        DateTimeOffset endedAtUtc,
        double? reportRateHz = null)
    {
        var total = keyResults.Count;
        var verified = keyResults.Count(k => k.IsFullyVerified);
        var skipped = keyResults.Count(k => k.WasSkippedByUser && !k.IsFullyVerified);
        var stuckOrPartial = keyResults.Where(k => !k.IsFullyVerified && !k.WasSkippedByUser && (k.KeyDownVerified || k.KeyUpVerified)).ToList();
        var dead = keyResults.Where(k => k.ReportedDead).ToList();

        FindingOutcome outcome;
        if (dead.Count > 0)
        {
            outcome = FindingOutcome.Issue;
        }
        else if (verified == 0 && stuckOrPartial.Count == 0)
        {
            outcome = FindingOutcome.Unmeasurable;
        }
        else if (stuckOrPartial.Count > 0)
        {
            outcome = FindingOutcome.Warning;
        }
        else
        {
            // Tamamlanan tüm tuşlar hem basma hem bırakmayı geçti; atlanan tuşlar varsa arızalı sayılmaz, kısmi kapsam olur!
            outcome = FindingOutcome.Pass;
        }

        var summary = dead.Count > 0
            ? $"{verified}/{total} tuş çalışıyor; çalışmayan: {string.Join(", ", dead.Select(k => k.KeyLabel))}."
              + (stuckOrPartial.Count > 0 ? $" Takılan veya çift basan: {string.Join(", ", stuckOrPartial.Select(k => k.KeyLabel))}." : "")
              + (skipped > 0 ? $" Denenmeyen: {skipped}." : "")
            : verified == 0 && stuckOrPartial.Count == 0
            ? "Klavye tuş kontrolü kullanıcı tarafından tamamen atlandı (Arızalı sayılmaz)."
            : (stuckOrPartial.Count > 0
                ? $"{verified}/{total} örnek tuş doğrulandı; {stuckOrPartial.Count} tuşta bırakma/basma şüpheli kaldı ({string.Join(", ", stuckOrPartial.Select(s => s.KeyLabel))}). Atlanan: {skipped}."
                : $"{verified}/{total} örnek tuşta basma ve bırakma doğrulandı.{(skipped > 0 ? $" Atlanan {skipped} tuş arızalı sayılmadı (kısmi kapsam)." : "")} Yazılan hiçbir metin saklanmadı.");

        // Tuş örnekleri sayılarak değerlendirildiği için hız ayrı örnek değil, özetin parçasıdır.
        if (reportRateHz is { } rate) summary += FormattableString.Invariant($" Klavye hızı: ~{rate:0} Hz.");

        var attempt = new DiagnosticAttempt
        {
            AttemptId = NewAttemptId("K1"),
            SessionId = sessionId,
            DeviceId = keyboardDevice.DeviceId,
            DeviceIdentitySnapshot = keyboardDevice.Identity,
            TestCode = "K1",
            TestName = "Klavye Basma ve Bırakma Kontrolü",
            RuleVersion = QuickInspectionScoringRule.CurrentRuleVersion,
            StartedAtUtc = startedAtUtc,
            EndedAtUtc = endedAtUtc,
            ExecutionState = AttemptExecutionState.Completed,
            Outcome = outcome,
            Source = DataSourceKind.UserObservation,
            MeasurementUnit = "tuş doğrulaması",
            ConditionsSummary = $"Örnek Tuş Sayısı: {total} | Doğrulanan: {verified} | Atlanan: {skipped} | Gizlilik: Yazılan metin saklanmaz",
            MeasuredValueSummary = summary,
            MissingDataReason = skipped > 0 ? $"{skipped} adet örnek tuş kullanıcı tarafından atlandı (arızalı sayılmaz)." : null
        };

        foreach (var k in keyResults)
        {
            // Atlanan tuş null bırakılır (0'a çevrilmez!); tam doğrulanan 1, yarım/şüpheli 0.5
            double? sampleVal = k.ReportedDead ? 0.0 : k.IsFullyVerified
                ? 1.0
                : (k.KeyDownVerified || k.KeyUpVerified ? 0.5 : null);

            attempt.TimeSeriesSamples.Add(new TimeSeriesSample(
                endedAtUtc,
                $"Tuş [{k.KeyLabel}]",
                sampleVal,
                "durum",
                DataSourceKind.UserObservation,
                k.KeyGroup,
                sampleVal is null ? "Atlandı / Basılmadı" : k.ReportedDead ? "Çalışmıyor" : k.Bounces ? "Çift basıyor" : null));
        }

        return attempt;
    }

    private static string ComputeDeterministicCpuBlock(int seedOffset, int iterations)
    {
        Span<byte> data = stackalloc byte[64];
        double acc = 1.61803398875 + seedOffset;
        for (var i = 0; i < iterations; i++)
        {
            acc = Math.Sin(acc) * 1.41421356 + Math.Cos(i * 0.013);
            data[i & 63] ^= (byte)(((int)(acc * 100_000) + i) & 0xFF);
        }

        var hash = SHA256.HashData(data);
        return Convert.ToHexString(hash);
    }

    private static string NewAttemptId(string code) =>
        $"ATT-{code}-{DateTimeOffset.UtcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..5].ToUpperInvariant()}";
}
