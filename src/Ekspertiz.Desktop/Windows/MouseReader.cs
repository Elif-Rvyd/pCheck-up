using System.Runtime.InteropServices;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Fare testi öndeyken farenin kendi saydığı adımları okur (Windows Raw Input). İmleç hızı ayarı bu sayıları değiştirmez.</summary>
internal sealed class MouseReader : IDisposable
{
    private const uint WmInput = 0x00FF, RidInput = 0x10000003, Remove = 0x1;
    private static readonly uint HeaderSize = (uint)(8 + 2 * IntPtr.Size);

    private readonly IntPtr _window;
    private readonly SubclassProc _proc; // çöp toplayıcı silmesin diye alanda tutulur
    private readonly Action<int, int, bool, bool> _onInput;
    private bool _disposed;

    /// <param name="onInput">Yatay adım, dikey adım, sol düğme basıldı mı, sol düğme bırakıldı mı.</param>
    public MouseReader(IntPtr window, Action<int, int, bool, bool> onInput)
    {
        _window = window;
        _onInput = onInput;
        _proc = WindowProc;
        if (!SetWindowSubclass(window, _proc, 2, 0)) throw new InvalidOperationException("Fare okunamadı.");
        if (!Register(0, window))
        {
            RemoveWindowSubclass(window, _proc, 2);
            throw new InvalidOperationException("Windows fare okumaya izin vermedi.");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Register(Remove, IntPtr.Zero);
        RemoveWindowSubclass(_window, _proc, 2);
    }

    private static bool Register(uint flags, IntPtr window)
    {
        var devices = new[] { new RawDevice { Page = 1, Usage = 2, Flags = flags, Window = window } };
        return RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<RawDevice>());
    }

    private nint WindowProc(IntPtr window, uint message, nint w, nint l, nuint id, nuint data)
    {
        if (message == WmInput)
        {
            var size = (uint)Marshal.SizeOf<RawMouseInput>();
            // Tür 0 faredir; 1. bayrak kalem ve uzak masaüstü gibi mutlak konum bildirenleri gösterir.
            if (GetRawInputData(l, RidInput, out var input, ref size, HeaderSize) is not uint.MaxValue and not 0 && input.Type == 0)
            {
                bool relative = (input.Flags & 1) == 0;
                _onInput(relative ? input.X : 0, relative ? input.Y : 0, (input.Buttons & 1) != 0, (input.Buttons & 2) != 0);
            }
        }
        return DefSubclassProc(window, message, w, l);
    }

    private delegate nint SubclassProc(IntPtr window, uint message, nint w, nint l, nuint id, nuint data);

    [StructLayout(LayoutKind.Sequential)] private struct RawDevice { public ushort Page, Usage; public uint Flags; public IntPtr Window; }
    // RAWINPUTHEADER (64 bitte 24 bayt) ve RAWMOUSE (24 bayt)
    [StructLayout(LayoutKind.Sequential)]
    private struct RawMouseInput
    {
        public uint Type, Size; public IntPtr Device; public nint W;
        public uint Flags; public ushort Buttons, ButtonData; public uint RawButtons; public int X, Y; public uint Extra;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(nint input, uint command, out RawMouseInput data, ref uint size, uint headerSize);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr window, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr window, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(IntPtr window, uint message, nint w, nint l);
}
