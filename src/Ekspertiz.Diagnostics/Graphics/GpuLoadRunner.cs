using System.Diagnostics;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;

namespace Ekspertiz.Diagnostics.Graphics;

public sealed record GpuLoadProgress(double Seconds, double? Celsius, double Gflops, long Errors, byte[]? Picture);

/// <summary>Ekran kartını yük altında tutar ve sıcaklığı izler. Sıcaklık okunamazsa yük başlamaz, sınır aşılırsa kesilir.</summary>
public static class GpuLoadRunner
{
    private const double MemoryCheckEverySeconds = 10;

    public static async Task<GpuLoadTest> RunAsync(string adapterName, int seconds, LoadSafetyPolicy policy,
        Func<CancellationToken, Task<SynchronizedTelemetrySample>> readTelemetry, IProgress<GpuLoadProgress>? progress, CancellationToken cancel)
    {
        var test = new GpuLoadTest();
        // İlk okuma sürücüleri yüklediği için yavaştır.
        var first = await readTelemetry(cancel).WaitAsync(TimeSpan.FromSeconds(30), cancel).ConfigureAwait(false);
        test.AddTelemetry(first);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        double celsius = GpuLoadTest.TemperatureOf(first) ?? double.NaN;
        var gate = new object();

        var load = Task.Factory.StartNew(() =>
        {
            try
            {
                using var gpu = GpuLoad.Open(adapterName) ?? throw new NotSupportedException("Bu ekran kartı test için gereken Direct3D 11 desteğini vermiyor.");
                ready.SetResult(gpu.IsIntegrated);
                if (!allowed.Task.GetAwaiter().GetResult()) return;
                Drive(gpu);
            }
            catch (GpuLostException ex) when (ex.Crashed)
            {
                lock (gate) test.DriverCrashed = true;
                ready.TrySetResult(false);
            }
            catch (Exception ex)
            {
                if (!ready.TrySetException(ex)) throw;
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        void Drive(GpuLoad gpu)
        {
            var clock = Stopwatch.StartNew();
            uint pattern = 1;
            double nextCheck = MemoryCheckEverySeconds;
            lock (gate) test.MemoryTestedBytes = gpu.MemoryTestedBytes;
            gpu.FillMemory(pattern);
            while (!stop.IsCancellationRequested)
            {
                double now = clock.Elapsed.TotalSeconds;
                bool last = now >= seconds;
                if (last || now >= nextCheck)
                {
                    long wrong = gpu.CheckMemory(pattern);
                    gpu.FillMemory(++pattern);
                    lock (gate) test.AddMemoryErrors(wrong);
                    nextCheck = now + MemoryCheckEverySeconds;
                    if (last) return;
                }
                var (gflops, errors) = gpu.Work(0.06);
                lock (gate) test.AddWork(clock.Elapsed.TotalSeconds, gflops, errors);
                progress?.Report(new(clock.Elapsed.TotalSeconds, double.IsNaN(Volatile.Read(ref celsius)) ? null : celsius, gflops,
                    test.WrongResults + test.MemoryErrors, gpu.DrawScene(clock.Elapsed.TotalSeconds)));
            }
            // Erken bitişte de bellek en az bir kez denetlenmiş olsun.
            long remaining = gpu.CheckMemory(pattern);
            lock (gate) test.AddMemoryErrors(remaining);
        }

        bool started = false;
        try
        {
            bool integrated = await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), cancel).ConfigureAwait(false);
            if (test.DriverCrashed) return test;
            var limit = Limit(first, policy);
            // Ayrı ekran kartını işlemci sıcaklığı göstermez.
            double? reading = integrated ? GpuLoadTest.TemperatureOf(first) : first.GpuTemperatureCelsius;
            var verdict = LoadSafetyGuardRule.EvaluatePreFlightForThermalLoad(true, false, reading is > 0 and < 120, reading, limit);
            if (!verdict.IsAllowedToStart)
            {
                test.Stop = verdict.BlockReason;
                test.StopMessage = verdict.BlockReason == SafetyStopReason.MissingRequiredThermalMonitoring
                    ? "Ekran kartının sıcaklığı okunamadığı için ağır test başlatılmadı."
                    : verdict.MessageTurkish;
                return test;
            }

            started = true;
            allowed.SetResult(true);
            var clock = Stopwatch.StartNew();
            while (!load.IsCompleted)
            {
                if (await Task.WhenAny(load, Task.Delay(700, cancel)).ConfigureAwait(false) == load) break;
                cancel.ThrowIfCancellationRequested();
                var sample = await readTelemetry(cancel).WaitAsync(TimeSpan.FromSeconds(6), cancel).ConfigureAwait(false);
                double? now = integrated ? GpuLoadTest.TemperatureOf(sample) : sample.GpuTemperatureCelsius;
                lock (gate) test.AddTelemetry(sample);
                Volatile.Write(ref celsius, now ?? double.NaN);
                var guard = LoadSafetyGuardRule.EvaluateLiveTelemetryTick(sample,
                    now is > 0 and < 120 ? 0 : policy.MaxConsecutiveMissingSensorPolls, false, false, policy);
                if (guard.MustStopImmediately)
                {
                    (test.Stop, test.StopMessage) = (guard.StopReason, guard.StopMessageTurkish);
                    break;
                }
                if (sample.GpuTemperatureCelsius is null && LoadSafetyGuardRule.IsApproximateSensorFrozen(test.Telemetry, clock.Elapsed))
                {
                    test.Stop = SafetyStopReason.SensorStreamLostDuringLoad;
                    test.StopMessage = "Sıcaklık değeri yük altında hiç değişmedi. Sensör ekran kartını izlemediği için test durdu.";
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { test.Stop = SafetyStopReason.UserCancelled; }
        catch (TimeoutException) when (started)
        {
            test.Stop = SafetyStopReason.SensorStreamLostDuringLoad;
            test.StopMessage = "Sıcaklık zamanında okunamadığı için test durdu.";
        }
        finally
        {
            stop.Cancel();
            allowed.TrySetResult(false);
            await load.ConfigureAwait(false);
        }
        return test;
    }

    private static double Limit(SynchronizedTelemetrySample sample, LoadSafetyPolicy policy) =>
        sample.GpuTemperatureCelsius is null ? LoadSafetyGuardRule.CpuLimitFor(sample, policy) : policy.MaxSafeGpuTemperatureCelsius;
}
