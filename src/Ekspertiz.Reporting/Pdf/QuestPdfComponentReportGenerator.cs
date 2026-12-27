using System.Text;
using Ekspertiz.Application.Interfaces;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace Ekspertiz.Reporting.Pdf;

/// <summary>
/// B02 — QuestPDF tabanlı çevrim dışı Parça Raporu Üreticisi.
/// - İnternet kapalıyken %100 çevrim dışı çalışır.
/// - Parça kimliği (kişisel seri no ve yerel bilgisayar adı ayıklanmış biçimde), test koşulları, puan/kapsam,
///   kontrol bazlı sonuçlar (başarılı, uyarılı, atlanan/eksik), bulgu koordinatları ve yapay zekâ yorum durumu (henüz yoksa açıkça belirtir) yer alır.
/// - Kişisel yerel fotoğrafları ve paylaşım dışı özel notları PDF'e dahil etmez!
/// - Önce geçici (.tmp) PDF dosyasına yazar, boyutunu doğrular ve hedef PDF dosyasına atomik olarak taşır.
/// </summary>
public sealed class QuestPdfComponentReportGenerator : IComponentReportGenerator
{
    static QuestPdfComponentReportGenerator()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    /// <summary>
    /// Raporun tek kaynağı. Ekrandaki metin ve kaydedilen PDF aynı bölümlerden üretilir; bu yüzden içerikleri hiç ayrışmaz.
    /// </summary>
    private sealed record Report(string Title, string Subject, string Details, List<Section> Sections);
    private sealed record Section(string Title, IReadOnlyList<string> Lines, IReadOnlyList<ExpectedResultRow>? Results = null, bool Alert = false);

    private const string PrivacyNote = "Seri numarası, kullanıcı ve ağ adı, kişisel not ve fotoğraflar bu rapora yazılmaz.";

    public string BuildTurkishReportPreviewText(
        InspectionSession session,
        HardwareDevice device,
        ComponentEvaluationSummary evaluation,
        IReadOnlyList<DiagnosticAttempt> attempts,
        ComponentReportRecord reportHeader) => ToText(Component(session, device, evaluation, attempts, reportHeader));

    public Task ExportComponentReportPdfAtomicallyAsync(
        string targetPdfPath,
        InspectionSession session,
        HardwareDevice device,
        ComponentEvaluationSummary evaluation,
        IReadOnlyList<DiagnosticAttempt> attempts,
        ComponentReportRecord reportHeader,
        CancellationToken cancellationToken = default) =>
        SaveAsync(targetPdfPath, () => Component(session, device, evaluation, attempts, reportHeader), cancellationToken);

    public string BuildQuickInspectionPreviewText(InspectionSession session, QuickInspectionSummary summary) => ToText(Quick(session, summary));

    public Task ExportQuickInspectionPdfAtomicallyAsync(
        string targetPdfPath,
        InspectionSession session,
        QuickInspectionSummary summary,
        CancellationToken cancellationToken = default) =>
        SaveAsync(targetPdfPath, () => Quick(session, summary), cancellationToken);

    public string BuildOverallGeneralReportPreviewText(InspectionSession session, OverallGeneralReportRecord report) => ToText(Overall(session, report));

    public Task ExportOverallGeneralReportPdfAtomicallyAsync(
        string targetPdfPath,
        InspectionSession session,
        OverallGeneralReportRecord report,
        CancellationToken cancellationToken = default) =>
        SaveAsync(targetPdfPath, () => Overall(session, report), cancellationToken);

    private static Report Component(InspectionSession session, HardwareDevice device, ComponentEvaluationSummary evaluation,
        IReadOnlyList<DiagnosticAttempt> attempts, ComponentReportRecord header)
    {
        var sections = new List<Section>
        {
            new("Sonuç", Lines(
                $"Donanım puanı: {Score(evaluation.ScoreOutOf100)}",
                $"Test kapsamı: %{evaluation.CoveragePercent}",
                evaluation.UncertaintyExplanation,
                evaluation.HasMoreRecentInterruption ? evaluation.RecentInterruptionNotice : null)),
            Results(ExpectedResultRule.BuildMany(attempts, ExpectedResultRule.CodesForDevice(device), ExpectedResultRule.MissingFor(session, device))),
            new("Parça bilgileri", Lines(
                $"Bilgisayar: {session.ComputerManufacturer} {session.ComputerModel}",
                $"Parça: {device.DisplayTitle}",
                Labelled("Kapasite veya özellik", device.CapacityOrSpec),
                Labelled("Bağlantı", device.ConnectionInterface),
                Labelled("Okunamayan bilgi", device.MissingDataReason))),
            new("Kontroller ve puan gerekçesi", evaluation.ControlBreakdowns.Select(b =>
                $"{b.TestTitle} ({b.TestCode}): {(b.IsEvaluated ? $"{FormatOutcomeTurkish(b.Outcome)}, {b.EarnedWeight:0.#} / {b.ApplicableWeight:0.#} puan" : "Yapılmadı")}. {b.ExplanationTurkish}").ToList())
        };

        if (attempts.FirstOrDefault(a => a.ExecutionState == AttemptExecutionState.Completed) is { } latest)
        {
            var lines = Lines(
                $"{latest.TestName}, {latest.StartedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss}",
                Labelled("Koşullar", latest.ConditionsSummary),
                Labelled("Eksik adımlar", latest.MissingDataReason));
            lines.AddRange(latest.DisplayPointFindings.Select((p, i) =>
                $"İşaretlenen nokta {i + 1}: piksel {p.ReferencePixelX}, {p.ReferencePixelY}. Görüldüğü renkler: {p.ObservedColorsTurkish}"));
            sections.Add(new("Son ölçüm", lines));
        }

        sections.Add(new("Notlar", session.UserAttachments
            .Where(a => a.DeviceId == device.DeviceId && !a.ExcludeFromSharedReport && !string.IsNullOrWhiteSpace(a.UserNote))
            .Select(a => $"{a.CreatedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}: {a.UserNote}").ToList()));
        sections.Add(new("Yorum", Lines(header.AiCommentaryStatus)));
        return new("Parça raporu", device.DisplayTitle,
            $"{HardwareDevice.GetCategoryTurkishName(device.Category)}, rapor no {header.ReportNumber}, sürüm {header.VersionNumber}, {When(header.GeneratedAtUtc)}", sections);
    }

    private static Report Quick(InspectionSession session, QuickInspectionSummary summary)
    {
        var sections = new List<Section>
        {
            new("Sonuç", summary.BlockedByHazardDeclaration
                ? Lines("Test yapılmadı: " + summary.HazardDeclarationDetail)
                : Lines(
                    $"Ön puan: {Score(summary.PreliminaryScoreOutOf100)}",
                    $"Tamamlanan kısa kontroller: %{summary.QuickChecklistCompletionPercent}",
                    $"Bütün testlere göre kapsam: %{summary.OverallCoveragePercent}",
                    $"Süre: {summary.ElapsedTotalSeconds} saniye",
                    summary.IsPartialAt300Seconds && summary.QuickChecklistCompletionPercent < 100
                        ? "Beş dakika dolduğu için sonuç yarım kaldı. Tamamlanan ölçümler korundu." : null), Alert: summary.BlockedByHazardDeclaration),
            new("Riskler", summary.PriorityRisks, Alert: true),
            Results(ExpectedResultRule.BuildMany(session.Attempts, TestGuide.QuickCodes, session.MissingParts)),
            new("Sekiz kısa kontrol", summary.StepItems.Select(s =>
                $"{s.Title} ({s.ControlCode}): {(s.Outcome == FindingOutcome.Unmeasurable && !s.IsCompleted ? "Yapılmadı" : FormatOutcomeTurkish(s.Outcome))}. {s.SummaryText}").ToList()),
            new("Henüz yapılmayan testler", summary.RemainingLongAndMissingTests)
        };
        return new("Hızlı test raporu", $"{session.ComputerManufacturer} {session.ComputerModel}",
            $"Rapor no {summary.QuickRunId}, {When(summary.SummaryOpenedAtUtc ?? summary.StartedAtUtc)}", sections);
    }

    private static Report Overall(InspectionSession session, OverallGeneralReportRecord report)
    {
        var sections = new List<Section>
        {
            new("Karar", Lines(
                report.DecisionHeadlineLabel,
                $"Genel puan: {Score(report.OverallScoreOutOf100)}",
                $"Test kapsamı: %{report.OverallCoveragePercent}",
                $"Kazanılan {report.TotalEarnedWeight:0.##}, değerlendirilen {report.TotalEvaluatedWeight:0.##}, uygulanabilir {report.TotalApplicableWeight:0.##} puan"),
                Alert: report.HasSafetyStopInSession || report.HasCriticalAlert),
            new("Kritik bulgular", report.CriticalFindingsTopList, Alert: true),
            new("Öncelikli işlemler", report.TopThreePriorityActions.Except(report.CriticalFindingsTopList).ToList()),
            Results(ExpectedResultRule.BuildForSession(session)),
            new("Donanım gruplarının puanı", report.GroupBreakdowns.Select(g =>
                $"{g.GroupNameTurkish}: {(g.IsApplicableToMachine ? $"{g.EarnedWeight:0.##} / {g.EvaluatedWeight:0.##} puan, grubun tamamı {g.ApplicableWeight:0.#}" : "Bu bilgisayarda yok")}. {g.ImpactExplanationTurkish}").ToList()),
            new("Eksik kontroller", report.MissingControls.Select(m =>
                $"{m.GroupNameTurkish} ({m.ControlCode}): {m.ReasonTurkish} {m.HowToCompleteStepTurkish}").ToList()),
            new("Zaman çizgisi", report.TimelineEvents.Select(e =>
                $"{When(e.TimestampUtc)}, {e.EventTitleTurkish}{(e.IsProbableCause ? " (olası neden)" : "")}: {e.ExplanationTurkish}").ToList())
        };
        return new("Genel sonuç raporu", $"{session.ComputerManufacturer} {session.ComputerModel}",
            $"Rapor no {report.GeneralReportId}, sürüm {report.VersionNumber}, {When(report.GeneratedAtUtc)}", sections);
    }

    private static Section Results(IReadOnlyList<ExpectedResultRow> rows) =>
        new("Test sonuçları", [], rows.OrderByDescending(r => r.Status).ToList());

    private static List<string> Lines(params string?[] lines) => lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l!).ToList();
    private static string? Labelled(string label, string? value) => string.IsNullOrWhiteSpace(value) ? null : $"{label}: {value}";
    private static string Score(int? score) => score.HasValue ? $"{score.Value} / 100" : "Ölçüm yok";
    private static string When(DateTimeOffset time) => time.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
    private static IEnumerable<Section> Filled(Report report) => report.Sections.Where(s => s.Lines.Count > 0 || s.Results is { Count: > 0 });

    private static IEnumerable<string> Explain(ExpectedResultRow row)
    {
        if (row.Status is not (ExpectationStatus.Warning or ExpectationStatus.Bad)) yield break;
        if (!string.IsNullOrWhiteSpace(row.Problem)) yield return "Problem: " + row.Problem;
        if (!string.IsNullOrWhiteSpace(row.Advice)) yield return "Ne yapmalı: " + row.Advice;
    }

    /// <summary>Her bölüm boş satırla ayrılır ve başlığıyla başlar; ekran bu düzene göre biçimlendirir.</summary>
    private static string ToText(Report report)
    {
        var sb = new StringBuilder();
        sb.AppendLine(report.Title).AppendLine(report.Subject).AppendLine(report.Details);
        foreach (var section in Filled(report))
        {
            sb.AppendLine().AppendLine(section.Title);
            foreach (var row in section.Results ?? [])
            {
                sb.AppendLine($"• {row.Label}: {row.Measured} ({StatusOf(row).Word}). Normal değer: {row.Expected}");
                foreach (var line in Explain(row)) sb.AppendLine("    " + line);
            }
            foreach (var line in section.Lines) sb.AppendLine("• " + line.Trim());
        }
        return sb.AppendLine().AppendLine("Gizlilik").AppendLine(PrivacyNote).ToString();
    }

    private static Task SaveAsync(string targetPdfPath, Func<Report> build, CancellationToken cancellationToken) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        var targetDir = Path.GetDirectoryName(targetPdfPath);
        if (string.IsNullOrWhiteSpace(targetDir)) throw new IOException("Geçersiz PDF kayıt dizini.");
        Directory.CreateDirectory(targetDir);

        // Önce geçici dosyaya yazılır; yarım kalan kayıt var olan raporu bozmaz.
        var tempPdfPath = Path.Combine(targetDir, $".{Path.GetFileNameWithoutExtension(targetPdfPath)}_{Guid.NewGuid():N}.tmp.pdf");
        try
        {
            Compose(build()).GeneratePdf(tempPdfPath);
            var info = new FileInfo(tempPdfPath);
            if (!info.Exists || info.Length < 100) throw new IOException("Üretilen PDF dosyası doğrulanamadı.");
            File.Move(tempPdfPath, targetPdfPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPdfPath)) File.Delete(tempPdfPath); }
            catch { }
            throw;
        }
    }, cancellationToken);

    private static Document Compose(Report report) => Document.Create(container => container.Page(page =>
    {
        page.Size(PageSizes.A4);
        page.Margin(40);
        page.DefaultTextStyle(x => x.FontSize(10).FontColor(Colors.Grey.Darken4).LineHeight(1.35f));

        page.Content().Column(col =>
        {
            col.Spacing(18);
            col.Item().Column(top =>
            {
                top.Spacing(3);
                top.Item().Text(report.Title).FontSize(22).Bold().FontColor(Colors.Black);
                top.Item().Text(report.Subject).FontSize(13).SemiBold();
                top.Item().Text(report.Details).FontSize(9).FontColor(Colors.Grey.Darken1);
            });

            foreach (var section in Filled(report))
                col.Item().Column(part =>
                {
                    part.Spacing(6);
                    part.Item().EnsureSpace(60).Text(section.Title).FontSize(13).Bold().FontColor(section.Alert ? Colors.Red.Darken3 : Colors.Black);
                    foreach (var row in section.Results ?? []) part.Item().ShowEntire().Element(e => ComposeResult(e, row));
                    foreach (var line in section.Lines)
                        part.Item().Row(r =>
                        {
                            r.ConstantItem(12).Text("•");
                            r.RelativeItem().Text(line.Trim());
                        });
                });
            col.Item().Text(PrivacyNote).FontSize(9).FontColor(Colors.Grey.Darken1);
        });

        page.Footer().AlignCenter().Text(txt =>
        {
            txt.DefaultTextStyle(x => x.FontSize(8.5f).FontColor(Colors.Grey.Darken1));
            txt.Span("pCheck-up, sayfa ");
            txt.CurrentPageNumber();
            txt.Span(" / ");
            txt.TotalPages();
        });
    }));

    private static void ComposeResult(IContainer container, ExpectedResultRow row)
    {
        var (word, color) = StatusOf(row);
        container.Background(Colors.Grey.Lighten4).Padding(10).Column(card =>
        {
            card.Spacing(4);
            card.Item().Row(top =>
            {
                top.RelativeItem().Text(row.Label).FontSize(11).SemiBold();
                top.ConstantItem(80).AlignRight().Text(word).SemiBold().FontColor(color);
            });
            card.Item().Row(values =>
            {
                values.RelativeItem().Text($"Sonuç: {row.Measured}");
                values.RelativeItem().Text($"Normal değer: {row.Expected}");
            });
            foreach (var line in Explain(row))
                card.Item().Row(r =>
                {
                    r.ConstantItem(12).Text("•");
                    r.RelativeItem().Text(line);
                });
        });
    }

    private static (string Word, string Color) StatusOf(ExpectedResultRow row) => row.Status switch
    {
        ExpectationStatus.Good => ("Normal", Colors.Green.Darken3),
        ExpectationStatus.Warning => ("Dikkat", Colors.Orange.Darken4),
        ExpectationStatus.Bad => ("Sorun", Colors.Red.Darken3),
        _ when row.Absent => ("Yok", Colors.Grey.Darken1),
        _ => ("Ölçülmedi", Colors.Grey.Darken1)
    };

    public string BuildSessionComparisonPreviewText(SessionComparisonReport cmp)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"BAKIM ÖNCESİ VE BAKIM SONRASI OTURUM KARŞILAŞTIRMASI (E05)");
        sb.AppendLine($"ÖNCEKİ OTURUM : {cmp.BeforeSessionId}  (Puan: {(cmp.BeforeScoreOutOf100?.ToString() ?? "Ölçüm Yok")} • Kapsam: %{cmp.BeforeCoveragePercent})");
        sb.AppendLine($"SONRAKİ OTURUM: {cmp.AfterSessionId}  (Puan: {(cmp.AfterScoreOutOf100?.ToString() ?? "Ölçüm Yok")} • Kapsam: %{cmp.AfterCoveragePercent})");
        sb.AppendLine(new string('=', 76));

        if (cmp.ChangedHardwareWarnings.Count > 0)
        {
            sb.AppendLine("TESPİT EDİLEN PARÇA DEĞİŞİKLİKLERİ (Eski Sonuç Yeni Parçaya Taşınmadı!):");
            foreach (var hw in cmp.ChangedHardwareWarnings)
            {
                sb.AppendLine($" [PARÇA DEĞİŞİMİ] {hw}");
            }
            sb.AppendLine(new string('-', 76));
        }

        if (cmp.ConditionDifferences.Count > 0)
        {
            sb.AppendLine("KOŞUL VE KAPSAM DEĞİŞİKLİKLERİ:");
            foreach (var cd in cmp.ConditionDifferences)
            {
                sb.AppendLine($" • {cd}");
            }
            sb.AppendLine(new string('-', 76));
        }

        sb.AppendLine("GRUP BAZLI FARKLAR:");
        foreach (var d in cmp.GroupDeltas)
        {
            sb.AppendLine($" • {d.GroupNameTurkish,-18} | {d.DeltaSummaryTurkish}");
        }

        return sb.ToString();
    }

    private static string FormatOutcomeTurkish(FindingOutcome outcome) => outcome switch
    {
        FindingOutcome.Pass => "Geçti",
        FindingOutcome.ObservationNoted => "Uyarı (Gözlem)",
        FindingOutcome.Warning => "Uyarı",
        FindingOutcome.Issue => "Sorun",
        FindingOutcome.Unmeasurable => "Ölçülemedi",
        FindingOutcome.NotApplicable => "Uygulanamaz",
        _ => outcome.ToString()
    };
}
