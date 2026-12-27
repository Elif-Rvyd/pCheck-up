using System.Runtime.InteropServices;

namespace Ekspertiz.Desktop.Windows;

/// <summary>
/// Mikrofonun ses düzeyini ölçer; ses hiçbir yere kaydedilmez.
/// Dizüstülerdeki gürültü engelleme, konuşma dışındaki sesi tamamen siler ve sağlam mikrofonu sessiz gösterir.
/// Bu yüzden ses, sürücü destekliyorsa işlenmemiş (ham) olarak okunur.
/// </summary>
internal static class MicrophoneMeter
{
    public const int Seconds = 5;

    /// <summary>Beş saniyedeki en yüksek düzey, yüzde olarak. Mikrofon yoksa COMException fırlatır.</summary>
    public static Task<double?> MeasureAsync(IProgress<double> live, CancellationToken cancellationToken) =>
        Task.Run(() => Measure(raw: true, live, cancellationToken) ?? Measure(raw: false, live, cancellationToken), cancellationToken);

    /// <returns>Bu biçimde okunamıyorsa null.</returns>
    private static double? Measure(bool raw, IProgress<double> live, CancellationToken cancellationToken)
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(CaptureFlow, 0, out var device));
        var clientId = typeof(IAudioClient2).GUID;
        Marshal.ThrowExceptionForHR(device.Activate(ref clientId, AllContexts, IntPtr.Zero, out var activated));
        var client = (IAudioClient2)activated;
        var format = IntPtr.Zero;
        try
        {
            if (raw)
            {
                var properties = new ClientProperties { Size = Marshal.SizeOf<ClientProperties>(), Options = RawStream };
                if (client.SetClientProperties(ref properties) < 0) return null;
            }
            Marshal.ThrowExceptionForHR(client.GetMixFormat(out format));
            int channels = Marshal.ReadInt16(format, 2), bits = Marshal.ReadInt16(format, 14);
            if (bits != 32) return null; // Paylaşımlı kipte Windows her zaman 32 bit ondalıklı verir.
            int started = client.Initialize(0, 0, BufferTicks, 0, format, IntPtr.Zero);
            if (raw && started < 0) return null;
            Marshal.ThrowExceptionForHR(started);
            var captureId = typeof(IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref captureId, out var service));
            var capture = (IAudioCaptureClient)service;

            Marshal.ThrowExceptionForHR(client.Start());
            double peak = 0;
            bool any = false;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (clock.Elapsed.TotalSeconds < Seconds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Thread.Sleep(50);
                    double now = 0;
                    while (true)
                    {
                        Marshal.ThrowExceptionForHR(capture.GetNextPacketSize(out var waiting));
                        if (waiting == 0) break;
                        Marshal.ThrowExceptionForHR(capture.GetBuffer(out var data, out var frames, out var flags, out _, out _));
                        // Aygıt açılırken gelen ilk çıtırtı sayılmaz.
                        if ((flags & SilentPacket) == 0 && clock.ElapsedMilliseconds > 300)
                            for (int i = 0; i < frames * channels; i++)
                            {
                                float value = Math.Abs(BitConverter.Int32BitsToSingle(Marshal.ReadInt32(data, i * 4)));
                                if (float.IsFinite(value)) now = Math.Max(now, value);
                            }
                        any = true;
                        Marshal.ThrowExceptionForHR(capture.ReleaseBuffer(frames));
                    }
                    peak = Math.Max(peak, now);
                    live.Report(Math.Min(100, now * 100));
                }
            }
            finally { client.Stop(); }
            return any ? Math.Min(100, peak * 100) : null;
        }
        finally
        {
            if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
            Marshal.ReleaseComObject(client);
            Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(enumerator);
        }
    }

    // ---- Windows ses arabirimi (WASAPI) ----------------------------------------------

    private const int CaptureFlow = 1, AllContexts = 23, RawStream = 1, SilentPacket = 2;
    private const long BufferTicks = 10_000_000; // 1 saniye

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientProperties { public int Size, IsOffload, Category, Options; }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient2
    {
        [PreserveSig] int Initialize(int mode, int flags, long buffer, long period, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long standard, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        [PreserveSig] int IsOffloadCapable(int category, out int capable);
        [PreserveSig] int SetClientProperties(ref ClientProperties properties);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong position, out ulong time);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
