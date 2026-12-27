using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Test seslerini bellekte üretir ve varsayılan çıkıştan çalar. Dosya oluşturmaz, internet kullanmaz.</summary>
internal static class SoundPlayer
{
    private const int Rate = 44100;
    private static GCHandle _playing;

    public static bool Play(byte[] wave)
    {
        Stop();
        _playing = GCHandle.Alloc(wave, GCHandleType.Pinned);
        // SND_ASYNC | SND_NODEFAULT | SND_MEMORY
        if (PlaySound(_playing.AddrOfPinnedObject(), IntPtr.Zero, 0x1 | 0x2 | 0x4)) return true;
        Stop();
        return false;
    }

    public static void Stop()
    {
        PlaySound(IntPtr.Zero, IntPtr.Zero, 0);
        if (_playing.IsAllocated) _playing.Free();
    }

    /// <summary>Yalnızca bir kanalda iki notalık kısa ses.</summary>
    public static byte[] Channel(bool left) => Render(1.6, t =>
    {
        double local = t % .8, tone = Math.Sin(2 * Math.PI * (t < .8 ? 523.25 : 659.25) * t) * Math.Exp(-local * 3);
        return left ? (tone, 0) : (0, tone);
    });

    /// <summary>40 Hz'den 12 kHz'e yükselen ses; titreşim ve cızırtı en kolay burada duyulur.</summary>
    public static byte[] Sweep() => Render(7, t =>
    {
        const double low = 40, high = 12000, length = 7;
        double k = Math.Log(high / low);
        double tone = .8 * Math.Sin(2 * Math.PI * low * length / k * (Math.Exp(t / length * k) - 1));
        return (tone, tone);
    });

    /// <summary>Uygulama için üretilen kısa parça: bas, akor ve soldan sağa gezen melodi.</summary>
    public static byte[] Music()
    {
        double[][] chords = [[261.63, 329.63, 392.00], [196.00, 246.94, 392.00], [220.00, 261.63, 329.63], [174.61, 220.00, 349.23]];
        int[] melody = [0, 2, 1, 2, 0, 1, 2, 1];
        return Render(12, t =>
        {
            int bar = (int)(t / 1.5) % 4;
            double inBar = t % 1.5, step = 1.5 / 8, inStep = inBar % step;
            var chord = chords[bar];
            double bass = Math.Sin(2 * Math.PI * chord[0] / 4 * t) * .45 * Math.Exp(-inBar % .75 * 1.5);
            double pad = chord.Sum(f => Math.Sin(2 * Math.PI * f * t)) * .07;
            double note = chord[melody[(int)(inBar / step) % 8]] * 2;
            double lead = (Math.Sin(2 * Math.PI * note * t) + .3 * Math.Sin(4 * Math.PI * note * t)) * .35 * Math.Exp(-inStep * 9);
            double pan = .5 + .5 * Math.Sin(2 * Math.PI * t / 6);
            return (bass + pad + lead * (1 - pan), bass + pad + lead * pan);
        });
    }

    private static byte[] Render(double seconds, Func<double, (double Left, double Right)> source)
    {
        int frames = (int)(seconds * Rate), size = frames * 4;
        var wave = new byte[44 + size];
        var head = wave.AsSpan();
        "RIFF"u8.CopyTo(head);
        BinaryPrimitives.WriteInt32LittleEndian(head[4..], 36 + size);
        "WAVEfmt "u8.CopyTo(head[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(head[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(head[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(head[22..], 2);
        BinaryPrimitives.WriteInt32LittleEndian(head[24..], Rate);
        BinaryPrimitives.WriteInt32LittleEndian(head[28..], Rate * 4);
        BinaryPrimitives.WriteInt16LittleEndian(head[32..], 4);
        BinaryPrimitives.WriteInt16LittleEndian(head[34..], 16);
        "data"u8.CopyTo(head[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(head[40..], size);
        for (int i = 0; i < frames; i++)
        {
            double t = i / (double)Rate;
            double fade = Math.Clamp(Math.Min(t, seconds - t) / .02, 0, 1) * .4;
            var (left, right) = source(t);
            BinaryPrimitives.WriteInt16LittleEndian(head[(44 + i * 4)..], (short)(Math.Clamp(left * fade, -1, 1) * 32000));
            BinaryPrimitives.WriteInt16LittleEndian(head[(46 + i * 4)..], (short)(Math.Clamp(right * fade, -1, 1) * 32000));
        }
        return wave;
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(IntPtr sound, IntPtr module, uint flags);
}
