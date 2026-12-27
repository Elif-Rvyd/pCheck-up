using Ekspertiz.Application.Interfaces;
using Ekspertiz.Application.Services;
using Ekspertiz.Diagnostics.Display;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Infrastructure.Persistence;
using Xunit;

namespace Ekspertiz.Tests;

public sealed class PortableUseTests
{
    private static HardwareDevice Processor => new()
    {
        DeviceId = "CPU", Category = HardwareCategory.Processor, Manufacturer = "Marka", Model = "İşlemci", DataSource = DataSourceKind.WmiCim,
        Identity = new PersistentHardwareIdentity { FingerprintKey = "CPU", SignatureGroupKey = "CPU", Confidence = IdentityConfidence.Definite }
    };

    [Fact]
    public async Task OpeningOnAnotherComputerKeepsBothRecords()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ekspertiz-" + Guid.NewGuid().ToString("N"));
        try
        {
            async Task<InspectionCoordinator> Open(string fingerprint, string? warning = null)
            {
                var c = new InspectionCoordinator(new Probe(fingerprint, warning), new JsonFileSessionRepository(dir), new DisplayColorTestEngine());
                await c.StartOrResumeStartupScanAsync(forceNewSession: false);
                return c;
            }
            var first = (await Open("PC-1")).CurrentSession!;
            var onSecond = await Open("PC-2");
            Assert.NotEqual(first.SessionId, onSecond.CurrentSession!.SessionId);
            var listed = await new JsonFileSessionRepository(dir).ListRecentSessionsAsync();
            Assert.Equal(["PC-1", "PC-2"], listed.Select(s => s.ComputerFingerprint).Order());

            Assert.Equal(first.SessionId, (await Open("PC-1")).CurrentSession!.SessionId);
            // Kimlik eksik okununca kayıt bölünmez ve kimliği bozulmaz.
            var partial = (await Open("PC-YEDEK", "Okuma kısıtı")).CurrentSession!;
            Assert.Equal((first.SessionId, "PC-1"), (partial.SessionId, partial.ComputerFingerprint));
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class Probe(string fingerprint, string? warning) : IHardwareInventoryProbe
    {
        public async IAsyncEnumerable<HardwareBatchUpdate> ScanInventoryStreamAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new HardwareBatchUpdate(new ComputerSystemHeader(fingerprint, "Marka", fingerprint, warning), Processor, null);
        }
        public Task<IReadOnlyList<DisplayDescriptor>> GetActiveDisplaysAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DisplayDescriptor>>([]);
        public Task<SystemDeviceHealthSnapshot> ProbeSystemDeviceAndErrorHistoryAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<DiskReadOnlyHealthRecord>> ProbeReadOnlyDiskHealthAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<BatteryHealthSnapshot> ProbeBatteryCapacityRatioAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SynchronizedTelemetrySample> ProbeSynchronizedTelemetryAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> DiscoverAudioAndCameraEndpointsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PortCheckEntry>> DiscoverPortsAndConnectionsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
