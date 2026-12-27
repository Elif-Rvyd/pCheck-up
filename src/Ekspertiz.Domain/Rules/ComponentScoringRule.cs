using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Domain.Rules;

/// <summary>
/// B01 ve B05 — Parça Değerlendirme, Puanlama ve Kapsam Hesaplama Kuralı.
/// Kurallar:
/// 1) "Tamamlandı" (Completed) işlemi anlatır; bulgu sonucu (Pass, ObservationNoted/Warning, Issue, Unmeasurable, NotApplicable) ayrıdır.
/// 2) Yeniden test iptal edildiğinde / zaman aşımına uğradığında / bağlantı kesildiğinde önceki geçerli (Completed) sonuç korunur!
/// 3) Açık kritik veya uyarı bulgusu, yeni ve tamamlanmış temiz bir doğrulama yapılmadan kaybolmaz.
/// 4) Geçen kontrol ağırlığının tamamını (%100), uyarı/gözlem bulgusu yarısını (%50), doğrulanmış sorun sıfır (0) puan kazandırır.
/// 5) Puan = (Kazanılan Ağırlık / Değerlendirilen Ağırlık) * 100. Kapsam = (Değerlendirilen Ağırlık / Uygulanabilir Ağırlık) * 100.
/// 6) Hiç değerlendirilmiş ölçüm yoksa puan gösterilmez (null).
/// </summary>
public static class ComponentScoringRule
{
    public const string CurrentRuleVersion = "B-0.2";

    public static ComponentEvaluationSummary EvaluateDevice(
        HardwareDevice device,
        IReadOnlyList<SupportedTestDescriptor> definedControls,
        IReadOnlyList<DiagnosticAttempt> deviceAttempts)
    {
        var orderedAttempts = deviceAttempts
            .Where(a => a.DeviceId == device.DeviceId)
            .OrderByDescending(a => a.StartedAtUtc)
            .ToList();

        double totalApplicableWeight = 0;
        double evaluatedWeight = 0;
        double earnedWeight = 0;

        bool hasRecentInterruption = false;
        string? interruptionNotice = null;
        bool hasOpenObservationOrCritical = false;
        var uncertaintyReasons = new List<string>();
        var breakdowns = new List<ControlEvaluationBreakdown>();

        foreach (var control in definedControls)
        {
            var attemptsForControl = orderedAttempts
                .Where(a => string.Equals(a.TestCode, control.TestCode, StringComparison.OrdinalIgnoreCase))
                .ToList();

            // Son geçerli (Completed ve sonucu NotApplicable olmayan) denemeyi bul
            var latestValid = attemptsForControl.FirstOrDefault(a =>
                a.ExecutionState == AttemptExecutionState.Completed &&
                a.Outcome != FindingOutcome.Unmeasurable);

            var latestAny = attemptsForControl.FirstOrDefault();

            // Daha yeni bir iptal / zaman aşımı / bağlantı kesilmesi var mı? (B01 & Kabul Kriteri 2)
            if (latestAny is not null &&
                latestAny.ExecutionState != AttemptExecutionState.Completed &&
                (latestValid is null || latestAny.StartedAtUtc > latestValid.StartedAtUtc))
            {
                hasRecentInterruption = true;
                var reasonTr = latestAny.ExecutionState switch
                {
                    AttemptExecutionState.Cancelled => "iptal edildi",
                    AttemptExecutionState.TimedOut => "zaman aşımına uğradı",
                    AttemptExecutionState.InterruptedByHardwareChange => "bağlantı kesildiği için durdu",
                    _ => "tamamlanamadı"
                };

                interruptionNotice = latestValid is not null
                    ? $"{control.TestCode} kontrolünün son denemesi ({latestAny.StartedAtUtc.ToLocalTime():HH:mm:ss}) {reasonTr}; önceki geçerli sonuç ({latestValid.StartedAtUtc.ToLocalTime():HH:mm:ss}) korundu."
                    : $"{control.TestCode} kontrolünün son denemesi ({latestAny.StartedAtUtc.ToLocalTime():HH:mm:ss}) {reasonTr}; henüz geçerli sonuç oluşmadı.";
            }

            // Uygulanamaz kontrolü (ör. masaüstünde pil testi)
            if (latestValid?.Outcome == FindingOutcome.NotApplicable)
            {
                breakdowns.Add(new ControlEvaluationBreakdown(
                    control.TestCode,
                    control.Title,
                    ApplicableWeight: 0,
                    IsEvaluated: false,
                    EarnedWeight: 0,
                    LatestValidExecutionState: latestValid.ExecutionState,
                    Outcome: FindingOutcome.NotApplicable,
                    ReferencedAttemptId: latestValid.AttemptId,
                    RuleVersion: latestValid.RuleVersion,
                    ExplanationTurkish: "Bu donanım için uygulanamaz; toplam ağırlıktan çıkarıldı."));
                continue;
            }

            totalApplicableWeight += control.ControlWeight;

            if (latestValid is null)
            {
                var unmeasuredAttempt = attemptsForControl.FirstOrDefault(a =>
                    a.ExecutionState == AttemptExecutionState.Completed && a.Outcome == FindingOutcome.Unmeasurable);

                var whyMissing = unmeasuredAttempt is not null
                    ? $"Kontrol çalıştı ancak tüm adımlar atlandığı/ölçülemediği için kapsamda eksik kaldı ({unmeasuredAttempt.MissingDataReason ?? "Ölçülemedi"})."
                    : (!control.IsAvailableInCurrentPhase
                        ? $"Henüz çalıştırılmadı ({control.UnavailableReason ?? "Sonraki aşama kontrolü"})."
                        : "Henüz tamamlanmış geçerli bir deneme yok.");

                uncertaintyReasons.Add($"{control.TestCode}: {whyMissing}");

                breakdowns.Add(new ControlEvaluationBreakdown(
                    control.TestCode,
                    control.Title,
                    ApplicableWeight: control.ControlWeight,
                    IsEvaluated: false,
                    EarnedWeight: 0,
                    LatestValidExecutionState: unmeasuredAttempt?.ExecutionState,
                    Outcome: FindingOutcome.Unmeasurable,
                    ReferencedAttemptId: unmeasuredAttempt?.AttemptId,
                    RuleVersion: unmeasuredAttempt?.RuleVersion ?? CurrentRuleVersion,
                    ExplanationTurkish: whyMissing));
                continue;
            }

            // Kısmi adım atlama varsa (ör. 5 rengin 2'si atlanmışsa) kısmi kapsam uygula!
            double stepCompletionRatio = 1.0;
            if (control.TestCode == "E1" && (latestValid.ShownColors.Count + latestValid.SkippedColors.Count) > 0)
            {
                var totalSteps = 5.0;
                var evaluatedSteps = Math.Clamp(5 - latestValid.SkippedColors.Count, 1, 5);
                stepCompletionRatio = evaluatedSteps / totalSteps;
                if (latestValid.SkippedColors.Count > 0)
                {
                    uncertaintyReasons.Add($"E1 kontrolünde {latestValid.SkippedColors.Count} renk atlandığı için kontrol kapsamı %{stepCompletionRatio * 100:0} oranında kısmi tutuldu.");
                }
            }

            var controlEvaluatedWeight = control.ControlWeight * stepCompletionRatio;
            evaluatedWeight += controlEvaluatedWeight;

            double outcomeMultiplier = latestValid.Outcome switch
            {
                FindingOutcome.Pass => 1.0,
                FindingOutcome.ObservationNoted or FindingOutcome.Warning => 0.5,
                FindingOutcome.Issue => 0.0,
                _ => 0.0
            };

            if (latestValid.Outcome is FindingOutcome.ObservationNoted or FindingOutcome.Warning or FindingOutcome.Issue)
            {
                hasOpenObservationOrCritical = true;
            }

            var controlEarned = controlEvaluatedWeight * outcomeMultiplier;
            earnedWeight += controlEarned;

            var explanation = latestValid.Outcome switch
            {
                FindingOutcome.Pass => $"Geçti — Tam ağırlık kazanıldı ({controlEarned:0.#}/{controlEvaluatedWeight:0.#}).",
                FindingOutcome.ObservationNoted or FindingOutcome.Warning =>
                    $"Uyarı / Gözlem Bulgusu ({latestValid.DisplayPointFindings.Count} nokta) — Yarım ağırlık kazanıldı ({controlEarned:0.#}/{controlEvaluatedWeight:0.#}). Doğrulama yapılmadan silinmez.",
                FindingOutcome.Issue =>
                    $"Sorun doğrulandı — 0 puan kazanıldı (0/{controlEvaluatedWeight:0.#}).",
                _ => "Değerlendirildi."
            };

            breakdowns.Add(new ControlEvaluationBreakdown(
                control.TestCode,
                control.Title,
                ApplicableWeight: control.ControlWeight,
                IsEvaluated: true,
                EarnedWeight: controlEarned,
                LatestValidExecutionState: latestValid.ExecutionState,
                Outcome: latestValid.Outcome,
                ReferencedAttemptId: latestValid.AttemptId,
                RuleVersion: latestValid.RuleVersion,
                ExplanationTurkish: explanation));
        }

        int? scoreOutOf100 = evaluatedWeight > 0.0001
            ? (int)Math.Round((earnedWeight / evaluatedWeight) * 100.0, MidpointRounding.AwayFromZero)
            : null;

        int coveragePercent = totalApplicableWeight > 0.0001
            ? (int)Math.Round((evaluatedWeight / totalApplicableWeight) * 100.0, MidpointRounding.AwayFromZero)
            : 0;

        if (coveragePercent < 100)
        {
            uncertaintyReasons.Insert(0, $"Bu parçanın uygulanabilir kontrollerinin %{coveragePercent} kadarı tamamlandı; puan yalnızca değerlendirilen kısmı özetler.");
        }

        return new ComponentEvaluationSummary
        {
            DeviceId = device.DeviceId,
            RuleVersion = CurrentRuleVersion,
            EvaluatedAtUtc = DateTimeOffset.UtcNow,
            TotalApplicableWeight = totalApplicableWeight,
            EvaluatedWeight = evaluatedWeight,
            EarnedWeight = earnedWeight,
            ScoreOutOf100 = scoreOutOf100,
            CoveragePercent = coveragePercent,
            HasMoreRecentInterruption = hasRecentInterruption,
            RecentInterruptionNotice = interruptionNotice,
            HasUnverifiedOpenCriticalOrObservation = hasOpenObservationOrCritical,
            UncertaintyExplanation = uncertaintyReasons.Count > 0 ? string.Join(" ", uncertaintyReasons) : null,
            ControlBreakdowns = breakdowns
        };
    }
}
