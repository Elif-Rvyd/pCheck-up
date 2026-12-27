using System.Diagnostics;
using System.Numerics;
using Ekspertiz.Domain.Models;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Ekspertiz.Tests")]

namespace Ekspertiz.Diagnostics.Deep;

/// <summary>FFT throughput and managed copy throughput under the D02 load guard.</summary>
internal static class PerformanceSuite
{
    private const int Size = 4096;
    private const int BufferBytes = 32 * 1024 * 1024;
    internal static int Workers => Math.Clamp(Environment.ProcessorCount - 1, 1, 16);
    private static readonly Complex[] Roots = Enumerable.Range(0, Size / 2)
        .Select(i => Complex.FromPolarCoordinates(1, -2 * Math.PI * i / Size)).ToArray();

    // Iterative radix-2 FFT with bit-reversal permutation and precomputed twiddles.
    internal static void Transform(Complex[] data, bool inverse)
    {
        for (int i = 1, j = 0; i < Size; i++)
        {
            int bit = Size >> 1;
            while ((j & bit) != 0) { j ^= bit; bit >>= 1; }
            j ^= bit;
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
        }
        for (int width = 2; width <= Size; width <<= 1)
        {
            int half = width / 2;
            for (int start = 0; start < Size; start += width)
            for (int k = 0; k < half; k++)
            {
                var w = Roots[k * (Size / width)];
                var a = data[start + k];
                var b = data[start + k + half] * (inverse ? Complex.Conjugate(w) : w);
                data[start + k] = a + b;
                data[start + k + half] = a - b;
            }
        }
    }

    internal static bool RoundTrip(Complex[] input, Complex[] work)
    {
        input.CopyTo(work, 0);
        Transform(work, false);
        Transform(work, true);
        for (int i = 0; i < Size; i++)
        {
            var delta = work[i] / Size - input[i];
            if (!(Math.Abs(delta.Real) < 1e-9 && Math.Abs(delta.Imaginary) < 1e-9)) return false;
        }
        return true;
    }

    /// <param name="finished">Biten ölçümler sırayla buraya yazılır; test yarıda kesilirse kaybolmazlar.</param>
    internal static (List<BenchmarkSeries> Series, int Errors) Run(int seconds, CancellationToken token, BenchmarkSeries?[]? finished = null)
    {
        var results = finished ?? new BenchmarkSeries?[3];
        var clock = Stopwatch.StartNew();
        var rng = new Random(1741);
        var input = Enumerable.Range(0, Size).Select(_ => new Complex(rng.NextDouble(), rng.NextDouble())).ToArray();
        var scratch = Enumerable.Range(0, Workers).Select(_ => new Complex[Size]).ToArray();
        var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Workers };
        int errors = 0;
        double phase = (seconds - 0.4) / 3d;
        double window = Math.Min(.25, phase / 9);
        // En çok ısıtan ölçüm (bütün çekirdekler) sona bırakılır.
        int[] order = [0, 2, 1];
        for (int step = 0; step < order.Length; step++)
        {
            int stage = order[step];
            token.ThrowIfCancellationRequested();
            double deadline = (step + 1) * phase;
            var samples = new List<double>();
            var src = stage == 2 ? new byte[BufferBytes] : Array.Empty<byte>();
            var dst = new byte[src.Length];
            if (stage == 2) rng.NextBytes(src);

            double Measure()
            {
                long start = Stopwatch.GetTimestamp();
                long count = 0;
                bool Continue() => Stopwatch.GetElapsedTime(start).TotalSeconds < window;
                if (stage == 2)
                {
                    src[0]++; // make each batch distinguishable
                    do
                    {
                        token.ThrowIfCancellationRequested();
                        src.AsSpan().CopyTo(dst);
                        count++;
                    } while (Continue());
                }
                else
                {
                    void Worker(int i)
                    {
                        long local = 0;
                        while (Continue())
                        {
                            token.ThrowIfCancellationRequested();
                            if (!RoundTrip(input, scratch[i])) Interlocked.Increment(ref errors);
                            local++;
                        }
                        Interlocked.Add(ref count, local);
                    }
                    if (stage == 0) Worker(0);
                    else Parallel.For(0, Workers, options, Worker);
                }
                double elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
                if (stage == 2 && !src.AsSpan().SequenceEqual(dst)) errors++;
                return stage == 2 ? count * (double)BufferBytes / (1L << 30) / elapsed : count / elapsed;
            }

            Measure(); // untimed for scoring: first touch, JIT and thread scheduling
            while (clock.Elapsed.TotalSeconds + window <= deadline)
            {
                double value = Measure();
                if (value > 0 && double.IsFinite(value)) samples.Add(value);
            }
            if (samples.Count >= 3)
                results[stage] = new BenchmarkSeries(stage switch
                {
                    0 => "FFT • tek iş parçacığı",
                    1 => $"FFT • {Workers} iş parçacığı",
                    _ => "Bellek kopyalama • 32 MiB"
                }, stage == 2 ? "GiB/sn" : "çift/sn", samples.ToArray());
        }
        return (results.OfType<BenchmarkSeries>().ToList(), errors);
    }
}
