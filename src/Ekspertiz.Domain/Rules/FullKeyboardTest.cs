using Ekspertiz.Domain.Models;

namespace Ekspertiz.Domain.Rules;

public enum KeyMark { Waiting, Held, Working, Bouncing, Dead, Absent }

/// <summary>Klavyedeki tek bir fiziksel tuş. Code: tarama kodu; genişletilmiş tuşlarda 0xE000 eklenir.</summary>
public sealed record PhysicalKey(int Code, string Name, string Cap, string Group,
    double X, double Y, double Width = 1, double Height = 1, bool IsCharacter = false, bool IsOptional = false);

/// <summary>
/// Tam klavye testinin kuralları. Yalnızca hangi tuşun basılıp bırakıldığını bilir; basış sırası ve yazılan metin tutulmaz.
/// </summary>
public sealed class FullKeyboardTest
{
    public const int PauseCode = 0xE11D;
    public const int FullTestMinimumKeys = 50;

    /// <summary>İnsan eli aynı tuşu bu kadar kısa sürede bırakıp yeniden basamaz; tekrarlanırsa tuş çift basıyordur.</summary>
    private const long BounceMilliseconds = 32;
    private const int BouncesNeeded = 2;

    private sealed class State
    {
        public bool Held, Working, Dead, Absent;
        public long? ReleasedAt;
        public int Bounces;
    }

    private readonly Dictionary<int, State> _states = new();

    public static IReadOnlyList<PhysicalKey> Layout { get; } = BuildLayout();

    public bool HasNumberPad { get; set; } = true;

    public IReadOnlyList<PhysicalKey> Keys => HasNumberPad ? Layout : Layout.Where(k => k.Group != "Sayı takımı").ToList();

    public FullKeyboardTest() => Reset();

    public void Reset()
    {
        foreach (var key in Layout) _states[key.Code] = new State { Absent = key.IsOptional };
    }

    public KeyMark MarkOf(int code)
    {
        var s = _states[code];
        return s.Held ? KeyMark.Held
            : s.Bounces >= BouncesNeeded ? KeyMark.Bouncing
            : s.Working ? KeyMark.Working
            : s.Dead ? KeyMark.Dead
            : s.Absent ? KeyMark.Absent : KeyMark.Waiting;
    }

    /// <returns>Tuş haritada varsa true.</returns>
    public bool Press(int code, long milliseconds)
    {
        if (!_states.TryGetValue(code, out var s)) return false;
        if (s.Held) return true; // basılı tutulunca gelen tekrar sinyali
        if (s.ReleasedAt is { } released && milliseconds - released is >= 0 and <= BounceMilliseconds) s.Bounces++;
        s.Held = true;
        s.Dead = s.Absent = false;
        return true;
    }

    public bool Release(int code, long milliseconds)
    {
        if (!_states.TryGetValue(code, out var s)) return false;
        if (!s.Held) return true; // pencere açılmadan önce basılmış tuş
        s.Held = false;
        s.Working = true;
        s.ReleasedAt = milliseconds;
        return true;
    }

    /// <summary>Pencere öne geçince bırakma sinyali başka programa gider; basılı görünen tuşlar takılı sayılmaz.</summary>
    public void ForgetHeld()
    {
        foreach (var s in _states.Values) s.Held = false;
    }

    /// <summary>Kullanıcı haritadaki tuşa tıkladığında: bekliyor, çalışmıyor, klavyede yok.</summary>
    public void CycleManualMark(int code)
    {
        var s = _states[code];
        if (s.Held || s.Working) return;
        (s.Dead, s.Absent) = s.Dead ? (false, true) : s.Absent ? (false, false) : (true, false);
    }

    public IReadOnlyList<KeyboardKeyCheckResult> Results(Func<PhysicalKey, string>? name = null) =>
        Keys.Where(k => MarkOf(k.Code) != KeyMark.Absent).Select(k =>
        {
            var mark = MarkOf(k.Code);
            return new KeyboardKeyCheckResult(k.Group, name?.Invoke(k) ?? k.Name, k.Code,
                KeyDownVerified: mark is KeyMark.Held or KeyMark.Working or KeyMark.Bouncing,
                KeyUpVerified: mark is KeyMark.Working or KeyMark.Bouncing,
                WasRetriedAsSuspicious: false,
                WasSkippedByUser: mark == KeyMark.Waiting)
            { ReportedDead = mark == KeyMark.Dead, Bounces = mark == KeyMark.Bouncing };
        }).ToList();

    private static List<PhysicalKey> BuildLayout()
    {
        var keys = new List<PhysicalKey>();
        void Add(int code, string name, string cap, string group, double x, double y, double w = 1, double h = 1, bool optional = false) =>
            keys.Add(new(code, name, cap, group, x, y, w, h, IsOptional: optional));
        void Characters(int firstCode, string caps, string group, double x, double y)
        {
            foreach (var c in caps)
                keys.Add(new(firstCode++, c.ToString(), c.ToString(), group, x++, y, IsCharacter: true));
        }

        Add(0x01, "Esc", "Esc", "İşlev", 0, 0);
        for (int i = 1; i <= 12; i++)
            Add(i <= 10 ? 0x3A + i : 0x4C + i, "F" + i, "F" + i, "İşlev", i + 1 + (i - 1) / 4 * .5, 0);

        Characters(0x29, "\"", "Harf ve rakam", 0, 1.25);
        Characters(0x02, "1234567890*-", "Harf ve rakam", 1, 1.25);
        Add(0x0E, "Silme (Backspace)", "Backspace", "Kontrol", 13, 1.25, 2);

        Add(0x0F, "Tab", "Tab", "Kontrol", 0, 2.25, 1.5);
        Characters(0x10, "QWERTYUIOPĞÜ", "Harf ve rakam", 1.5, 2.25);
        Add(0x1C, "Enter", "Enter", "Kontrol", 13.75, 2.25, 1.25, 2);

        Add(0x3A, "Caps Lock", "Caps", "Kontrol", 0, 3.25, 1.75);
        Characters(0x1E, "ASDFGHJKLŞİ", "Harf ve rakam", 1.75, 3.25);
        Characters(0x2B, ",", "Harf ve rakam", 12.75, 3.25);

        Add(0x2A, "Sol Shift", "Shift", "Kontrol", 0, 4.25, 1.25);
        Characters(0x56, "<", "Harf ve rakam", 1.25, 4.25);
        Characters(0x2C, "ZXCVBNMÖÇ.", "Harf ve rakam", 2.25, 4.25);
        Add(0x36, "Sağ Shift", "Shift", "Kontrol", 12.25, 4.25, 2.75);

        Add(0x1D, "Sol Ctrl", "Ctrl", "Kontrol", 0, 5.25, 1.25);
        Add(0xE05B, "Sol Windows", "Win", "Kontrol", 1.25, 5.25, 1.25);
        Add(0x38, "Sol Alt", "Alt", "Kontrol", 2.5, 5.25, 1.25);
        Add(0x39, "Boşluk", "Boşluk", "Kontrol", 3.75, 5.25, 6.25);
        Add(0xE038, "Alt Gr", "Alt Gr", "Kontrol", 10, 5.25, 1.25);
        Add(0xE05C, "Sağ Windows", "Win", "Kontrol", 11.25, 5.25, 1.25, optional: true);
        Add(0xE05D, "Menü", "Menü", "Kontrol", 12.5, 5.25, 1.25, optional: true);
        Add(0xE01D, "Sağ Ctrl", "Ctrl", "Kontrol", 13.75, 5.25, 1.25);

        const double n = 15.25;
        Add(0xE037, "Print Screen", "PrtSc", "Gezinme", n, 0);
        Add(0x46, "Scroll Lock", "ScrLk", "Gezinme", n + 1, 0, optional: true);
        Add(PauseCode, "Pause", "Pause", "Gezinme", n + 2, 0, optional: true);
        Add(0xE052, "Insert", "Ins", "Gezinme", n, 1.25);
        Add(0xE047, "Home", "Home", "Gezinme", n + 1, 1.25);
        Add(0xE049, "Page Up", "PgUp", "Gezinme", n + 2, 1.25);
        Add(0xE053, "Delete", "Del", "Gezinme", n, 2.25);
        Add(0xE04F, "End", "End", "Gezinme", n + 1, 2.25);
        Add(0xE051, "Page Down", "PgDn", "Gezinme", n + 2, 2.25);
        Add(0xE048, "Yukarı ok", "↑", "Gezinme", n + 1, 4.25);
        Add(0xE04B, "Sol ok", "←", "Gezinme", n, 5.25);
        Add(0xE050, "Aşağı ok", "↓", "Gezinme", n + 1, 5.25);
        Add(0xE04D, "Sağ ok", "→", "Gezinme", n + 2, 5.25);

        const double p = 18.5;
        void Pad(int code, string cap, double x, double y, double w = 1, double h = 1) =>
            Add(code, "Sayı takımı " + cap, cap, "Sayı takımı", p + x, y, w, h);
        Pad(0x45, "Num", 0, 1.25); Pad(0xE035, "/", 1, 1.25); Pad(0x37, "*", 2, 1.25); Pad(0x4A, "-", 3, 1.25);
        Pad(0x47, "7", 0, 2.25); Pad(0x48, "8", 1, 2.25); Pad(0x49, "9", 2, 2.25); Pad(0x4E, "+", 3, 2.25, 1, 2);
        Pad(0x4B, "4", 0, 3.25); Pad(0x4C, "5", 1, 3.25); Pad(0x4D, "6", 2, 3.25);
        Pad(0x4F, "1", 0, 4.25); Pad(0x50, "2", 1, 4.25); Pad(0x51, "3", 2, 4.25); Pad(0xE01C, "Enter", 3, 4.25, 1, 2);
        Pad(0x52, "0", 0, 5.25, 2); Pad(0x53, ",", 2, 5.25);
        return keys;
    }
}
