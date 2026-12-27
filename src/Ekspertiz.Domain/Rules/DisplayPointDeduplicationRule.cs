using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Domain.Rules;

/// <summary>
/// A05 - E1 Beş Renk Testi nokta birleştirme kuralı.
/// Aynı monitörde farklı renklerde aynı noktaya (veya tıklama tolerans yarıçapına) konulan işaretleri
/// tek bir gözlem bulgusunda birleştirir. Toplam çalışan piksel sayısını hesaplamaz.
/// </summary>
public static class DisplayPointDeduplicationRule
{
    /// <summary>
    /// İnsan eliyle fare tıklaması için varsayılan piksel yakınlık toleransı (ör. 18 px) ve oransal karşılığı.
    /// </summary>
    public const int DefaultPixelTolerance = 18;
    public const double FallbackNormalizedTolerance = 0.012;

    // This describes marked locations on the active image, not physical panel health.
    public static double? ObservedPercent(int uniqueCount, int? width, int? height)
    {
        if (width is not > 0 || height is not > 0 || uniqueCount < 0) return null;
        long total = (long)width.Value * height.Value;
        return uniqueCount > total ? null : 100d * uniqueCount / total;
    }

    public static string DescribeMarks(int count, int? width, int? height)
    {
        var percent = ObservedPercent(count, width, height);
        return percent.HasValue
            ? FormattableString.CurrentCulture($"{count} tekil işaret  ·  Gözlem oranı %{percent.Value:0.########}")
            : $"{count} tekil işaret  ·  Oran hesaplanamadı";
    }

    public static List<DisplayPointObservationFinding> MergeMarksIntoFindings(
        IEnumerable<RawColorMark> marks,
        int pixelTolerance = DefaultPixelTolerance)
    {
        var findings = new List<DisplayPointObservationFinding>();

        foreach (var mark in marks)
        {
            var toleranceX = mark.PanelWidthPx > 0
                ? Math.Max((double)pixelTolerance / mark.PanelWidthPx, 0.002)
                : FallbackNormalizedTolerance;

            var toleranceY = mark.PanelHeightPx > 0
                ? Math.Max((double)pixelTolerance / mark.PanelHeightPx, 0.002)
                : FallbackNormalizedTolerance;

            var existing = findings.FirstOrDefault(f =>
            {
                var dx = (f.NormalizedX - mark.NormalizedX) / toleranceX;
                var dy = (f.NormalizedY - mark.NormalizedY) / toleranceY;
                return (dx * dx) + (dy * dy) <= 1.0;
            });

            if (existing is null)
            {
                findings.Add(new DisplayPointObservationFinding
                {
                    FindingId = $"FND-{Guid.NewGuid():N}"[..12],
                    NormalizedX = mark.NormalizedX,
                    NormalizedY = mark.NormalizedY,
                    ReferencePixelX = mark.PixelX,
                    ReferencePixelY = mark.PixelY,
                    ObservedColors = new List<DisplayTestColor> { mark.Color },
                    Source = DataSourceKind.UserObservation
                });
            }
            else
            {
                if (!existing.ObservedColors.Contains(mark.Color))
                {
                    existing.ObservedColors.Add(mark.Color);
                }
            }
        }

        return findings;
    }
}
