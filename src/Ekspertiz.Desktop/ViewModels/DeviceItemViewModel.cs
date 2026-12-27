using CommunityToolkit.Mvvm.ComponentModel;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Desktop.ViewModels;

public sealed partial class DeviceItemViewModel : ObservableObject
{
    public HardwareDevice Model { get; private set; }

    public string DeviceId => Model.DeviceId;
    public HardwareCategory Category => Model.Category;
    public string CategoryName => HardwareDevice.GetCategoryTurkishName(Model.Category);
    public string Glyph => ShortName switch
    {
        "Wi-Fi" => "\uE701",
        "Fare" => "\uE962",
        "Ses" => "\uE767",
        _ => GetCategoryGlyph(Model.Category)
    };

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _manufacturerText = string.Empty;

    [ObservableProperty]
    private string _specSummary = string.Empty;

    [ObservableProperty]
    private string _statusBadgeText = string.Empty;

    [ObservableProperty]
    private string _dataSourceText = string.Empty;

    [ObservableProperty]
    private string? _missingReasonText;

    [ObservableProperty]
    private bool _hasMissingReason;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private bool _isDisplayDevice;

    [ObservableProperty]
    private bool _hasAmbiguousPendingMatch;

    [ObservableProperty]
    private DeviceTestStatus _testStatus;

    public DeviceItemViewModel(HardwareDevice model)
    {
        Model = model;
        RefreshFromModel(model);
    }

    public void RefreshFromModel(HardwareDevice model)
    {
        Model = model;
        Title = model.DisplayTitle;
        ManufacturerText = string.IsNullOrWhiteSpace(model.Manufacturer) ? "Bilgi okunamadı" : model.Manufacturer;
        SpecSummary = !string.IsNullOrWhiteSpace(model.CapacityOrSpec)
            ? model.CapacityOrSpec!
            : (model.ConnectionInterface ?? "Standart bağlantı");

        IsConnected = model.ConnectionStatus == DeviceConnectionStatus.Connected;
        IsDisplayDevice = model.Category == HardwareCategory.Display;
        TestStatus = model.TestStatus;
        HasAmbiguousPendingMatch = model.TestStatus == DeviceTestStatus.AmbiguousPendingConfirmation &&
                                   !string.IsNullOrWhiteSpace(model.PendingAmbiguousSourceDeviceId);

        DataSourceText = model.DataSource switch
        {
            DataSourceKind.WindowsSystemApi => $"Otomatik (Windows API: {model.DataSourceDetail ?? "Win32"})",
            DataSourceKind.WmiCim => $"Otomatik (WMI/CIM: {model.DataSourceDetail ?? "CIMV2"})",
            DataSourceKind.UserObservation => "Kullanıcı Gözlemi",
            _ => "Yerel Kaynak"
        };

        MissingReasonText = model.MissingDataReason;
        HasMissingReason = !string.IsNullOrWhiteSpace(model.MissingDataReason);
        StatusBadgeText = BuildBadgeText(model);
        OnPropertyChanged(nameof(ShortName));
        OnPropertyChanged(nameof(CardTitle));
    }

    public string ShortName => GetShortName(this);
    private static string GetShortName(DeviceItemViewModel device)
    {
        string info = $"{device.SpecSummary} {device.Title}".ToLowerInvariant();
        return device.Category switch
        {
            HardwareCategory.Motherboard => "Anakart",
            HardwareCategory.Processor => "İşlemci",
            HardwareCategory.Graphics => "Grafik",
            HardwareCategory.Memory => "Bellek",
            HardwareCategory.PowerAndBattery => "Pil",
            HardwareCategory.Display => "Ekran",
            HardwareCategory.Peripheral when device.Model.CapacityOrSpec == "Wi-Fi" => "Wi-Fi",
            HardwareCategory.Peripheral when info.Contains("klavye") || info.Contains("keyboard") => "Klavye",
            HardwareCategory.Peripheral when info.Contains("fare") || info.Contains("mouse") ||
                info.Contains("işaretleme") || info.Contains("touchpad") => "Fare",
            HardwareCategory.Peripheral when info.Contains("ses") || info.Contains("audio") ||
                info.Contains("sound") || info.Contains("kamera") => "Ses",
            HardwareCategory.Peripheral => "Bağlantı",
            _ => device.CategoryName
        };
    }

    public string CardTitle
    {
        get
        {
            var model = Model.Model.Replace("(R)", "").Replace("(TM)", "")
                .Replace("11th Gen ", "").Replace("Intel Corporation ", "")
                .Replace(" • Birincil Ekran", "").Split(" @ ")[0];
            return Category switch
            {
                HardwareCategory.Cooling => "Fan ve sıcaklık",
                HardwareCategory.Peripheral when ShortName == "Klavye" && model.Contains("PS/2") => "PS/2 klavye",
                HardwareCategory.Peripheral when ShortName == "Ses" && model.Contains("Smart Sound") => "Intel Smart Sound",
                _ => model
            };
        }
    }

    private static string BuildBadgeText(HardwareDevice device)
    {
        if (device.ConnectionStatus == DeviceConnectionStatus.Disconnected)
        {
            return "Bağlantı Kesildi";
        }

        return device.TestStatus switch
        {
            DeviceTestStatus.Untested => "Test bekliyor",
            DeviceTestStatus.TestedPass => "Geçti",
            DeviceTestStatus.TestedWithObservations => "İnceleme gerekli",
            DeviceTestStatus.Interrupted => "Yarıda kesildi",
            DeviceTestStatus.AmbiguousPendingConfirmation => "Eşleşmeyi doğrulayın",
            _ => "Hazır"
        };
    }

    public static string GetCategoryGlyph(HardwareCategory category) => category switch
    {
        HardwareCategory.Display => "\uE7F4",
        HardwareCategory.Processor => "\uE950",
        HardwareCategory.Graphics => "\uE7F8",
        HardwareCategory.Memory => "\uE964",
        HardwareCategory.Storage => "\uEDA2",
        HardwareCategory.Motherboard => "\uE977",
        HardwareCategory.PowerAndBattery => "\uE83F",
        HardwareCategory.Cooling => "\uE9CA",
        HardwareCategory.Peripheral => "\uE765",
        _ => "\uE950"
    };
}

public sealed record PropertyRowViewModel(string Key, string Value, string SourceKindText);

public sealed record FindingItemViewModel(
    string FindingId,
    string CoordinateText,
    string ColorsText,
    double NormalizedX,
    double NormalizedY,
    string SourceLabel);

public sealed record AttemptSummaryViewModel(
    string AttemptId,
    string RoleBadgeText,
    string TestHeader,
    string TimeText,
    string ExecutionStateText,
    string OutcomeText,
    string ConditionsText,
    string? WarningOrMissingText,
    bool HasWarningOrMissing,
    IReadOnlyList<FindingItemViewModel> Findings);

public sealed record ControlBreakdownItemViewModel(
    string TestCode,
    string Title,
    string StatusText,
    string WeightText,
    string ExplanationText);

public sealed record UserAttachmentItemViewModel(
    string AttachmentId,
    string TimeText,
    string NoteText,
    string PhotoPathText,
    bool HasPhoto,
    string PrivacyBadgeText);

public sealed record ExportedReportItemViewModel(
    string ReportHeaderText,
    string ScoreAndCoverageText,
    string FilePathText);
