using Ekspertiz.Domain.Enums;

namespace Ekspertiz.Domain.Models;

/// <summary>
/// Ekran numarası veya model adı tek başına kalıcı kimlik olamaz.
/// EDID / Seri numarası varsa Kesin (Definite), yoksa Belirsiz (Ambiguous) üretilir.
/// </summary>
public sealed record PersistentHardwareIdentity
{
    public required string FingerprintKey { get; init; }
    public required string SignatureGroupKey { get; init; }
    public required IdentityConfidence Confidence { get; init; }
    public string? ManufacturerCode { get; init; }
    public string? ProductCode { get; init; }
    public string? SerialNumber { get; init; }
    public string? PhysicalPathOrBus { get; init; }
}

public sealed record DisplayDescriptor
{
    public required string WindowsDeviceName { get; init; }
    public required bool IsPrimary { get; init; }
    public required int BoundsX { get; init; }
    public required int BoundsY { get; init; }
    public required int WidthPx { get; init; }
    public required int HeightPx { get; init; }
    public required int RefreshRateHz { get; init; }
    public string? ConnectionType { get; init; }
}

public sealed class HardwareDevice
{
    public required string DeviceId { get; init; }
    public required HardwareCategory Category { get; init; }
    public required PersistentHardwareIdentity Identity { get; init; }
    public required string Manufacturer { get; set; }
    public required string Model { get; set; }
    public string? CapacityOrSpec { get; set; }
    public string? ConnectionInterface { get; set; }
    public required DataSourceKind DataSource { get; init; }
    public string? DataSourceDetail { get; init; }
    public string? MissingDataReason { get; set; }
    public string? DisambiguatorLabel { get; set; }
    public DeviceConnectionStatus ConnectionStatus { get; set; } = DeviceConnectionStatus.Connected;
    public DeviceTestStatus TestStatus { get; set; } = DeviceTestStatus.Untested;
    public DisplayDescriptor? DisplayInfo { get; set; }
    public Dictionary<string, string> Properties { get; init; } = new();

    /// <summary>
    /// Eski oturumdan eşleşme belirsiz olduğunda kullanıcı onayı bekleyen aday cihaz/bulgu kimliği.
    /// </summary>
    public string? PendingAmbiguousSourceDeviceId { get; set; }

    public string DisplayTitle
    {
        get
        {
            var baseName = string.IsNullOrWhiteSpace(Model) || Model == "Bilgi okunamadı"
                ? $"{GetCategoryTurkishName(Category)} (Model okunamadı)"
                : (!string.IsNullOrWhiteSpace(Manufacturer) &&
                   Manufacturer != "Bilgi okunamadı" &&
                   !Model.StartsWith(Manufacturer, StringComparison.OrdinalIgnoreCase)
                    ? $"{Manufacturer} {Model}"
                    : Model);

            return string.IsNullOrWhiteSpace(DisambiguatorLabel)
                ? baseName
                : $"{baseName} • {DisambiguatorLabel}";
        }
    }

    public static string GetCategoryTurkishName(HardwareCategory category) => category switch
    {
        HardwareCategory.Motherboard => "Anakart ve Sistem",
        HardwareCategory.Processor => "İşlemci (CPU)",
        HardwareCategory.Graphics => "Grafik Birimi (GPU)",
        HardwareCategory.Memory => "Bellek (RAM)",
        HardwareCategory.Storage => "Depolama",
        HardwareCategory.Display => "Ekran (Monitör)",
        HardwareCategory.PowerAndBattery => "Güç ve Batarya",
        HardwareCategory.Cooling => "Soğutma",
        HardwareCategory.Peripheral => "Çevre Birimi",
        _ => "Donanım"
    };
}
