namespace Ekspertiz.Domain.Rules;

/// <summary>Taramada bu bilgisayarda bulunmadığı görülen parçalar. Olmayan parça "ölçülmedi" diye gösterilmez.</summary>
public static class MissingPart
{
    public const string Battery = "Pil", Camera = "Kamera", Microphone = "Mikrofon", Speaker = "Hoparlör",
        Ethernet = "Ethernet girişi", CardReader = "Kart okuyucu", Bluetooth = "Bluetooth",
        Fingerprint = "Parmak izi ve yüz okuyucu", Hinge = "Ekran menteşesi";

    public const string NotHere = "Bu bilgisayarda yok";

    /// <summary>Anakart sayfasında bağlantılarla birlikte gösterilenler.</summary>
    public static readonly string[] Ports = [Ethernet, CardReader, Bluetooth];

    /// <summary>Bazı kart okuyucular boşken kendini kapatır; bu yüzden kesin "yok" denmez.</summary>
    public static string Describe(string part) => part == CardReader ? "Windows görmüyor" : NotHere;
}
