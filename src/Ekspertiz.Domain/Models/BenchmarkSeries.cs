namespace Ekspertiz.Domain.Models;

/// <summary>Raw, untrimmed observations. Percentiles interpolate between consecutive order statistics.</summary>
public sealed record BenchmarkSeries(string Name, string Unit, double[] Samples)
{
    public static double Percentile(IEnumerable<double> source, double p)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(p);
        if (!double.IsFinite(p) || p > 1) throw new ArgumentOutOfRangeException(nameof(p));
        var sorted = source.Order().ToArray();
        if (sorted.Length == 0 || sorted.Any(x => !double.IsFinite(x)))
            throw new ArgumentException("Sonlu ölçümler gerekli.", nameof(source));
        double rank = (sorted.Length - 1) * p;
        int left = (int)rank;
        return sorted[left] + (sorted[(int)Math.Ceiling(rank)] - sorted[left]) * (rank - left);
    }

    public double Median => Percentile(Samples, .5);
    public double P10 => Percentile(Samples, .1);
    public double P90 => Percentile(Samples, .9);
    public double RelativeMad
    {
        get
        {
            double center = Median;
            return 100 * Percentile(Samples.Select(x => Math.Abs(x - center)), .5) / center;
        }
    }

    public string Describe() =>
        $"{Name}   {Median:N2} {Unit}   •   P10–P90  {P10:N2}–{P90:N2}   •   MAD %{RelativeMad:0.0}   •   {Samples.Length} örnek";
}
