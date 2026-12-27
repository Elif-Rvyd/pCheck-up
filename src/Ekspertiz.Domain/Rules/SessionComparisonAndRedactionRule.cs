using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Domain.Rules;

/// <summary>
/// E04 & E05 — Paylaşılan Veri Kopyasından Kişisel Alanları Ayıklama (Redaction) ve
/// Bakım Öncesi / Bakım Sonrası İki Oturum Kıyaslama Kuralı.
/// </summary>
public static class SessionComparisonAndRedactionRule
{
    /// <summary>
    /// E04: Seri numarası, bilgisayar/kullanıcı/ağ adı, özel not ve kişisel fotoğraf eklerini
    /// paylaşılan JSON kopyasından tamamen temizler; ancak aynı sürümün puanını ve teknik bulgularını %100 korur!
    /// </summary>
    public static InspectionSession CreateRedactedShareableCopy(InspectionSession source, OverallGeneralReportRecord targetReportVersion)
    {
        var copy = new InspectionSession
        {
            SchemaVersion = source.SchemaVersion,
            SessionId = source.SessionId,
            ComputerFingerprint = "REDACTED_FOR_SHARING",
            ComputerManufacturer = source.ComputerManufacturer,
            ComputerModel = source.ComputerModel,
            CreatedAtUtc = source.CreatedAtUtc,
            LastScannedAtUtc = source.LastScannedAtUtc,
            ScanState = source.ScanState
        };

        foreach (var dev in source.Devices)
        {
            var redactedIdentity = dev.Identity with
            {
                FingerprintKey = $"REDACTED-{dev.Category}",
                SignatureGroupKey = "REDACTED",
                SerialNumber = null,
                PhysicalPathOrBus = null
            };

            var cleanDev = new HardwareDevice
            {
                DeviceId = dev.DeviceId,
                Category = dev.Category,
                Manufacturer = dev.Manufacturer,
                Model = RedactNetworkOrUserTerms(dev.Model),
                CapacityOrSpec = dev.CapacityOrSpec,
                ConnectionInterface = dev.ConnectionInterface,
                DataSource = dev.DataSource,
                DataSourceDetail = dev.DataSourceDetail,
                MissingDataReason = dev.MissingDataReason,
                DisambiguatorLabel = dev.DisambiguatorLabel,
                ConnectionStatus = dev.ConnectionStatus,
                TestStatus = dev.TestStatus,
                DisplayInfo = dev.DisplayInfo,
                Identity = redactedIdentity
            };

            foreach (var kv in dev.Properties)
            {
                if (kv.Key.Contains("Seri", StringComparison.OrdinalIgnoreCase) ||
                    kv.Key.Contains("Kullanıcı", StringComparison.OrdinalIgnoreCase) ||
                    kv.Key.Contains("SSID", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                cleanDev.Properties[kv.Key] = RedactNetworkOrUserTerms(kv.Value);
            }

            copy.Devices.Add(cleanDev);
        }

        foreach (var att in source.Attempts)
        {
            var cleanSnap = att.DeviceIdentitySnapshot with
            {
                FingerprintKey = $"REDACTED-{att.TestCode}",
                SignatureGroupKey = "REDACTED",
                SerialNumber = null,
                PhysicalPathOrBus = null
            };

            var cleanAtt = new DiagnosticAttempt
            {
                AttemptId = att.AttemptId,
                SessionId = att.SessionId,
                DeviceId = att.DeviceId,
                DeviceIdentitySnapshot = cleanSnap,
                TestCode = att.TestCode,
                TestName = att.TestName,
                RuleVersion = att.RuleVersion,
                StartedAtUtc = att.StartedAtUtc,
                EndedAtUtc = att.EndedAtUtc,
                ExecutionState = att.ExecutionState,
                Outcome = att.Outcome,
                Source = att.Source,
                MeasurementUnit = att.MeasurementUnit,
                ConditionsSummary = att.ConditionsSummary,
                MeasuredValueSummary = att.MeasuredValueSummary,
                MissingDataReason = att.MissingDataReason,
                InterruptionReason = att.InterruptionReason,
                SafetyStop = att.SafetyStop,
                PanelWidthPx = att.PanelWidthPx,
                PanelHeightPx = att.PanelHeightPx,
                RefreshRateHz = att.RefreshRateHz,
                GeneralObservationNote = null // Özel not paylaşım kopyasına taşınmaz
            };
            cleanAtt.Benchmarks.AddRange(att.Benchmarks);
            cleanAtt.ShownColors.AddRange(att.ShownColors);
            cleanAtt.SkippedColors.AddRange(att.SkippedColors);
            foreach (var point in att.DisplayPointFindings)
            {
                cleanAtt.DisplayPointFindings.Add(new DisplayPointObservationFinding
                {
                    FindingId = point.FindingId,
                    NormalizedX = point.NormalizedX,
                    NormalizedY = point.NormalizedY,
                    ReferencePixelX = point.ReferencePixelX,
                    ReferencePixelY = point.ReferencePixelY,
                    ObservedColors = new(point.ObservedColors),
                    Source = point.Source
                });
            }
            cleanAtt.TimeSeriesSamples.AddRange(att.TimeSeriesSamples);
            copy.Attempts.Add(cleanAtt);
        }

        // Yalnızca paylaşıma açık (ExcludeFromSharedReport == false) ve fotoğraf içermeyen notları koru
        foreach (var note in source.UserAttachments.Where(n => !n.ExcludeFromSharedReport && string.IsNullOrWhiteSpace(n.LocalPhotoFilePath)))
        {
            copy.UserAttachments.Add(new LocalUserAttachment
            {
                AttachmentId = note.AttachmentId,
                DeviceId = note.DeviceId,
                AttemptId = note.AttemptId,
                CreatedAtUtc = note.CreatedAtUtc,
                UserNote = note.UserNote,
                LocalPhotoFilePath = null,
                ExcludeFromSharedReport = false
            });
        }

        // İlgili Genel Rapor sürümünü paylaşım kopyasına sabitle (Ekran == PDF == Veri Dosyası!)
        var cleanGeneralReport = new OverallGeneralReportRecord
        {
            GeneralReportId = targetReportVersion.GeneralReportId,
            VersionNumber = targetReportVersion.VersionNumber,
            SessionId = targetReportVersion.SessionId,
            RuleVersion = targetReportVersion.RuleVersion,
            GeneratedAtUtc = targetReportVersion.GeneratedAtUtc,
            TotalApplicableWeight = targetReportVersion.TotalApplicableWeight,
            TotalEvaluatedWeight = targetReportVersion.TotalEvaluatedWeight,
            TotalEarnedWeight = targetReportVersion.TotalEarnedWeight,
            OverallScoreOutOf100 = targetReportVersion.OverallScoreOutOf100,
            OverallCoveragePercent = targetReportVersion.OverallCoveragePercent,
            HasSafetyStopInSession = targetReportVersion.HasSafetyStopInSession,
            HasCriticalAlert = targetReportVersion.HasCriticalAlert,
            DecisionHeadlineLabel = targetReportVersion.DecisionHeadlineLabel
        };
        cleanGeneralReport.CriticalFindingsTopList.AddRange(targetReportVersion.CriticalFindingsTopList);
        cleanGeneralReport.TopThreePriorityActions.AddRange(targetReportVersion.TopThreePriorityActions);
        cleanGeneralReport.GroupBreakdowns.AddRange(targetReportVersion.GroupBreakdowns);
        cleanGeneralReport.TimelineEvents.AddRange(targetReportVersion.TimelineEvents);
        cleanGeneralReport.MissingControls.AddRange(targetReportVersion.MissingControls);

        copy.GeneralReports.Add(cleanGeneralReport);
        return copy;
    }

    /// <summary>
    /// E05 — Bakım Öncesi ve Bakım Sonrası İki Oturumu Kıyaslar.
    /// - Eski oturum nesnesini kesinlikle değiştirmez (sabit tutar).
    /// - Değişmiş parçayı (ör. yeni SSD veya yeni RAM takılmışsa) tespit eder ve eski sonucu yeni parçaya taşımaz!
    /// - Güç modu (AC/Pil), yük süresi ve kapsam değişikliklerini işaretler.
    /// </summary>
    public static SessionComparisonReport CompareBeforeAndAfterSessions(
        InspectionSession beforeSession,
        InspectionSession afterSession)
    {
        var beforeEval = beforeSession.GeneralReports.OrderByDescending(r => r.VersionNumber).FirstOrDefault()
                         ?? OverallDecisionRule.BuildGeneralDecisionReport(beforeSession, 1);

        var afterEval = afterSession.GeneralReports.OrderByDescending(r => r.VersionNumber).FirstOrDefault()
                        ?? OverallDecisionRule.BuildGeneralDecisionReport(afterSession, 1);

        var comparison = new SessionComparisonReport
        {
            BeforeSessionId = beforeSession.SessionId,
            AfterSessionId = afterSession.SessionId,
            ComparedAtUtc = DateTimeOffset.UtcNow,
            BeforeScoreOutOf100 = beforeEval.OverallScoreOutOf100,
            AfterScoreOutOf100 = afterEval.OverallScoreOutOf100,
            BeforeCoveragePercent = beforeEval.OverallCoveragePercent,
            AfterCoveragePercent = afterEval.OverallCoveragePercent
        };

        // Koşul farklarını denetle (Kapsam, Güç Modu, Yük Süresi)
        if (beforeEval.OverallCoveragePercent != afterEval.OverallCoveragePercent)
        {
            comparison.ConditionDifferences.Add(
                $"Kapsam Değişikliği: Bakım öncesi kapsam %{beforeEval.OverallCoveragePercent} iken bakım sonrası kapsam %{afterEval.OverallCoveragePercent} oldu.");
        }

        var beforePowerCond = ExtractConditionHint(beforeSession, "B1");
        var afterPowerCond = ExtractConditionHint(afterSession, "B1");
        if (beforePowerCond != afterPowerCond && (!string.IsNullOrWhiteSpace(beforePowerCond) || !string.IsNullOrWhiteSpace(afterPowerCond)))
        {
            comparison.ConditionDifferences.Add($"Güç / Şarj Koşulu Farkı: Önce [{beforePowerCond ?? "Belirtilmedi"}] -> Sonra [{afterPowerCond ?? "Belirtilmedi"}].");
        }

        var beforeLoadCond = ExtractConditionHint(beforeSession, "İ2");
        var afterLoadCond = ExtractConditionHint(afterSession, "İ2");
        if (beforeLoadCond != afterLoadCond && (!string.IsNullOrWhiteSpace(beforeLoadCond) || !string.IsNullOrWhiteSpace(afterLoadCond)))
        {
            comparison.ConditionDifferences.Add($"İşlemci Yük Koşulu Farkı: Önce [{beforeLoadCond ?? "Çalışmadı"}] -> Sonra [{afterLoadCond ?? "Çalışmadı"}].");
        }

        // Grup bazında donanım değişimi ve puan/kazanım farkı
        foreach (var def in OverallDecisionRule.TwelveGroups)
        {
            var bGroup = beforeEval.GroupBreakdowns.FirstOrDefault(g => g.GroupCode == def.GroupCode);
            var aGroup = afterEval.GroupBreakdowns.FirstOrDefault(g => g.GroupCode == def.GroupCode);

            bool hwChanged = false;
            string hwChangeNotice = "Aynı fiziksel donanım";

            if (def.DeviceSplittingCategory.HasValue)
            {
                var beforeKeys = beforeSession.Devices
                    .Where(d => d.Category == def.DeviceSplittingCategory.Value)
                    .Select(d => d.Identity.FingerprintKey)
                    .OrderBy(x => x)
                    .ToList();

                var afterKeys = afterSession.Devices
                    .Where(d => d.Category == def.DeviceSplittingCategory.Value)
                    .Select(d => d.Identity.FingerprintKey)
                    .OrderBy(x => x)
                    .ToList();

                if (!beforeKeys.SequenceEqual(afterKeys, StringComparer.OrdinalIgnoreCase))
                {
                    hwChanged = true;
                    hwChangeNotice = "PARÇA DEĞİŞTİ — Eski oturum sonucu yeni parçaya taşınmadı; bağımsız değerlendirildi.";
                    comparison.ChangedHardwareWarnings.Add($"{def.GroupNameTurkish}: Fiziksel aygıt kimliği değiştiği tespit edildi (parça değişimi / yükseltme).");
                }
            }

            double? bRatio = bGroup is { EvaluatedWeight: > 0.001 }
                ? Math.Round((bGroup.EarnedWeight / bGroup.EvaluatedWeight) * 100.0, 1)
                : null;

            double? aRatio = aGroup is { EvaluatedWeight: > 0.001 }
                ? Math.Round((aGroup.EarnedWeight / aGroup.EvaluatedWeight) * 100.0, 1)
                : null;

            string summary;
            if (hwChanged)
            {
                summary = $"Parça Değişti | Yeni Parça Başarımı: {(aRatio.HasValue ? $"%{aRatio.Value:0}" : "Henüz test edilmedi")} (Eski parça: {(bRatio.HasValue ? $"%{bRatio.Value:0}" : "Test yok")})";
            }
            else if (bRatio.HasValue && aRatio.HasValue)
            {
                var diff = aRatio.Value - bRatio.Value;
                var sign = diff > 0 ? $"+{diff:0.#} puan iyileşme" : (diff < 0 ? $"{diff:0.#} puan gerileme" : "Değişim yok");
                summary = $"Önce: %{bRatio.Value:0} -> Sonra: %{aRatio.Value:0} ({sign})";
            }
            else if (!bRatio.HasValue && aRatio.HasValue)
            {
                summary = $"Önce: Ölçülmedi -> Sonra: %{aRatio.Value:0} (Yeni eklendi)";
            }
            else if (bRatio.HasValue && !aRatio.HasValue)
            {
                summary = $"Önce: %{bRatio.Value:0} -> Sonra: Bu oturumda henüz ölçülmedi (Eski sonuç taşınmadı)";
            }
            else
            {
                summary = "Her iki oturumda da ölçülmedi.";
            }

            comparison.GroupDeltas.Add(new GroupComparisonDelta(
                def.GroupCode,
                def.GroupNameTurkish,
                hwChanged,
                hwChangeNotice,
                bRatio,
                aRatio,
                summary));
        }

        return comparison;
    }

    private static string? ExtractConditionHint(InspectionSession session, string testCode)
    {
        var att = session.Attempts
            .Where(a => a.TestCode.Equals(testCode, StringComparison.OrdinalIgnoreCase) && a.ExecutionState == AttemptExecutionState.Completed)
            .OrderByDescending(a => a.StartedAtUtc)
            .FirstOrDefault();

        return att?.ConditionsSummary;
    }

    private static string RedactNetworkOrUserTerms(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return input;
        var machine = Environment.MachineName;
        var user = Environment.UserName;
        var res = input;
        if (!string.IsNullOrWhiteSpace(machine) && machine.Length >= 3)
        {
            res = res.Replace(machine, "[YEREL_CIHAZ]", StringComparison.OrdinalIgnoreCase);
        }
        if (!string.IsNullOrWhiteSpace(user) && user.Length >= 3)
        {
            res = res.Replace(user, "[KULLANICI]", StringComparison.OrdinalIgnoreCase);
        }
        return res;
    }
}
