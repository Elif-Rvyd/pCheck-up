using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Ekspertiz.Domain.Models;
using Microsoft.Win32.SafeHandles;

namespace Ekspertiz.Diagnostics.Deep;

/// <summary>Kısa bellek ve önbelleksiz disk hız ölçümleri.</summary>
internal static class ThroughputProbe
{
    private const int Block = 8 * 1024 * 1024;
    private const FileOptions NoBuffering = (FileOptions)0x20000000; // FILE_FLAG_NO_BUFFERING

    /// <summary>Tek çekirdekle okuma, yazma ve kopyalama. Önbelleğe sığmaması için 128 MiB kullanır.</summary>
    internal static List<BenchmarkSeries> Memory(CancellationToken token)
    {
        const int bytes = 128 * 1024 * 1024;
        var source = GC.AllocateUninitializedArray<ulong>(bytes / 8);
        var target = GC.AllocateUninitializedArray<ulong>(bytes / 8);
        ulong seed = 1, sink = 0;
        source.AsSpan().Fill(seed);
        target.AsSpan().Fill(seed);

        BenchmarkSeries Measure(string name, Action pass)
        {
            var speeds = new List<double>();
            for (int i = 0; i < 6; i++)
            {
                token.ThrowIfCancellationRequested();
                long start = Stopwatch.GetTimestamp();
                pass();
                double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
                if (i > 0 && seconds > 0) speeds.Add(bytes / (double)(1 << 30) / seconds);
            }
            return new BenchmarkSeries(name, "GiB/sn", speeds.ToArray());
        }

        var results = new List<BenchmarkSeries>
        {
            Measure("Bellek okuma", () =>
            {
                var vectors = MemoryMarshal.Cast<ulong, Vector<ulong>>(source.AsSpan());
                Vector<ulong> a = default, b = default, c = default, d = default;
                for (int i = 0; i <= vectors.Length - 4; i += 4)
                {
                    a ^= vectors[i]; b ^= vectors[i + 1]; c ^= vectors[i + 2]; d ^= vectors[i + 3];
                }
                sink ^= Vector.Sum(a ^ b ^ c ^ d);
            }),
            Measure("Bellek yazma", () => target.AsSpan().Fill(++seed)),
            Measure("Bellek kopyalama", () => source.AsSpan().CopyTo(target))
        };
        GC.KeepAlive(sink);
        return results;
    }

    /// <summary>Var olan dosyaları salt okunur ve önbelleksiz okur.</summary>
    internal static unsafe (BenchmarkSeries? Series, long Bytes) Read(IEnumerable<string> files, CancellationToken token)
    {
        var speeds = new List<double>();
        long total = 0;
        var memory = (byte*)NativeMemory.AlignedAlloc(Block, 4096);
        try
        {
            foreach (var file in files)
            {
                using var handle = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, NoBuffering);
                long length = RandomAccess.GetLength(handle);
                for (long offset = 0; offset + Block <= length && speeds.Count < 33; offset += Block)
                {
                    token.ThrowIfCancellationRequested();
                    speeds.Add(Timed(() => ReadBlock(handle, memory, offset)));
                    total += Block;
                }
                if (speeds.Count >= 33) break;
            }
        }
        finally { NativeMemory.AlignedFree(memory); }
        // İlk blok disk uyanma süresini içerebilir.
        return speeds.Count < 4 ? (null, total) : (new BenchmarkSeries("Sıralı okuma", "MiB/sn", speeds.Skip(1).ToArray()), total);
    }

    /// <summary>Geçici dosyayı önbelleksiz yazar, geri okur ve özetini karşılaştırır. Dosyayı çağıran siler.</summary>
    internal static unsafe (BenchmarkSeries Write, BenchmarkSeries Read, bool Match) WriteAndVerify(string path, int blocks, CancellationToken token)
    {
        var write = new List<double>();
        var read = new List<double>();
        using var expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var actual = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var memory = (byte*)NativeMemory.AlignedAlloc(Block, 4096);
        try
        {
            using (var handle = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, NoBuffering | FileOptions.WriteThrough))
                for (int i = 0; i < blocks; i++)
                {
                    token.ThrowIfCancellationRequested();
                    RandomNumberGenerator.Fill(new Span<byte>(memory, Block));
                    expected.AppendData(new ReadOnlySpan<byte>(memory, Block));
                    long offset = (long)i * Block;
                    write.Add(Timed(() => RandomAccess.Write(handle, new ReadOnlySpan<byte>(memory, Block), offset)));
                }
            using (var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, NoBuffering))
                for (int i = 0; i < blocks; i++)
                {
                    token.ThrowIfCancellationRequested();
                    long offset = (long)i * Block;
                    read.Add(Timed(() => ReadBlock(handle, memory, offset)));
                    actual.AppendData(new ReadOnlySpan<byte>(memory, Block));
                }
        }
        finally { NativeMemory.AlignedFree(memory); }
        return (new BenchmarkSeries("Sıralı yazma", "MiB/sn", write.ToArray()), new BenchmarkSeries("Sıralı okuma", "MiB/sn", read.ToArray()),
            expected.GetHashAndReset().AsSpan().SequenceEqual(actual.GetHashAndReset()));
    }

    private static unsafe void ReadBlock(SafeFileHandle handle, byte* memory, long offset)
    {
        int done = 0;
        while (done < Block)
        {
            int count = RandomAccess.Read(handle, new Span<byte>(memory + done, Block - done), offset + done);
            if (count <= 0) throw new EndOfStreamException();
            done += count;
        }
    }

    private static double Timed(Action action)
    {
        long start = Stopwatch.GetTimestamp();
        action();
        return Block / (double)(1 << 20) / Stopwatch.GetElapsedTime(start).TotalSeconds;
    }
}
