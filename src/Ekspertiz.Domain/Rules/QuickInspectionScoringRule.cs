using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Domain.Rules;

/// <summary>
/// Faz C (C08) ve Faz E uyumlu Hızlı Ekspertiz Ön Puan & Kapsam Kuralı.
/// Kurallar:
/// - Plandaki tam cihaz ağırlıkları toplamı = 100 puandır:
///   Depolama 16 (D1:10 + D2/D3:6), İşlemci 12 (İ1:6 + İ2:6), Grafik 12 (G1:6 + G2/G3:6),
///   Bellek 10 (R1:5 + R2:5), Ekran 12 (E1:6 + E2/E3:6), Soğutma 10, Anakart/Güç 8 (A1:5 + A2:3),
///   Pil 8 (B1:5 + B2:3), Giriş 5 (K1:3 + K2-K4:2), Ses/Kamera 2, Bağlantı 3, Fiziksel Durum 2.
/// - Masaüstünde pil yoksa (DEV-PWR-ACONLY veya NotApplicable) 8 puanlık pil grubu uygulanabilir toplamdan düşülür (100 -> 92).
/// - Atlanan tuş, onaylanmayan renk deseni veya okunamayan pil ASLA arızalı (0 puan) sayılmaz; kapsamda "Eksik / Ölçülemedi" kalır!
/// - Kısa kontrollerin hepsi bitse bile uzun testler (Faz D) raporda açık (kalan testler) olarak listelenir.
/// </summary>
public static class QuickInspectionScoringRule
{
    public const string CurrentRuleVersion = "C-0.3";

    /// <summary>Bu süre dolunca bitmemiş hızlı test kısmi sonuç açar.</summary>
    public const int TimeLimitSeconds = 420;

    public sealed record QuickControlSpec(
        string StepCode,
        string ControlCode,
        string Title,
        double QuickWeight,
        string LongFollowUpDescription);

    public static readonly IReadOnlyList<QuickControlSpec> QuickControls = new[]
    {
        new QuickControlSpec("C02", "A1", "Anakart ve Etkin Aygıt Durumu", 5.0, "A2 Güç kararlılığı ve fiziksel kasa incelemesi (Faz D)"),
        new QuickControlSpec("C03", "D1", "Disk Sağlık Bildirimi (Salt Okunur)", 10.0, "D2/D3 Geniş disk yüzey okuma ve SMART sayaç testi (Faz D)"),
        new QuickControlSpec("C03", "B1", "Batarya Tasarım / Tam Dolum Oranı", 5.0, "B2 Yük altında batarya boşalma eğrisi (Faz D)"),
        new QuickControlSpec("C04", "İ1", "İşlemci Kısa Hesap Doğrulaması", 6.0, "İ2/S1 Kontrollü yük altında sıcaklık ve ısıl kısıtlama testi (Faz D)"),
        new QuickControlSpec("C04", "R1", "Bellek (RAM) Yazma / Geri Okuma", 5.0, "R2 Geniş bellek kapsam testi (Faz D)"),
        new QuickControlSpec("C05", "G1", "Grafik Birimi Hafif Sahne ve Etkin Hz", 6.0, "G2/G3 Grafik yükü, kare süresi ve VRAM kararlılığı (Faz D)"),
        new QuickControlSpec("C06", "E1", "Ekran Beş Renk Gözlem Kontrolü", 6.0, "E2/E3 Homojenlik, ışık sızması ve hareket izi kontrolü (Faz D)"),
        new QuickControlSpec("C07", "K1", "Klavye Temel Tuş Basma / Bırakma", 3.0, "Bütün tuşların denendiği tam klavye testi (Faz D)"),
        new QuickControlSpec("C07", "K3", "Fare", 2.0, "Bağlantı noktaları testi (Faz D)"),
        new QuickControlSpec("C07", "M1", "Hoparlör", 1.0, "Mikrofon ve kamera testi (Faz D)")
    };

    public static QuickInspectionSummary ComputeSummary(
        InspectionSession session,
        string quickRunId,
        DateTimeOffset startedAtUtc,
        DateTimeOffset summaryAtUtc,
        int elapsedSeconds,
        bool isPartialAt300s,
        bool wasCancelled = false)
    {
        var hasBattery = session.Devices.Any(d =>
            d.Category == HardwareCategory.PowerAndBattery &&
            d.DeviceId != "DEV-PWR-ACONLY");

        // Tam cihaz ağırlığı: Pil varsa 100, masaüstü (pilsiz) ise 92
        double totalFullMachineApplicableWeight = hasBattery ? 100.0 : 92.0;
        double totalQuickApplicableWeight = QuickControls
            .Where(c => c.ControlCode != "B1" || hasBattery)
            .Sum(c => c.QuickWeight);

        double evaluatedWeight = 0;
        double earnedWeight = 0;
        double quickCompletedWeight = 0;

        var stepItems = new List<QuickStepProgressItem>();
        var risks = new List<string>();
        var remainingTests = new List<string>();

        foreach (var spec in QuickControls)
        {
            // Masaüstünde pil yoksa B1 Uygulanamaz sayılır, arıza sayılmaz!
            if (spec.ControlCode == "B1" && !hasBattery)
            {
                stepItems.Add(new QuickStepProgressItem(
                    spec.StepCode,
                    spec.ControlCode,
                    spec.Title,
                    IsCompleted: true,
                    IsSkippedOrUnmeasurable: false,
                    Outcome: FindingOutcome.NotApplicable,
                    SummaryText: "Uygulanamaz (Bu sistemde batarya bulunmuyor; 8 puanlık pil grubu kapsamdan çıkarıldı)."));
                continue;
            }

            // Bu oturumda bu kontrol koduna ait son geçerli (Completed) denemeyi al
            var latestValid = session.Attempts
                .Where(a => string.Equals(a.TestCode, spec.ControlCode, StringComparison.OrdinalIgnoreCase) &&
                            a.ExecutionState == AttemptExecutionState.Completed)
                .OrderByDescending(a => a.StartedAtUtc)
                .FirstOrDefault();

            if (latestValid is null || latestValid.Outcome == FindingOutcome.NotApplicable)
            {
                if (latestValid?.Outcome == FindingOutcome.NotApplicable)
                {
                    stepItems.Add(new QuickStepProgressItem(
                        spec.StepCode, spec.ControlCode, spec.Title, true, false,
                        FindingOutcome.NotApplicable,
                        latestValid.MeasuredValueSummary ?? "Bu sistemde uygulanamaz."));
                    continue;
                }

                stepItems.Add(new QuickStepProgressItem(
                    spec.StepCode,
                    spec.ControlCode,
                    spec.Title,
                    IsCompleted: false,
                    IsSkippedOrUnmeasurable: true,
                    Outcome: FindingOutcome.Unmeasurable,
                    SummaryText: "Eksik / Tamamlanmadı (Arızalı sayılmaz; devam edildiğinde tamamlanabilir)."));

                remainingTests.Add($"[Eksik Kısa Kontrol] {spec.ControlCode} — {spec.Title}");
                remainingTests.Add($"[Açık Uzun Test] {spec.LongFollowUpDescription}");
                continue;
            }

            if (latestValid.Outcome == FindingOutcome.Unmeasurable)
            {
                // Kabul Kriteri 2: Okunamayan pil veya tamamen atlanan tuş/ekran arızalı sayılmaz!
                stepItems.Add(new QuickStepProgressItem(
                    spec.StepCode,
                    spec.ControlCode,
                    spec.Title,
                    IsCompleted: false,
                    IsSkippedOrUnmeasurable: true,
                    Outcome: FindingOutcome.Unmeasurable,
                    SummaryText: $"Ölçülemedi / Atlandı: {latestValid.MissingDataReason ?? latestValid.MeasuredValueSummary ?? "Veri alınamadı (Arıza sayılmaz)."}"));

                remainingTests.Add($"[Ölçülemedi / Doğrulanacak] {spec.ControlCode} — {spec.Title}");
                remainingTests.Add($"[Açık Uzun Test] {spec.LongFollowUpDescription}");
                continue;
            }

            // Kısmi adım oranı (E1'de atlanan renk veya K1'de atlanan tuş varsa kısmi kapsam!)
            double completionRatio = CalculateStepCompletionRatio(spec.ControlCode, latestValid);
            var effectiveWeight = spec.QuickWeight * completionRatio;

            evaluatedWeight += effectiveWeight;
            quickCompletedWeight += effectiveWeight;

            double multiplier = latestValid.Outcome switch
            {
                FindingOutcome.Pass => 1.0,
                FindingOutcome.Warning or FindingOutcome.ObservationNoted => 0.5,
                FindingOutcome.Issue => 0.0,
                _ => 0.0
            };

            earnedWeight += effectiveWeight * multiplier;

            if (latestValid.Outcome == FindingOutcome.Issue)
            {
                risks.Insert(0, $"{spec.Title}: {latestValid.MeasuredValueSummary ?? "Sorun tespit edildi."}");
            }
            else if (latestValid.Outcome is FindingOutcome.Warning or FindingOutcome.ObservationNoted)
            {
                risks.Add($"{spec.Title}: {latestValid.MeasuredValueSummary ?? "Gözlem/uyarı kaydı mevcut."}");
            }

            var partialTag = completionRatio < 0.999
                ? $" (Kısmi kapsam: %{completionRatio * 100:0} — atlanan adımlar arıza sayılmadı)"
                : string.Empty;

            stepItems.Add(new QuickStepProgressItem(
                spec.StepCode,
                spec.ControlCode,
                spec.Title,
                IsCompleted: completionRatio >= 0.999,
                IsSkippedOrUnmeasurable: completionRatio < 0.999,
                Outcome: latestValid.Outcome,
                SummaryText: $"{latestValid.MeasuredValueSummary ?? FormatOutcomeTr(latestValid.Outcome)}{partialTag}"));

            if (completionRatio < 0.999)
            {
                remainingTests.Add($"[Kısmi Kalan Kısa Kontrol] {spec.ControlCode} — Atlanan adımlar tamamlanabilir");
            }

            // Faz C Kuralı: Kısa kontrollerin hepsi bitse bile uzun testler raporda açık kalır!
            remainingTests.Add($"[Açık Uzun Test] {spec.LongFollowUpDescription}");
        }

        // Faz D'ye ait diğer bağımsız donanım gruplarını da açık test olarak hatırlat
        remainingTests.Add("[Açık Uzun Test] Soğutma (S1/S2), Ses ve Kamera (M1/M2), Port ve Bağlantılar (P1-P3) — Faz D");

        int? prelimScore = evaluatedWeight > 0.0001
            ? (int)Math.Round((earnedWeight / evaluatedWeight) * 100.0, MidpointRounding.AwayFromZero)
            : null;

        int overallCoverage = totalFullMachineApplicableWeight > 0.0001
            ? (int)Math.Round((evaluatedWeight / totalFullMachineApplicableWeight) * 100.0, MidpointRounding.AwayFromZero)
            : 0;

        int quickChecklistPercent = totalQuickApplicableWeight > 0.0001
            ? (int)Math.Round((quickCompletedWeight / totalQuickApplicableWeight) * 100.0, MidpointRounding.AwayFromZero)
            : 0;

        var state = wasCancelled
            ? QuickInspectionState.CancelledByUser
            : (isPartialAt300s && quickChecklistPercent < 100
                ? QuickInspectionState.PausedAtPartialTimeout300s
                : QuickInspectionState.Completed);

        var summary = new QuickInspectionSummary
        {
            QuickRunId = quickRunId,
            SessionId = session.SessionId,
            RuleVersion = CurrentRuleVersion,
            StartedAtUtc = startedAtUtc,
            SummaryOpenedAtUtc = summaryAtUtc,
            ElapsedTotalSeconds = elapsedSeconds,
            State = state,
            IsPartialAt300Seconds = isPartialAt300s,
            PreliminaryScoreOutOf100 = prelimScore,
            OverallCoveragePercent = overallCoverage,
            QuickChecklistCompletionPercent = quickChecklistPercent
        };

        summary.StepItems.AddRange(stepItems);
        summary.PriorityRisks.AddRange(risks);
        summary.RemainingLongAndMissingTests.AddRange(remainingTests);
        return summary;
    }

    private static double CalculateStepCompletionRatio(string controlCode, DiagnosticAttempt attempt)
    {
        if (controlCode == "E1")
        {
            if (attempt.SkippedColors.Count == 0) return 1.0;
            return Math.Clamp((5.0 - attempt.SkippedColors.Count) / 5.0, 0.2, 1.0);
        }

        if (controlCode == "K1" && attempt.TimeSeriesSamples.Count > 0)
        {
            var totalKeys = attempt.TimeSeriesSamples.Count;
            var verifiedOrTested = attempt.TimeSeriesSamples.Count(s => s.Value.HasValue);
            if (verifiedOrTested == 0) return 0.2;
            return Math.Clamp((double)verifiedOrTested / totalKeys, 0.2, 1.0);
        }

        return 1.0;
    }

    private static string FormatOutcomeTr(FindingOutcome outcome) => outcome switch
    {
        FindingOutcome.Pass => "Geçti",
        FindingOutcome.ObservationNoted => "Gözlem Notu / Uyarı",
        FindingOutcome.Warning => "Uyarı",
        FindingOutcome.Issue => "Sorun Tespit Edildi",
        FindingOutcome.Unmeasurable => "Ölçülemedi",
        FindingOutcome.NotApplicable => "Uygulanamaz",
        _ => outcome.ToString()
    };
}
