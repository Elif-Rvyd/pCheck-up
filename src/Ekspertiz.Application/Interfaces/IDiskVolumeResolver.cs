namespace Ekspertiz.Application.Interfaces;

public interface IDiskVolumeResolver
{
    Task<string?> ResolvePhysicalDriveAsync(string directory, CancellationToken token);
}
