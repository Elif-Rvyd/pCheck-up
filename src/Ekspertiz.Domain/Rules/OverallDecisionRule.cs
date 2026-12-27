using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Domain.Rules;

/// <summary>
/// Faz E (E01 - E04) — Tek Puan ve Açıklanabilir Genel Karar Kaynağı (Domain).
/// Plandaki 12 Donanım Grubu Ağırlıkları (Toplam = 100):
/// Depolama 16, İşlemci 12, Grafik 12, Bellek 10, Ekran 12, Soğutma 10,
/// Anakart ve Güç 8, Pil 8, Giriş 5, Ses ve Kamera 2, Bağlantılar 3, Fiziksel Durum 2.
/// </summary>
public static class OverallDecisionRule
{
    public const string CurrentRuleVersion = "E-0.5";

    public sealed record SubControlSlot(
        string PrimaryCode,
        IReadOnlyList<string> AcceptedCodes,
        double Weight,
        string CompletionGuidanceTurkish);

    public sealed record GroupDefinition(
        string GroupCode,
        string GroupNameTurkish,
        double TotalGroupWeight,
        HardwareCategory? DeviceSplittingCategory,
        IReadOnlyList<SubControlSlot> Slots);

    public static readonly IReadOnlyList<GroupDefinition> TwelveGroups = new[]
    {
        new GroupDefinition("STORAGE", "Depolama", 16.0, HardwareCategory.Storage, new[]
        {
            new SubControlSlot("D1", new[] { "D1" }, 10.0, "Hızlı testi çalıştırın; disk sağlığı kendiliğinden okunur."),
            new SubControlSlot("D2", new[] { "D2", "D3" }, 6.0, "Benchmark sayfasında Hızı ölç'e basın.")
        }),
        new GroupDefinition("CPU", "İşlemci", 12.0, HardwareCategory.Processor, new[]
        {
            new SubControlSlot("İ1", new[] { "İ1" }, 6.0, "Hızlı testi çalıştırın; işlemci kendiliğinden denetlenir."),
            new SubControlSlot("İ2", new[] { "İ2" }, 6.0, "Benchmark sayfasında Hızı ölç'e basın.")
        }),
        new GroupDefinition("GPU", "Grafik", 12.0, HardwareCategory.Graphics, new[]
        {
            new SubControlSlot("G1", new[] { "G1" }, 6.0, "Hızlı testte grafik sahnesini izleyip onaylayın."),
            new SubControlSlot("G2", new[] { "G2" }, 6.0, "Grafik sayfasındaki Ağır grafik testi düğmesini çalıştırın.")
        }),
        new GroupDefinition("RAM", "Bellek", 10.0, HardwareCategory.Memory, new[]
        {
            new SubControlSlot("R1", new[] { "R1" }, 5.0, "Hızlı testi çalıştırın; bellek kendiliğinden denetlenir."),
            new SubControlSlot("R2", new[] { "R2" }, 5.0, "Bellek sayfasında Test et'e basın.")
        }),
        new GroupDefinition("DISPLAY", "Ekran", 12.0, HardwareCategory.Display, new[]
        {
            new SubControlSlot("E1", new[] { "E1" }, 6.0, "Ekran detay sayfasından E1 Beş Renk Gözlem Kontrolünü tamamlayın."),
            new SubControlSlot("E2", new[] { "E2", "E3" }, 6.0, "Bu kontrolün testi uygulamada henüz yok.")
        }),
        new GroupDefinition("COOLING", "Soğutma", 10.0, null, new[]
        {
            new SubControlSlot("S1", new[] { "S1" }, 5.0, "Uygulamayı yönetici olarak açıp Soğutma sayfasında Test et'e basın."),
            new SubControlSlot("S2", new[] { "S2" }, 5.0, "Soğutma sayfasında Test et'e basın.")
        }),
        new GroupDefinition("BOARD_POWER", "Anakart ve Güç", 8.0, null, new[]
        {
            new SubControlSlot("A1", new[] { "A1" }, 5.0, "Hızlı testi çalıştırın; aygıt hataları kendiliğinden taranır."),
            new SubControlSlot("A2", new[] { "A2" }, 3.0, "Bu kontrolün testi uygulamada henüz yok.")
        }),
        new GroupDefinition("BATTERY", "Pil", 8.0, HardwareCategory.PowerAndBattery, new[]
        {
            new SubControlSlot("B1", new[] { "B1" }, 5.0, "Hızlı testi çalıştırın; pil sağlığı kendiliğinden okunur."),
            new SubControlSlot("B2", new[] { "B2" }, 3.0, "Pil sayfasındaki pil süresi testini yapın.")
        }),
        new GroupDefinition("INPUT", "Giriş", 5.0, null, new[]
        {
            new SubControlSlot("K1", new[] { "K1" }, 3.0, "Hızlı testte klavye adımını tamamlayın."),
            new SubControlSlot("K3", new[] { "K2", "K3", "K4" }, 2.0, "Donanımlar listesinden Fare'yi seçip Test et'e basın.")
        }),
        new GroupDefinition("AUDIO_CAM", "Ses ve Kamera", 2.0, null, new[]
        {
            new SubControlSlot("M1", new[] { "M1" }, 1.0, "Ses sayfasında Test et'e basıp hoparlör ve mikrofonu deneyin."),
            new SubControlSlot("M2", new[] { "M2" }, 1.0, "Ses sayfasında Test et'e basıp kamerayı deneyin.")
        }),
        new GroupDefinition("CONNECTIVITY", "Bağlantılar", 3.0, null, new[]
        {
            new SubControlSlot("P1", new[] { "P1", "P2", "P3" }, 3.0, "Anakart sayfasında Bağlantıları dene'ye basın.")
        }),
        new GroupDefinition("PHYSICAL", "Fiziksel Durum", 2.0, null, new[]
        {
            new SubControlSlot("F1", new[] { "F1" }, 2.0, "Anakart sayfasında Kasayı kontrol et'e basın.")
        })
    };

    public static OverallGeneralReportRecord BuildGeneralDecisionReport(
        InspectionSession session,
        int nextVersionNumber, DateTimeOffset? generatedAtUtc = null)
    {
        var (timeline, deduplicatedThrottleAttemptIds) = BuildCorrelatedTimeline(session);

        // A failed inventory query is not proof that this is an AC-only device.
        var powerDevices = session.Devices.Where(d => d.Category == HardwareCategory.PowerAndBattery &&
            d.ConnectionStatus == DeviceConnectionStatus.Connected).ToList();
        bool confirmedAcOnly = powerDevices.Count > 0 && powerDevices.All(d => d.DeviceId == "DEV-PWR-ACONLY");

        bool hasSafetyStop = (session.LatestQuickInspection?.BlockedByHazardDeclaration == true) ||
                             session.Attempts.Any(ExpectedResultRule.IsHazardStop);

        double totalApplicable = 0;
        double totalEvaluated = 0;
        double totalEarned = 0;
        bool hasCriticalIssue = false;

        var groupBreakdowns = new List<DecisionGroupBreakdown>();
        var criticalFindings = new List<string>();
        var warningActions = new List<string>();
        var missingGuidances = new List<MissingControlGuidance>();

        if (session.LatestQuickInspection?.BlockedByHazardDeclaration == true)
        {
            hasCriticalIssue = true;
            criticalFindings.Add($"Fiziksel tehlike: {session.LatestQuickInspection.HazardDeclarationDetail}");
        }

        foreach (var group in TwelveGroups)
        {
            if (group.GroupCode == "BATTERY" && confirmedAcOnly)
            {
                groupBreakdowns.Add(new DecisionGroupBreakdown(
                    group.GroupCode,
                    group.GroupNameTurkish,
                    BaseWeight: group.TotalGroupWeight,
                    IsApplicableToMachine: false,
                    ApplicableWeight: 0,
                    EvaluatedWeight: 0,
                    EarnedWeight: 0,
                    DeviceCountInGroup: 0,
                    ImpactExplanationTurkish: "Bu bilgisayarda batarya bulunmadığı için 8 puanlık pil grubu uygulanabilir ağırlıktan çıkarıldı.",
                    ReferencedAttemptIds: Array.Empty<string>()));
                continue;
            }

            var targetDevices = group.DeviceSplittingCategory.HasValue
                ? session.Devices
                    .Where(d => d.DeviceId != "DEV-PWR-ACONLY" && d.Category == group.DeviceSplittingCategory.Value && d.ConnectionStatus == DeviceConnectionStatus.Connected)
                    .ToList()
                : new List<HardwareDevice>();

            int splitCount = Math.Max(1, targetDevices.Count);
            double groupApplicable = group.TotalGroupWeight;
            double groupEvaluated = 0;
            double groupEarned = 0;
            var groupAttemptRefs = new List<string>();
            var slotSummaries = new List<string>();

            foreach (var slot in group.Slots)
            {
                if (targetDevices.Count > 1)
                {
                    var perDeviceSlotWeight = slot.Weight / targetDevices.Count;
                    var incomplete = new List<string>();

                    foreach (var dev in targetDevices)
                    {
                        var latestValid = FindLatestValidAttempt(session.Attempts, slot.AcceptedCodes, dev.DeviceId);
                        if (latestValid is null)
                        {
                            incomplete.Add(dev.DisplayTitle);
                            continue;
                        }

                        var (evalW, earnW, note) = ScoreSingleAttempt(
                            group.GroupNameTurkish,
                            $"{slot.PrimaryCode} ({dev.DisplayTitle})",
                            perDeviceSlotWeight,
                            latestValid,
                            deduplicatedThrottleAttemptIds,
                            criticalFindings,
                            warningActions,
                            ref hasCriticalIssue);

                        if (evalW < perDeviceSlotWeight) incomplete.Add(dev.DisplayTitle);
                        groupEvaluated += evalW;
                        groupEarned += earnW;
                        groupAttemptRefs.Add(latestValid.AttemptId);
                        slotSummaries.Add(note);
                    }

                    if (incomplete.Count > 0)
                    {
                        missingGuidances.Add(new MissingControlGuidance(
                            group.GroupNameTurkish,
                            slot.PrimaryCode,
                            $"Eksik veya kısmi ölçüm ({incomplete.Count}/{targetDevices.Count}) • {string.Join(", ", incomplete)}",
                            slot.CompletionGuidanceTurkish));
                    }
                }
                else
                {
                    string? singleDevId = targetDevices.Count == 1 ? targetDevices[0].DeviceId : null;
                    // A disconnected or replaced part must never supply the current score.
                    var latestValid = group.DeviceSplittingCategory.HasValue && singleDevId is null
                        ? null
                        : FindLatestValidAttempt(session.Attempts, slot.AcceptedCodes, singleDevId);

                    if (latestValid is null)
                    {
                        var unmeasuredAny = session.Attempts
                            .Where(a => (!group.DeviceSplittingCategory.HasValue || a.DeviceId == singleDevId) &&
                                        slot.AcceptedCodes.Contains(a.TestCode, StringComparer.OrdinalIgnoreCase))
                            .MaxBy(a => a.StartedAtUtc);

                        var reason = unmeasuredAny?.MissingDataReason
                                     ?? "Henüz çalıştırılmadı veya izin/aksesuar eksikliği nedeniyle kapsamda açık kaldı.";

                        missingGuidances.Add(new MissingControlGuidance(
                            group.GroupNameTurkish,
                            slot.PrimaryCode,
                            reason,
                            slot.CompletionGuidanceTurkish));
                        continue;
                    }

                    var (evalW, earnW, note) = ScoreSingleAttempt(
                        group.GroupNameTurkish,
                        slot.PrimaryCode,
                        slot.Weight,
                        latestValid,
                        deduplicatedThrottleAttemptIds,
                        criticalFindings,
                        warningActions,
                        ref hasCriticalIssue);

                    if (evalW < slot.Weight)
                    {
                        missingGuidances.Add(new MissingControlGuidance(
                            group.GroupNameTurkish, slot.PrimaryCode,
                            latestValid.MissingDataReason ?? $"Kontrolün %{100 * evalW / slot.Weight:0.#} kadarı tamamlandı.",
                            slot.CompletionGuidanceTurkish));
                    }
                    groupEvaluated += evalW;
                    groupEarned += earnW;
                    groupAttemptRefs.Add(latestValid.AttemptId);
                    slotSummaries.Add(note);
                }
            }

            totalApplicable += groupApplicable;
            totalEvaluated += groupEvaluated;
            totalEarned += groupEarned;

            var groupImpact = groupEvaluated <= 0.0001
                ? $"Henüz değerlendirilmedi (0 / {groupApplicable:0.#} ağırlık kapsam dışı)."
                : $"Kazanılan: {groupEarned:0.##} / Değerlendirilen: {groupEvaluated:0.##} (Grup Ağırlığı: {groupApplicable:0.#}{(splitCount > 1 ? $", {splitCount} aygıta bölündü" : "")}). {string.Join(" | ", slotSummaries)}";

            groupBreakdowns.Add(new DecisionGroupBreakdown(
                group.GroupCode,
                group.GroupNameTurkish,
                BaseWeight: group.TotalGroupWeight,
                IsApplicableToMachine: true,
                ApplicableWeight: groupApplicable,
                EvaluatedWeight: Math.Round(groupEvaluated, 3),
                EarnedWeight: Math.Round(groupEarned, 3),
                DeviceCountInGroup: splitCount,
                ImpactExplanationTurkish: groupImpact,
                ReferencedAttemptIds: groupAttemptRefs.Distinct().ToList()));
        }

        int? overallScore = totalEvaluated > 0.0001
            ? (int)Math.Round((totalEarned / totalEvaluated) * 100.0, MidpointRounding.AwayFromZero)
            : null;

        int overallCoverage = totalApplicable > 0.0001
            ? (int)Math.Round((totalEvaluated / totalApplicable) * 100.0, MidpointRounding.AwayFromZero)
            : 0;

        string decisionHeadline;
        if (hasSafetyStop)
        {
            decisionHeadline = "Güvenlik nedeniyle durduruldu. Önce güvenlik sorununu giderin.";
        }
        else if (hasCriticalIssue)
        {
            decisionHeadline = "Ciddi bir donanım sorunu var";
        }
        else if (!overallScore.HasValue)
        {
            decisionHeadline = "Henüz ölçüm yok. Önce hızlı testi çalıştırın.";
        }
        else if (overallCoverage < 50)
        {
            decisionHeadline = "Kısmi sonuç. Yalnızca test edilen parçalar puanlandı.";
        }
        else if (overallScore >= 85)
        {
            decisionHeadline = "Genel durum iyi";
        }
        else if (overallScore >= 65)
        {
            decisionHeadline = "Dikkat edilmesi gereken bulgular var";
        }
        else
        {
            decisionHeadline = "Birden çok sorun bulundu";
        }

        var topThreeActions = new List<string>();
        foreach (var crit in criticalFindings)
        {
            if (topThreeActions.Count < 3) topThreeActions.Add($"{crit}");
        }
        if (hasSafetyStop && topThreeActions.Count < 3)
        {
            topThreeActions.Add($"Güvenlik bekçisinin durdurduğu yük/sensör koşulunu serviste kontrol ettirin.");
        }
        foreach (var warn in warningActions)
        {
            if (topThreeActions.Count < 3) topThreeActions.Add($"{warn}");
        }
        foreach (var miss in missingGuidances)
        {
            if (topThreeActions.Count < 3) topThreeActions.Add($"{miss.GroupNameTurkish} ({miss.ControlCode}): {miss.HowToCompleteStepTurkish}");
        }

        var report = new OverallGeneralReportRecord
        {
            GeneralReportId = $"GEN-{session.SessionId}",
            VersionNumber = nextVersionNumber,
            SessionId = session.SessionId,
            RuleVersion = CurrentRuleVersion,
            GeneratedAtUtc = generatedAtUtc ?? DateTimeOffset.UtcNow,
            TotalApplicableWeight = Math.Round(totalApplicable, 2),
            TotalEvaluatedWeight = Math.Round(totalEvaluated, 2),
            TotalEarnedWeight = Math.Round(totalEarned, 2),
            OverallScoreOutOf100 = overallScore,
            OverallCoveragePercent = overallCoverage,
            HasSafetyStopInSession = hasSafetyStop,
            HasCriticalAlert = hasCriticalIssue,
            DecisionHeadlineLabel = decisionHeadline
        };

        report.CriticalFindingsTopList.AddRange(criticalFindings);
        report.TopThreePriorityActions.AddRange(topThreeActions);
        report.GroupBreakdowns.AddRange(groupBreakdowns);
        report.TimelineEvents.AddRange(timeline);
        report.MissingControls.AddRange(missingGuidances);

        return report;
    }

    private static (double EvaluatedWeight, double EarnedWeight, string Note) ScoreSingleAttempt(
        string groupName,
        string slotLabel,
        double slotWeight,
        DiagnosticAttempt attempt,
        HashSet<string> deduplicatedThrottleAttemptIds,
        List<string> criticalFindings,
        List<string> warningActions,
        ref bool hasCriticalIssue)
    {
        var evaluatedW = slotWeight * MeasuredFraction(attempt);

        if (deduplicatedThrottleAttemptIds.Contains(attempt.AttemptId))
        {
            return (
                evaluatedW,
                evaluatedW * 1.0,
                $"{slotLabel}: İlişkili ısıl kısıtlama S2 grubunda puanlandığı için mükerrer düşülmedi ({evaluatedW:0.##}/{evaluatedW:0.##})");
        }

        double multiplier = attempt.Outcome switch
        {
            FindingOutcome.Pass => 1.0,
            FindingOutcome.Warning or FindingOutcome.ObservationNoted => 0.5,
            FindingOutcome.Issue => 0.0,
            _ => 0.0
        };

        var earnedW = evaluatedW * multiplier;

        if (attempt.Outcome == FindingOutcome.Issue)
        {
            hasCriticalIssue = true;
            criticalFindings.Add($"{groupName} ({slotLabel}): {attempt.MeasuredValueSummary ?? "Doğrulanmış sorun saptandı."}");
        }
        else if (attempt.Outcome is FindingOutcome.Warning or FindingOutcome.ObservationNoted)
        {
            warningActions.Add($"{groupName} ({slotLabel}): {attempt.MeasuredValueSummary ?? "Uyarı/gözlem kaydını inceleyin."}");
        }

        var outcomeTr = attempt.Outcome switch
        {
            FindingOutcome.Pass => "Geçti",
            FindingOutcome.Warning or FindingOutcome.ObservationNoted => "Uyarı (%50)",
            FindingOutcome.Issue => "Sorun (0 puan)",
            _ => attempt.Outcome.ToString()
        };

        return (evaluatedW, earnedW, $"{slotLabel}: {outcomeTr} ({earnedW:0.##}/{evaluatedW:0.##})");
    }

    private static double MeasuredFraction(DiagnosticAttempt attempt)
    {
        if (attempt.TestCode == "E1")
        {
            if (attempt.ShownColors.Count > 0)
                return attempt.ShownColors.Except(attempt.SkippedColors).Count() / 5d;
            return Math.Max(0, 5 - attempt.SkippedColors.Distinct().Count()) / 5d;
        }
        if (attempt.TestCode == "K1" && attempt.TimeSeriesSamples.Count > 0)
            return (double)attempt.TimeSeriesSamples.Count(s => s.Value.HasValue) / attempt.TimeSeriesSamples.Count;
        return 1;
    }

    private static DiagnosticAttempt? FindLatestValidAttempt(
        IReadOnlyList<DiagnosticAttempt> allAttempts,
        IReadOnlyList<string> acceptedCodes,
        string? deviceIdFilter)
    {
        return allAttempts
            .Where(a => acceptedCodes.Contains(a.TestCode, StringComparer.OrdinalIgnoreCase) &&
                        (deviceIdFilter is null || a.DeviceId == deviceIdFilter) &&
                        a.ExecutionState == AttemptExecutionState.Completed &&
                        a.Outcome is not FindingOutcome.Unmeasurable and not FindingOutcome.NotApplicable &&
                        !(a.TestCode == "G2" && a.RuleVersion == "D-0.2") &&
                        MeasuredFraction(a) > 0)
            .MaxBy(a => a.StartedAtUtc);
    }

    public static (List<CorrelatedTimelineEvent> Events, HashSet<string> DeduplicatedThrottleAttemptIds) BuildCorrelatedTimeline(
        InspectionSession session)
    {
        var timeline = new List<CorrelatedTimelineEvent>();
        var deduplicatedIds = new HashSet<string>();

        var relevantCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "A1", "A2", "B1", "B2", "D1", "D2", "D3", "İ1", "İ2", "G1", "G2", "G3", "S1", "S2"
        };

        var relevantAttempts = session.Attempts
            .Where(a => relevantCodes.Contains(a.TestCode))
            .OrderBy(a => a.StartedAtUtc)
            .ToList();

        var s2ThrottleAttempts = relevantAttempts
            .Where(a => a.TestCode.Equals("S2", StringComparison.OrdinalIgnoreCase) &&
                        a.ExecutionState == AttemptExecutionState.Completed &&
                        a.Outcome is FindingOutcome.Warning or FindingOutcome.Issue)
            .ToList();

        var scoredS2 = FindLatestValidAttempt(session.Attempts, ["S2"], null);
        var consumedIntoCorrelation = new HashSet<string>();

        foreach (var s2 in s2ThrottleAttempts)
        {
            var companions = relevantAttempts
                .Where(a => (a.TestCode.Equals("İ2", StringComparison.OrdinalIgnoreCase) ||
                             a.TestCode.Equals("G2", StringComparison.OrdinalIgnoreCase) ||
                             a.TestCode.Equals("S1", StringComparison.OrdinalIgnoreCase)) &&
                            Math.Abs((a.StartedAtUtc - s2.StartedAtUtc).TotalMinutes) <= 2.5)
                .ToList();

            bool duplicateInEvent = false;
            var linkedIds = new List<string> { s2.AttemptId };
            var categories = new List<string> { "Soğutma" };

            foreach (var comp in companions)
            {
                linkedIds.Add(comp.AttemptId);
                consumedIntoCorrelation.Add(comp.AttemptId);

                if (comp.TestCode.Equals("İ2", StringComparison.OrdinalIgnoreCase)) categories.Add("İşlemci");
                if (comp.TestCode.Equals("G2", StringComparison.OrdinalIgnoreCase)) categories.Add("Grafik");

                if (s2 == scoredS2 && comp.ExecutionState == AttemptExecutionState.Completed &&
                    (comp.TestCode.Equals("İ2", StringComparison.OrdinalIgnoreCase) ||
                     comp.TestCode.Equals("G2", StringComparison.OrdinalIgnoreCase)) &&
                    comp.Outcome == FindingOutcome.Warning &&
                    (comp.MeasuredValueSummary?.Contains("ısıl", StringComparison.OrdinalIgnoreCase) == true ||
                     comp.MeasuredValueSummary?.Contains("sıcaklık", StringComparison.OrdinalIgnoreCase) == true))
                {
                    deduplicatedIds.Add(comp.AttemptId);
                    duplicateInEvent = true;
                }
            }

            var fanUnmeasured = companions.Any(c => c.TestCode == "S1" && c.Outcome == FindingOutcome.Unmeasurable);
            consumedIntoCorrelation.Add(s2.AttemptId);

            timeline.Add(new CorrelatedTimelineEvent(
                CorrelationId: $"CORR-THERM-{s2.AttemptId}",
                TimestampUtc: s2.StartedAtUtc,
                EventTitleTurkish: "İlişkili Isıl Kısıtlama (Thermal Throttling) Olayı",
                InvolvedCategories: categories.Distinct().ToList(),
                LinkedAttemptIds: linkedIds.Distinct().ToList(),
                IsCritical: s2.Outcome == FindingOutcome.Issue,
                IsProbableCause: true,
                ExplanationTurkish: fanUnmeasured
                    ? "Yük altında ısıl kısıtlama algılandı; fan devir sensörü ölçülemediği için soğutucu tozlanması veya termal macun yıpranması OLASI NEDEN olarak işaretlendi. "+ (duplicateInEvent ? "Ortak bulgu bir kez puanlandı." : "")
                    : "İşlemci/Grafik yükü sırasında eşzamanlı ısıl kısıtlama algılandı (Olası neden: soğutma kapasitesi sınırı)." + (duplicateInEvent ? " Ortak bulgu bir kez puanlandı." : ""),
                DeduplicatedInScoring: duplicateInEvent));
        }

        foreach (var att in relevantAttempts.Where(a => !consumedIntoCorrelation.Contains(a.AttemptId)))
        {
            var isCrit = att.Outcome == FindingOutcome.Issue || ExpectedResultRule.IsHazardStop(att);
            timeline.Add(new CorrelatedTimelineEvent(
                CorrelationId: $"EVT-{att.AttemptId}",
                TimestampUtc: att.StartedAtUtc,
                EventTitleTurkish: $"{att.TestCode} — {att.TestName}",
                InvolvedCategories: new[] { MapCodeToCategoryName(att.TestCode) },
                LinkedAttemptIds: new[] { att.AttemptId },
                IsCritical: isCrit,
                IsProbableCause: false,
                ExplanationTurkish: att.MeasuredValueSummary ?? att.InterruptionReason ?? "-",
                DeduplicatedInScoring: false));
        }

        return (timeline.OrderBy(e => e.TimestampUtc).ToList(), deduplicatedIds);
    }

    private static string MapCodeToCategoryName(string code) => code.ToUpperInvariant() switch
    {
        "D1" or "D2" or "D3" => "Depolama",
        "İ1" or "I1" or "İ2" or "I2" => "İşlemci",
        "G1" or "G2" or "G3" => "Grafik",
        "S1" or "S2" => "Soğutma",
        "A1" or "A2" => "Anakart ve Güç",
        "B1" or "B2" => "Pil",
        _ => "Sistem"
    };
}
