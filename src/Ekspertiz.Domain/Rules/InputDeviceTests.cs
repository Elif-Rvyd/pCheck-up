namespace Ekspertiz.Domain.Rules;

/// <summary>
/// Klavyenin saniyede kaç kez bilgi gönderebildiğini (Hz) tuş sinyallerinin zaman aralığından bulur.
/// Hangi tuşa basıldığı tutulmaz, yalnızca zamanlar kullanılır.
/// </summary>
public static class KeyboardRate
{
    public const int NeededSignals = 40;
    private const double SameReport = .6, Longest = 60, Tolerance = .15;
    private static readonly double[] Standard = [125, 250, 500, 1000];

    /// <param name="milliseconds">Basma ve bırakma sinyallerinin sıralı zamanları.</param>
    /// <returns>Yaklaşık Hz; yeterli veya yeterince hızlı basış yoksa null.</returns>
    public static double? Estimate(IReadOnlyList<double> milliseconds)
    {
        // Aynı anda gelen sinyaller tek pakettir; uzun bekleme ise klavyeyi değil kullanıcıyı ölçer.
        var gaps = milliseconds.Zip(milliseconds.Skip(1), (first, second) => second - first)
            .Where(gap => gap is >= SameReport and <= Longest).Order().ToList();
        if (gaps.Count < NeededSignals) return null;

        // Klavye belirli aralıklarla okunur; bütün aralıklar bu sürenin katı olur. Uyan en uzun süre aranır.
        for (double period = 20; period >= 1.8; period -= .05)
        {
            var steps = gaps.Select(gap => (Gap: gap, Count: Math.Round(gap / period))).ToList();
            var hits = steps.Where(s => s.Count >= 1 && Math.Abs(s.Gap - s.Count * period) <= Tolerance * period).ToList();
            if (hits.Count < gaps.Count * .85) continue;
            double exact = hits.Sum(s => s.Gap * s.Count) / hits.Sum(s => s.Count * s.Count);
            return Snap(1000 / exact);
        }

        // Düzenli aralık görünmüyorsa klavye daha sık okunuyordur; en kısa aralıklar alt sınırı verir.
        double fastest = 1000 / gaps[4];
        return fastest < 100 ? null : Snap(Math.Min(fastest, 1000));
    }

    private static double Snap(double rate)
    {
        double near = Standard.MinBy(s => Math.Abs(s - rate));
        return Math.Abs(near - rate) <= near * .08 ? near : Math.Round(rate);
    }
}

/// <summary>
/// Farenin DPI değerini ölçer: sol düğme basılıyken bilinen bir mesafe kaydırılır, farenin saydığı adım bölünür.
/// Windows'un imleç hızı ve ivmesi sonucu etkilemez.
/// </summary>
public sealed class MouseDpiTest
{
    /// <summary>Banka kartlarının uzun kenarı bütün dünyada aynıdır (ISO 7810).</summary>
    public const double CardCentimeters = 8.56;
    public const double MaxSpreadPercent = 20;
    private const double LowestDpi = 100;

    private readonly List<double> _counts = [];
    private long _x, _y;

    public bool Moving { get; private set; }
    public IReadOnlyList<double> Counts => _counts;
    public bool IsComplete => _counts.Count == 3;

    public void Press() => (Moving, _x, _y) = (true, 0, 0);

    public void Move(int x, int y)
    {
        if (Moving) (_x, _y) = (_x + x, _y + y);
    }

    /// <returns>Geçerli denemenin DPI değeri; fare neredeyse hiç kaymadıysa null.</returns>
    public double? Release()
    {
        if (!Moving || IsComplete) { Moving = false; return null; }
        Moving = false;
        double counts = Math.Sqrt((double)_x * _x + (double)_y * _y), dpi = counts / (CardCentimeters / 2.54);
        if (dpi < LowestDpi) return null;
        _counts.Add(counts);
        return dpi;
    }

    public void Reset()
    {
        _counts.Clear();
        Moving = false;
    }

    /// <summary>Üç deneme birbirine yakın mı? Değilse mesafe elle tutturulamamıştır, sonuç kullanılmaz.</summary>
    public bool IsConsistent => IsComplete && _counts.Max(c => Math.Abs(c - _counts.Average())) <= _counts.Average() * MaxSpreadPercent / 100;
}
