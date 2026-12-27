using System.Runtime.InteropServices;
using Ekspertiz.Domain.Rules;

namespace Ekspertiz.Desktop.Windows;

/// <summary>
/// Klavye testi penceresi öndeyken fiziksel tuş sinyallerini okur (Windows Raw Input).
/// Başka programlara yazılanları görmez; INPUTSINK bilerek kullanılmaz. Okurken Windows ve Tab gibi tuşlar pencereyi değiştirmez.
/// </summary>
internal sealed class KeyboardReader : IDisposable
{
    private const uint WmInput = 0x00FF, RidInput = 0x10000003;
    private const uint Remove = 0x1, NoLegacy = 0x30, NoHotkeys = 0x200;
    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<RawHeader>();

    private readonly IntPtr _window;
    private readonly SubclassProc _proc; // çöp toplayıcı silmesin diye alanda tutulur
    private readonly Action<int, bool, long> _onKey;
    private bool _disposed;

    public KeyboardReader(IntPtr window, Action<int, bool, long> onKey)
    {
        _window = window;
        _onKey = onKey;
        _proc = WindowProc;
        if (!SetWindowSubclass(window, _proc, 1, 0)) throw new InvalidOperationException("Klavye okunamadı.");
        if (!Register(NoLegacy | NoHotkeys, window))
        {
            RemoveWindowSubclass(window, _proc, 1);
            _disposed = true;
            throw new InvalidOperationException("Windows klavye okumaya izin vermedi.");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Register(Remove, IntPtr.Zero);
        RemoveWindowSubclass(_window, _proc, 1);
    }

    /// <summary>Tuşun üstündeki karakter, kullanılan klavye düzeninden okunur (Q, F veya İngilizce).</summary>
    public static string? CapFromLayout(int scanCode)
    {
        var layout = GetKeyboardLayout(0);
        var virtualKey = MapVirtualKeyEx((uint)scanCode, 1, layout);
        var character = (char)(MapVirtualKeyEx(virtualKey, 2, layout) & 0xFFFF);
        if (character <= ' ') return null;
        return character == 'i' ? "İ" : character == 'ı' ? "I" : char.ToUpperInvariant(character).ToString();
    }

    private static bool Register(uint flags, IntPtr window)
    {
        var devices = new[] { new RawDevice { Page = 1, Usage = 6, Flags = flags, Window = window } };
        return RegisterRawInputDevices(devices, 1, (uint)Marshal.SizeOf<RawDevice>());
    }

    private nint WindowProc(IntPtr window, uint message, nint w, nint l, nuint id, nuint data)
    {
        if (message == WmInput)
        {
            var size = (uint)Marshal.SizeOf<RawInput>();
            if (GetRawInputData(l, RidInput, out var input, ref size, HeaderSize) is not uint.MaxValue and not 0
                && input.Header.Type == 1 && input.Key.VirtualKey != 0xFF)
            {
                var key = input.Key;
                var code = (key.Flags & 4) != 0 ? FullKeyboardTest.PauseCode : key.MakeCode | ((key.Flags & 2) != 0 ? 0xE000 : 0);
                _onKey(code, (key.Flags & 1) == 0, (uint)GetMessageTime());
            }
        }
        return DefSubclassProc(window, message, w, l);
    }

    private delegate nint SubclassProc(IntPtr window, uint message, nint w, nint l, nuint id, nuint data);

    [StructLayout(LayoutKind.Sequential)] private struct RawDevice { public ushort Page, Usage; public uint Flags; public IntPtr Window; }
    [StructLayout(LayoutKind.Sequential)] private struct RawHeader { public uint Type, Size; public IntPtr Device; public nint W; }
    [StructLayout(LayoutKind.Sequential)] private struct RawKey { public ushort MakeCode, Flags, Reserved, VirtualKey; public uint Message, Extra; }
    // Windows farenin de sığdığı 48 baytlık yapıyı bekler.
    [StructLayout(LayoutKind.Sequential, Size = 48)] private struct RawInput { public RawHeader Header; public RawKey Key; }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RawDevice[] devices, uint count, uint size);
    [DllImport("user32.dll")] private static extern uint GetRawInputData(nint input, uint command, out RawInput data, ref uint size, uint headerSize);
    [DllImport("user32.dll")] private static extern int GetMessageTime();
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyExW")] private static extern uint MapVirtualKeyEx(uint code, uint type, IntPtr layout);
    [DllImport("comctl32.dll")] private static extern bool SetWindowSubclass(IntPtr window, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] private static extern bool RemoveWindowSubclass(IntPtr window, SubclassProc proc, nuint id);
    [DllImport("comctl32.dll")] private static extern nint DefSubclassProc(IntPtr window, uint message, nint w, nint l);
}
