using System.Runtime.InteropServices;
using Ekspertiz.Domain.Rules;

namespace Ekspertiz.Hardware.Windows;

/// <summary>Pilin anlık durumunu Windows'tan okur; yönetici izni gerekmez.</summary>
public static class BatteryStateReader
{
    private const uint UnknownRate = 0x80000000;

    /// <returns>Pil yoksa veya okunamazsa null.</returns>
    public static BatteryReading? Read(double seconds)
    {
        if (CallNtPowerInformation(5, IntPtr.Zero, 0, out var state, (uint)Marshal.SizeOf<State>()) != 0
            || state.BatteryPresent == 0 || state.MaxCapacity == 0) return null;
        // Güç işaretli sayıdır: boşalırken eksi gelir.
        double? power = state.Rate is UnknownRate or 0 ? null : Math.Abs((double)unchecked((int)state.Rate));
        return new(seconds, state.AcOnLine == 0, state.MaxCapacity, state.RemainingCapacity, power);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct State
    {
        public byte AcOnLine, BatteryPresent, Charging, Discharging, Spare1, Spare2, Spare3, Tag;
        public uint MaxCapacity, RemainingCapacity, Rate, EstimatedTime, DefaultAlert1, DefaultAlert2;
    }

    [DllImport("powrprof.dll")]
    private static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputSize, out State output, uint outputSize);
}
