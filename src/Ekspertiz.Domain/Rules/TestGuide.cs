namespace Ekspertiz.Domain.Rules;

/// <summary>Bir testin neye baktığı ve nasıl ölçtüğü; tüm ekranlar aynı metni kullanır.</summary>
public sealed record TestGuideEntry(string Code, string Name, string What, string How);

public static class TestGuide
{
    private static readonly Dictionary<string, TestGuideEntry> Entries = new TestGuideEntry[]
    {
        new("A1", "Anakart ve sistem", "Hatalı aygıt ve ciddi sistem hatası var mı?",
            "Aygıt Yöneticisi'ndeki hatalı aygıtlar sayılır, Windows olay günlüğündeki donanım ve ani kapanma kayıtları okunur. Anakarta yük bindirilmez."),
        new("D1", "Disk sağlığı ve boş alan", "Disk arıza uyarısı veriyor mu, ne kadar yer kaldı?",
            "Diskin kendi sağlık bildirimi ve bölümlerin boş alanı okunur. Diske yazılmaz."),
        new("B1", "Pil sağlığı", "Pil ilk günkü kapasitesinin ne kadarını tutuyor?",
            "Pilin bildirdiği tam dolum kapasitesi, fabrika kapasitesine bölünür."),
        new("B2", "Pil süresi", "Dolu pil kaç saat dayanıyor, şarj aniden düşüyor mu?",
            "Şarj aleti çıkarılır, 5 ile 30 dakika arasında harcanan enerji ölçülür. Dolu pilin süresi buna göre hesaplanır; pil sonuna kadar boşaltılmaz."),
        new("İ1", "İşlemci doğruluğu", "İşlemci hesap hatası yapıyor mu?",
            "Aynı hesap bütün çekirdeklerde yapılır ve sonuçlar karşılaştırılır. Hız ölçümü değildir."),
        new("R1", "Bellek doğruluğu ve hızı", "RAM veriyi doğru saklıyor mu, ne kadar hızlı?",
            "64 MB alana üç farklı desen yazılıp geri okunur. Ardından tek çekirdekle okuma, yazma ve kopyalama hızı ölçülür."),
        new("G1", "Grafik", "Görüntü akıcı mı, renkler doğru çiziliyor mu?",
            "Hareketli sahnenin kare hızı ekran hızıyla karşılaştırılır. Çizilen renkler geri okunup piksel piksel denetlenir."),
        new("G2", "Ağır grafik testi", "Ekran kartı ısınınca bozuluyor, çöküyor veya yavaşlıyor mu?",
            "Kart Benchmark'ta 30 saniye, kendi sayfasında 1 veya 5 dakika tam yükte çalışır; her sonuç denetlenir. Ekran belleğine desen yazılıp geri okunur. Sıcaklık okunamazsa test başlamaz, sınır aşılırsa durur."),
        new("E1", "Ekran", "Ölü piksel veya leke var mı?",
            "Beş düz renk tam ekran gösterilir. Bilgisayar ölü pikseli algılayamaz; gördüğünüz noktaları siz işaretlersiniz."),
        new("K1", "Klavye", "Tuşlar basılıp bırakılınca algılanıyor mu?",
            "Hızlı testte 14 örnek tuş, klavye sayfasında bütün tuşlar denenir. Çalışmayan, takılan ve çift basan tuşlar bulunur. Klavye sayfasında klavyenin hızı (Hz) da ölçülür. Yazdıklarınız kaydedilmez."),
        new("İ2", "İşlemci hızı", "İşlemci yük altında ne kadar hızlı?",
            "12 saniye boyunca tek çekirdek, çok çekirdek ve bellek kopyalama hızı ölçülür. Sıcaklık sınırı aşılırsa test durur."),
        new("S1", "Fan", "Fan yük altında dönüyor mu?",
            "Isınma testi sırasında fan devri okunur. Birçok bilgisayarda bunun için yönetici izni gerekir."),
        new("S2", "Isınma", "Bilgisayar ısınınca yavaşlıyor mu?",
            "Soğutma ancak işlemci ısınınca sınanır. Bu yüzden 12 saniyelik yük verilir ve sıcaklık izlenir."),
        new("R2", "Geniş bellek kontrolü", "RAM'in daha büyük bölümünde hata var mı?",
            "192 MB alana üç farklı desen yazılıp geri okunur."),
        new("D2", "Disk okuma hızı", "Disk dosyaları ne kadar hızlı okuyor?",
            "Büyük Windows dosyaları önbellek kullanılmadan okunur. Diske yazılmaz."),
        new("D3", "Disk yazma hızı", "Disk ne kadar hızlı ve doğru yazıyor?",
            "Onayınızla 256 MB geçici dosya yazılır, geri okunup karşılaştırılır ve silinir."),
        new("K3", "Fare", "Düğmeler, tekerlek ve hareket düzgün mü?",
            "Ekrandaki topu yönergelere göre hareket ettirirsiniz. Kaydırma, çift tıklama, sol ve sağ düğme ile tekerlek sırayla denenir. Hız (Hz) bu hareketlerden, DPI ise fareyi bir banka kartı boyu kaydırınca ölçülür."),
        new("M1", "Ses ve mikrofon", "Hoparlörler ve mikrofon çalışıyor mu?",
            "Sol, sağ ve müzik sesi çalınır; sonucu siz söylersiniz. Mikrofonun yalnızca ses düzeyi ölçülür, kayıt saklanmaz."),
        new("M2", "Kamera", "Kamera görüntü veriyor mu?",
            "Kamera görüntüsü ekranda canlı gösterilir, sonucu siz söylersiniz. Görüntü kaydedilmez."),
        new("F1", "Kasa ve güç", "Kasada, menteşede veya şarj girişinde hasar var mı?",
            "Parçalara siz bakar, gördüğünüzü işaretlersiniz."),
        new("W1", "Wi-Fi", "Sinyal güçlü mü, bağlantı kopuyor mu, hız yeterli mi?",
            "Bağlı olduğunuz ağ 1 veya 5 dakika izlenir ve modemin yanıt süresi ölçülür. İnternet hızı yalnızca siz isterseniz ölçülür. Ağ adı kaydedilmez."),
        new("P1", "Bağlantı noktaları", "USB, ağ ve görüntü girişleri çalışıyor mu?",
            "Windows'un gördüğü bağlantılar listelenir. Kabloyla denediklerinizi siz işaretlersiniz.")
    }.ToDictionary(e => e.Code);

    /// <summary>Henüz yapılmamış ölçümün hangi testle yapılacağı; sonuç satırında "ölçülmedi" yerine yol gösterir.</summary>
    public static string HowToMeasure(string code) => code switch
    {
        "İ2" => "İşlemci testiyle ölçülür, 12 saniye sürer",
        "S1" or "S2" => "Isınma testiyle ölçülür, 12 saniye sürer",
        "B2" => "Pil süresi testiyle ölçülür",
        "G2" => "Ağır grafik testiyle ölçülür",
        "D2" => "Benchmark'ta veya Depolama sayfasında ölçülür",
        "D3" => "Diske yazmaya izin verince ölçülür",
        "R2" => "Bellek sayfasındaki testle ölçülür",
        "F1" => "Kasaya siz bakıp işaretlersiniz",
        "P1" => "Girişleri kabloyla siz denersiniz",
        "E1" => "Ekran renkleri testiyle bakılır",
        "K1" => "Klavye testiyle bakılır",
        "K3" => "Fare testiyle bakılır",
        "M1" or "M2" => "Ses ve kamera testiyle bakılır",
        "W1" => "Wi-Fi testiyle ölçülür",
        _ => "Test et'e basınca ölçülür"
    };

    public static readonly string[] QuickCodes = ["A1", "D1", "B1", "İ1", "R1", "G1", "E1", "K1", "K3", "M1"];

    public static IReadOnlyList<TestGuideEntry> For(IEnumerable<string> codes) =>
        codes.Distinct().Where(Entries.ContainsKey).Select(c => Entries[c]).ToList();
}
