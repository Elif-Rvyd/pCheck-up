using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Ekspertiz.Diagnostics.Graphics;

/// <summary>Ekran kartının sürücüsü yanıt vermeyi bıraktı. <see cref="Crashed"/> false ise kart yalnızca devreden çıkmıştır (ör. sürücü güncellemesi).</summary>
public sealed class GpuLostException(bool crashed, int code) : Exception($"Ekran kartı sürücüsü yanıt vermedi (0x{code:X8}).")
{
    public bool Crashed { get; } = crashed;
}

/// <summary>
/// Direct3D 11 hesap gölgelendiricileriyle seçilen ekran kartına yük verir. Tam sayı sonuçları işlemcide hesaplanan
/// değerlerle, ondalıklı sonuçlar ilk turla bit bit karşılaştırılır. Tek iş parçacığından kullanılmalıdır.
/// </summary>
public sealed unsafe class GpuLoad : IDisposable
{
    public const int SceneWidth = 640, SceneHeight = 360;
    private const int Side = 512, Pixels = Side * Side, Seeds = 4, IntegerRounds = 256;
    private const int BlockBytes = 64 * 1024 * 1024, BlockElements = BlockBytes / 16;
    private const int FlopsPerIteration = 48;
    private const double TargetDispatchSeconds = 0.018;

    private const string Source = """
        cbuffer Settings : register(b0) { uint Seed; uint Iterations; float Time; uint Unused; };
        RWStructuredBuffer<uint2> Result : register(u0);
        RWStructuredBuffer<uint4> Block : register(u1);
        RWStructuredBuffer<uint> Errors : register(u2);
        RWStructuredBuffer<uint> Picture : register(u3);

        uint Mix(uint h) { h = h * 1664525u + 1013904223u; return h ^ (h >> 15); }

        [numthreads(8, 8, 1)]
        void Load(uint3 id : SV_DispatchThreadID)
        {
            uint index = id.y * 512 + id.x, h = index + Seed * 7919u;
            [loop] for (uint i = 0; i < 256; i++) h = Mix(h);
            float4 x = 0.1 + 0.8 * frac((index + Seed + float4(1, 2, 3, 4)) * 0.6180339);
            const float4 r = float4(3.91, 3.93, 3.95, 3.97);
            [loop] for (uint k = 0; k < Iterations; k++)
            {
                float4 t = r * x; x = mad(-t, x, t);
                t = r * x; x = mad(-t, x, t);
                t = r * x; x = mad(-t, x, t);
                t = r * x; x = mad(-t, x, t);
            }
            uint4 bits = asuint(x);
            Result[index] = uint2(h, bits.x ^ bits.y * 3 ^ bits.z * 5 ^ bits.w * 7);
        }

        uint4 Pattern(uint i) { uint h = Mix(i ^ Seed * 2654435761u); return uint4(h, ~h, h ^ 0xAAAAAAAAu, h ^ 0x55555555u); }

        [numthreads(256, 1, 1)]
        void Fill(uint3 id : SV_DispatchThreadID) { Block[id.x] = Pattern(id.x); }

        [numthreads(256, 1, 1)]
        void Check(uint3 id : SV_DispatchThreadID) { if (any(Block[id.x] != Pattern(id.x))) InterlockedAdd(Errors[0], 1); }

        float2x2 Turn(float a) { float s = sin(a), c = cos(a); return float2x2(c, -s, s, c); }
        float Shape(float3 p)
        {
            p.xz = mul(Turn(Time * 0.5), p.xz); p.yz = mul(Turn(Time * 0.31), p.yz);
            float d = 9;
            for (int i = 0; i < 3; i++)
            {
                float2 q = float2(length(p.xz) - 1.25, p.y);
                d = min(d, length(q) - 0.27);
                p = p.yzx;
            }
            return d;
        }

        [numthreads(8, 8, 1)]
        void Scene(uint3 id : SV_DispatchThreadID)
        {
            if (id.y >= 360) return;
            float2 uv = (float2(id.xy) * 2 + 1 - float2(640, 360)) / 360;
            float3 from = float3(0, 0, -4.2), dir = normalize(float3(uv.x, -uv.y, 2.1));
            float far = 0, d = 0;
            for (int i = 0; i < 160; i++) { d = Shape(from + dir * far); if (d < 0.002 || far > 8) break; far += d; }
            float3 color = lerp(float3(0.98, 0.97, 0.94), float3(0.95, 0.93, 0.89), saturate(uv.y * 0.5 + 0.5));
            if (far < 8)
            {
                float3 p = from + dir * far; float2 e = float2(0.003, 0);
                float3 n = normalize(float3(Shape(p + e.xyy) - Shape(p - e.xyy), Shape(p + e.yxy) - Shape(p - e.yxy), Shape(p + e.yyx) - Shape(p - e.yyx)));
                float3 light = normalize(float3(0.6, 0.8, -0.7));
                float shine = pow(saturate(dot(reflect(dir, n), light)), 32);
                color = float3(0.86, 0.60, 0.57) * (0.38 + 0.68 * saturate(dot(n, light))) + shine * 0.35;
            }
            uint3 c = uint3(saturate(color) * 255 + 0.5);
            Picture[id.y * 640 + id.x] = 0xFF000000u | c.r << 16 | c.g << 8 | c.b;
        }
        """;

    private readonly List<IntPtr> _owned = new();
    private readonly List<IntPtr> _blockViews = new();
    private readonly IntPtr[] _readback = new IntPtr[2];
    private readonly uint[][] _expected = new uint[Seeds][];
    private readonly uint[]?[] _firstFloats = new uint[]?[Seeds];
    private IntPtr _device, _context, _settings, _result, _resultView, _errors, _errorsView, _errorsRead, _picture, _pictureView, _pictureRead;
    private IntPtr _load, _fill, _check, _scene;
    private uint _iterations = 64, _round;

    public string Name { get; private init; } = "";
    public bool IsIntegrated { get; private set; }
    public long MemoryTestedBytes => (long)_blockViews.Count * BlockBytes;

    private readonly record struct Settings(uint Seed, uint Iterations, float Time, uint Unused);

    /// <summary>Adı verilen kartı açar. Ad tam eşleşmezse başka karta geçilmez.</summary>
    /// <returns>Kart bulunamazsa veya Direct3D 11 desteklemiyorsa null.</returns>
    public static GpuLoad? Open(string name, int memoryBlocks = int.MaxValue)
    {
        var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(id, out var factory) < 0) return null;
        IntPtr chosen = 0;
        string chosenName = "";
        ulong dedicated = 0;
        try
        {
            byte* info = stackalloc byte[312];
            for (uint i = 0; ; i++)
            {
                IntPtr adapter;
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Method(factory, 12))(factory, i, &adapter) < 0) break;
                bool ok = ((delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)Method(adapter, 10))(adapter, info) >= 0;
                var found = ok ? new string((char*)info) : "";
                if (ok && found.Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    chosen = adapter; chosenName = found; dedicated = *(ulong*)(info + 272);
                    break;
                }
                Marshal.Release(adapter);
            }
            if (chosen == 0) return null;

            uint level = 0xb000;
            if (D3D11CreateDevice(chosen, 0, 0, 0, &level, 1, 7, out var device, out _, out var context) < 0) return null;
            var gpu = new GpuLoad { Name = chosenName, _device = device, _context = context };
            try { gpu.Prepare(dedicated, memoryBlocks); return gpu; }
            catch { gpu.Dispose(); throw; }
        }
        finally
        {
            if (chosen != 0) Marshal.Release(chosen);
            Marshal.Release(factory);
        }
    }

    private void Prepare(ulong dedicated, int memoryBlocks)
    {
        int* options = stackalloc int[8];
        IsIntegrated = ((delegate* unmanaged[Stdcall]<IntPtr, int, void*, uint, int>)Method(_device, 33))(_device, 14, options, 32) >= 0
            ? options[7] != 0 : dedicated < 512UL << 20;

        _load = Shader("Load"); _fill = Shader("Fill"); _check = Shader("Check"); _scene = Shader("Scene");
        _settings = Buffer(16, 0, 4, 0, 0, 0);
        (_result, _resultView) = Storage(Pixels * 8, 8);
        (_errors, _errorsView) = Storage(16, 4);
        (_picture, _pictureView) = Storage(SceneWidth * SceneHeight * 4, 4);
        for (int i = 0; i < _readback.Length; i++) _readback[i] = Buffer(Pixels * 8, 3, 0, 0x20000, 0, 0);
        _errorsRead = Buffer(16, 3, 0, 0x20000, 0, 0);
        _pictureRead = Buffer(SceneWidth * SceneHeight * 4, 3, 0, 0x20000, 0, 0);

        // Paylaşımlı bellekte 256 MB, kartın kendi belleğinde yarısı (en çok 2 GB). Yer kalmazsa alınabilen kadarı denenir.
        long target = IsIntegrated ? 256L << 20 : (long)Math.Min(dedicated / 2, 2UL << 30);
        for (int i = 0, count = (int)Math.Min(memoryBlocks, target / BlockBytes); i < count; i++)
        {
            try { _blockViews.Add(Storage(BlockBytes, 16).View); }
            catch (COMException) { break; }
        }

        Calibrate();
        Parallel.For(0, Seeds, seed =>
        {
            var values = new uint[Pixels];
            for (int i = 0; i < Pixels; i++)
            {
                uint h = (uint)i + (uint)seed * 7919u;
                for (int k = 0; k < IntegerRounds; k++) { h = unchecked(h * 1664525u + 1013904223u); h ^= h >> 15; }
                values[i] = h;
            }
            _expected[seed] = values;
        });
    }

    /// <summary>Tek iş, Windows'un kartı takılmış sayacağı süreden çok kısa kalır; masaüstü de akıcı kalır.</summary>
    private void Calibrate()
    {
        var clock = new Stopwatch();
        for (int i = 0; i < 24; i++)
        {
            clock.Restart();
            Submit(0, 0);
            Read(_readback[0], _ => { });
            double seconds = clock.Elapsed.TotalSeconds;
            if (seconds >= TargetDispatchSeconds * 0.8 || _iterations >= 400_000) break;
            _iterations = (uint)(_iterations * Math.Clamp(TargetDispatchSeconds / seconds, 1.15, 4));
        }
    }

    /// <summary>Verilen süre boyunca kartı doldurur.</summary>
    /// <returns>Saniyedeki milyar ondalıklı işlem ve yanlış çıkan nokta sayısı.</returns>
    public (double Gflops, long WrongPixels) Work(double seconds)
    {
        // İki iş üst üste kuyruğa girer; sonuç okunurken kart boş kalmaz.
        var seeds = new uint[2];
        long wrong = 0;
        int done = 0;
        var clock = Stopwatch.StartNew();
        for (int slot = 0; slot < 2; slot++) { seeds[slot] = _round++ % Seeds; Submit(seeds[slot], slot); }
        int turn = 0;
        while (true)
        {
            Verify(_readback[turn], seeds[turn], ref wrong);
            done++;
            if (clock.Elapsed.TotalSeconds >= seconds) break;
            seeds[turn] = _round++ % Seeds;
            Submit(seeds[turn], turn);
            turn ^= 1;
        }
        turn ^= 1;
        Verify(_readback[turn], seeds[turn], ref wrong);
        done++;
        return ((double)done * Pixels * _iterations * FlopsPerIteration / 1e9 / clock.Elapsed.TotalSeconds, wrong);
    }

    private void Submit(uint seed, int slot)
    {
        Set(seed, _iterations, 0);
        Run(_load, 0, _resultView, Side / 8, Side / 8);
        Copy(_readback[slot], _result);
        Flush();
    }

    private void Verify(IntPtr buffer, uint seed, ref long wrong)
    {
        long bad = 0;
        var expected = _expected[seed];
        Read(buffer, data =>
        {
            var values = (uint*)data;
            if (_firstFloats[seed] is not { } first)
            {
                first = new uint[Pixels];
                for (int i = 0; i < Pixels; i++) first[i] = values[i * 2 + 1];
                _firstFloats[seed] = first;
            }
            for (int i = 0; i < Pixels; i++)
                if (values[i * 2] != expected[i] || values[i * 2 + 1] != first[i]) bad++;
        });
        wrong += bad;
    }

    public void FillMemory(uint seed)
    {
        Set(seed, 0, 0);
        foreach (var view in _blockViews) Run(_fill, 1, view, BlockElements / 256, 1);
        Flush();
    }

    /// <summary><see cref="FillMemory"/> ile yazılan deseni geri okur.</summary>
    /// <returns>Farklı çıkan 16 baytlık parça sayısı.</returns>
    public long CheckMemory(uint seed)
    {
        long wrong = 0;
        Set(seed, 0, 0);
        uint* zero = stackalloc uint[4];
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, void>)Method(_context, 51))(_context, _errorsView, zero);
        foreach (var view in _blockViews)
        {
            Bind(2, _errorsView);
            Run(_check, 1, view, BlockElements / 256, 1);
        }
        Copy(_errorsRead, _errors);
        Read(_errorsRead, data => wrong = *(uint*)data);
        return wrong;
    }

    /// <summary>Dönen üç boyutlu şekli çizer ve BGRA olarak verir.</summary>
    public byte[] DrawScene(double time)
    {
        var picture = new byte[SceneWidth * SceneHeight * 4];
        Set(0, 0, (float)time);
        Run(_scene, 3, _pictureView, SceneWidth / 8, SceneHeight / 8);
        Copy(_pictureRead, _picture);
        Read(_pictureRead, data => Marshal.Copy(data, picture, 0, picture.Length));
        return picture;
    }

    private IntPtr Shader(string entry)
    {
        var source = Encoding.ASCII.GetBytes(Source);
        int result = D3DCompile(source, (nuint)source.Length, null, 0, 0, entry, "cs_5_0", 1 << 15, 0, out var code, out var log);
        if (log != 0) Marshal.Release(log);
        Marshal.ThrowExceptionForHR(result);
        try
        {
            var data = ((delegate* unmanaged[Stdcall]<IntPtr, void*>)Method(code, 3))(code);
            var size = ((delegate* unmanaged[Stdcall]<IntPtr, nuint>)Method(code, 4))(code);
            IntPtr shader;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, void*, nuint, IntPtr, IntPtr*, int>)Method(_device, 18))(_device, data, size, 0, &shader));
            return Own(shader);
        }
        finally { Marshal.Release(code); }
    }

    private (IntPtr Buffer, IntPtr View) Storage(int bytes, int stride)
    {
        var buffer = Buffer(bytes, 0, 0x80, 0, 0x40, stride);
        IntPtr view;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, void*, IntPtr*, int>)Method(_device, 8))(_device, buffer, null, &view));
        return (buffer, Own(view));
    }

    private IntPtr Buffer(int bytes, int usage, int bind, int cpu, int misc, int stride)
    {
        int* description = stackalloc int[] { bytes, usage, bind, cpu, misc, stride };
        IntPtr buffer;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int*, void*, IntPtr*, int>)Method(_device, 3))(_device, description, null, &buffer));
        return Own(buffer);
    }

    private void Set(uint seed, uint iterations, float time)
    {
        var values = new Settings(seed, iterations, time, 0);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void*, void*, uint, uint, void>)Method(_context, 48))(_context, _settings, 0, null, &values, 0, 0);
        var settings = _settings;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Method(_context, 71))(_context, 0, 1, &settings);
    }

    private void Bind(uint slot, IntPtr view) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, uint*, void>)Method(_context, 68))(_context, slot, 1, &view, null);

    private void Run(IntPtr shader, uint slot, IntPtr view, int x, int y)
    {
        Bind(slot, view);
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, void>)Method(_context, 69))(_context, shader, 0, 0);
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, void>)Method(_context, 41))(_context, (uint)x, (uint)y, 1);
    }

    private void Copy(IntPtr to, IntPtr from) => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Method(_context, 47))(_context, to, from);

    private void Flush() => ((delegate* unmanaged[Stdcall]<IntPtr, void>)Method(_context, 111))(_context);

    private void Read(IntPtr buffer, Action<IntPtr> use)
    {
        IntPtr* mapped = stackalloc IntPtr[2];
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, IntPtr*, int>)Method(_context, 14))(_context, buffer, 0, 1, 0, mapped));
        try { use(mapped[0]); }
        finally { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Method(_context, 15))(_context, buffer, 0); }
        // Sürücü çöktüğünde bazı kartlar okumayı başarılı gösterip boş veri verir; bu hesap hatası sanılmamalıdır.
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Method(_device, 39))(_device));
    }

    private void Check(int result)
    {
        if (result >= 0) return;
        int reason = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Method(_device, 39))(_device);
        if (reason < 0)
            throw new GpuLostException((uint)reason is 0x887A0006 or 0x887A0007 or 0x887A0020, reason);
        Marshal.ThrowExceptionForHR(result);
    }

    private IntPtr Own(IntPtr item) { _owned.Add(item); return item; }

    private static IntPtr Method(IntPtr item, int index) => (*(IntPtr**)item)[index];

    public void Dispose()
    {
        for (int i = _owned.Count - 1; i >= 0; i--) Marshal.Release(_owned[i]);
        _owned.Clear();
        if (_context != 0) Marshal.Release(_context);
        if (_device != 0) Marshal.Release(_device);
        _context = _device = 0;
    }

    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(in Guid id, out IntPtr factory);
    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr software, uint flags, uint* levels, uint count, uint sdk, out IntPtr device, out uint level, out IntPtr context);
    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)] private static extern int D3DCompile(byte[] source, nuint size, string? name, IntPtr defines, IntPtr include, string entry, string target, uint flags, uint flags2, out IntPtr code, out IntPtr log);
}
