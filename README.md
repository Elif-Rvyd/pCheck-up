# pCheck-up

Bilgisayarın parçalarını test eder ve sonucu sade bir dille anlatır. İkinci el bilgisayar alırken veya kendi bilgisayarınızı kontrol ederken kullanabilirsiniz.

**[Programı indir (Windows 10 / 11, 64 bit)](https://github.com/Elif-Rvyd/pCheck-up/releases/latest/download/pCheck-up-Kurulum.exe)**

Kurulum dosyası dijital olarak imzalı değildir, bu yüzden Windows "bilinmeyen yayıncı" uyarısı gösterebilir.

---

Aşağısı geliştiriciler içindir.

İkinci el bilgisayar ekspertizi için geliştirilmiş, satıcının yanında **USB bellekten kurulum gerektirmeden ve yönetici izni zorlamadan (`asInvoker`)** çalışan, isteğe bağlı internet hızı ölçümü, yapay zeka sohbeti ve yeni sürüm kontrolü dışında çevrim dışı **C# / .NET 10 LTS / WinUI 3** masaüstü uygulaması.

## Kurulum

`kurulum\kurulum-olustur.ps1` betiği `kurulum\pCheck-up-Kurulum.exe` dosyasını üretir. Kurulum yönetici izni istemez, geçerli kullanıcı için `%LOCALAPPDATA%\Programs\pCheck-up` klasörüne kurar; eski adla (`Programs\Ekspertiz`) kurulmuş kopya varsa onu yerinde günceller. Programın eski adı Ekspertiz'dir; proje ve dosya adları bu yüzden `Ekspertiz` diye kalmıştır. Kaldırınca `Sessions` klasöründeki kayıtlar silinmez. Ekranların görünümü `kurulum\Kurulum.xaml` dosyasındadır. `pCheck-up-Kurulum.exe /deneme "<klasör>"` ekranları kısayol ve kayıt oluşturmadan dener.

### Yeni sürüm yayınlama

1. `Directory.Build.props` içindeki `Version` değerini artırın. `UpdateUrl` değeri dosyaların konduğu https klasörüdür ve ilk yayından önce bir kez yazılır; boşsa güncelleme kontrolü kapalıdır.
2. `kurulum\kurulum-olustur.ps1` betiğini çalıştırın.
3. Oluşan `pCheck-up-Kurulum.exe` ve `guncelleme.json` dosyalarını birlikte `UpdateUrl` adresine yükleyin. GitHub Releases için adres `https://github.com/<kullanıcı>/<depo>/releases/latest/download` biçimindedir.

Program açılışta `guncelleme.json` dosyasına bakar. Yeni sürüm varsa Genel bakışta **Güncelle** düğmeli kart görünür; inen dosya SHA-256 özetiyle doğrulanınca kurulum açılır (`UpdateClient`, `UpdateCard`).

## Tam klavye testi

Klavye sayfasındaki **Test et**, bütün tuşları klavye haritasında dener. Çalışmayan, takılan ve bir basışta iki kez algılanan tuşları bulur. Tuşlar yalnızca test penceresi öndeyken okunur; yazılan metin ve basış sırası tutulmaz. "Hızı ölç" düğmesi 10 saniyelik hızlı basıştan klavyenin yaklaşık Hz değerini bulur (`KeyboardRate`).

## Pil süresi testi

Pil sayfasındaki **Pil süresini ölç**, şarj aleti takılı değilken 5, 15 veya 30 dakika ölçüm yapar. Dolu pilin aynı kullanımda ne kadar dayanacağını hesaplar ve ani şarj düşüşünü yakalar.

## USB bellekten kullanım

Uygulama USB bellekten başka bir bilgisayarda açılırsa o bilgisayar için ayrı kayıt tutulur; önceki bilgisayarın kaydı değişmez.

## Ağır grafik testi

Grafik sayfasındaki **Ağır grafik testi**, seçili ekran kartını Direct3D 11 ile 1 veya 5 dakika yük altında tutar. Tam sayı sonuçları işlemcininkiyle, ondalıklı sonuçlar ilk turla karşılaştırılır; ekran belleğinin bir bölümüne desen yazılıp geri okunur. Yavaşlama, sıcaklık ve yaklaşık işlem gücü (GFLOPS) kaydedilir. Kartın sıcaklığı okunamazsa test başlamaz; güvenli sınır aşılırsa yük kesilir. Ek sürücü veya paket gerekmez.

## Wi-Fi testi

Wi-Fi sayfasındaki **Test et**, bağlı olunan ağı 1 veya 5 dakika izler: sinyal, bağlantı hızı, kopma ve modemin yanıt süresi. Ağ adı ve modem kimliği okunmaz. **İnternet hızını da ölç** kutusu varsayılan olarak kapalıdır; işaretlenirse `speed.cloudflare.com` adresinden en çok 50 MB indirilir. Bunun dışında internete yalnızca yeni sürüm kontrolü ve kullanıcı soru sorunca yapay zeka sohbeti çıkar.

## Tamamlanan Fazlar

### Faz A — Ana Ekran, Envanter ve Çoklu Monitör Beş Renk Kontrolü (`A01`–`A05`)
- Gerçek WMI/CIM + Win32 donanım envanteri, ortak sol menü/kart koleksiyonu, EDID tabanlı çoklu monitör kimliği, belirsiz eşleşmede kullanıcı onayı ve seçilen monitörde tam ekran 5 renk kontrolü (`E1`).

### Faz B — Kalıcı Parça Raporu, Grafikler ve Gerekçeli Puanlama (`B01`–`B05`)
- Son geçerli sonuç ile daha yeni kesintileri ayrı gösteren geçmiş, `LiveCharts2` grafiği (atlanan adımlar `null` tutulur, sıfıra çevrilmez), paylaşım dışı tutulan kişisel fotoğraf ekleri, gerekçeli donanım puanı/kapsamı ve `QuestPDF` çevrim dışı PDF parça raporu.

### Faz C — Satıcı Yanında 3-5 Dakikalık Hızlı Ekspertiz (`C01`–`C08`)
- Tek sayaç altında 10 kısa kontrol (`A1`, `D1`, `B1`, `İ1`, `R1`, `G1`, `E1`, `K1`, `K3`, `M1`), tehlike beyanında testi engelleme, metin saklamayan klavye haritası, **7 dakikada bitmemiş oturum için otomatik kısmi rapor**, tamamlanan testleri koruyarak devam etme ve sonuç panosu. Raporun metni panoda okunur, aynı içerik seçilen yere PDF olarak kaydedilir.

### Faz D — Tam Ekspertiz ve Donanımları Tek Tek Değerlendirme (`D01`–`D07`)
Benchmark yalnızca hızı ölçer; ses, kasa, bağlantı ve fare testleri kendi donanım sayfalarından açılır (kasa ve bağlantılar Anakart sayfasında):
- **D01 Koruma (`LoadSafetyGuardRule`):** Canlı sıcaklık izlemesi ve açık kullanıcı onayı yoksa ağır yükü başlatmaz; eşzamanlı ikinci yükü engeller; sensör kaybı, kritik disk uyarısı, sıcaklık sınırı aşımı veya kullanıcı iptalinde yükü derhal keser ve otomatik sürdürmez.
- Bütün sayfalar yan menünün yanında, aynı pencerede açılır (`TestPage`). Test sürerken başka sayfaya geçilirse önce sorulur. Yalnızca ekran renkleri testi tam ekran açılır.
- **Benchmark** (`BenchmarkPage`) "Hızı ölç" düğmesiyle disk, bellek, işlemci ve ekran kartı hızını sırayla ölçer, 1-2 dakika sürer. İşlemci ve ekran kartından önce soğuma beklenir. CPU sensörü okunamazsa Windows sistem sensörü "yaklaşık" işaretiyle kullanılır: sınır 95 yerine 90 °C olur ve değer yük altında hiç değişmezse yük kesilir. Hiçbir sıcaklık okunamazsa yük başlatılmaz. VRAM kullanımı bilgi amaçlıdır.
- **D03 Bellek ve Disk (`R2`, `D2`, `D3`):** Geniş bellek kapsam testi (192 MB • 3 desen), salt okunur disk akış testi (`D2`) ve 256 MB geçici dosyayla yazma hızı ve SHA-256 doğrulama testi (`D3`). Tek onaydan sonra tek "Test et" düğmesi hepsini sırayla yapar. Kritik disk uyarısında ek yük otomatik engellenir.
- **D04 Güç ve Fiziksel Kasa Rehberi (`F1`):** Adaptör, pil kasası, menteşe, kasa köşeleri, hava çıkışları, vida/tamir izi ve BIOS kilidi kontrol listesi. Emin olunmayan yanıtlar açık tutulur.
- **D05 Ekran ve Giriş (`E2`, `E3`, `K3`):** Yönlendirmeli ve animasyonlu fare testi: üç kez kaydırma ve çift tıklama, sol/sağ düğme, tekerlekle topu taşıma. Bildirim hızı (`Hz`) aynı hareketlerden ölçülür. DPI, sol düğme basılıyken fare bir banka kartı boyu (8,56 cm) üç kez kaydırılarak ham adımlardan hesaplanır (`MouseDpiTest`, `MouseReader`).
- **D06 Ses, Kamera ve Biyometrik (`M1`, `M2`):** İzinli hoparlör test tonu, mikrofon seviye kontrolü, izinli kamera doğrulaması ve yalnız cihaz sahibinin beyanıyla biyometrik kontrol. Ham ses/görüntü saklanmaz; izin reddi arıza sayılmaz.
- **D07 Bağlantılar ve Portlar (`P1`–`P3`):** USB, kart okuyucu, Wi-Fi/Ethernet, Bluetooth ve görüntü çıkışlarını tek tek doğrulama (eksik kablo/aksesuar arıza sayılmaz).

### Faz E — Bulgulardan Açıklanabilir Bir Karara (`E01`–`E05`)
Soldaki **Sonuçlar** düğmesiyle açılır. "Ne yapılmalı?" baloncuğunda ve sağ alttaki sohbette altıgen logolu asistan sonuçları anlatır, soruları yanıtlar. Sorular, `Directory.Build.props` içindeki `AssistantUrl` adresinde çalışan ara sunucuya gider (`CloudAssistant`, `sunucu/worker.js`; Cloudflare Workers AI). Adres boşsa, internet yoksa veya günlük hak bittiyse cevap test sonuçlarından hazırlanır (`LocalAssistant`). Aygıt adı ve seri numarası gönderilmez.
- **E01 İlişkiler Zaman Çizgisi:** İşlemci, grafik, soğutma, disk ve güç bulgularını ortak zaman çizgisinde birleştirir; kesinleşmeyen nedenleri `[Olası Neden]` olarak işaretler ve **aynı ısıl kısıtlama (throttling) olayını puanlamada iki kez düşmez**.
- **E02 12 Gruplu Puan ve Kapsam:** Plandaki 100 puanlık ağırlık tablosunu (Depolama 16, İşlemci 12, Grafik 12, Bellek 10, Ekran 12, Soğutma 10, Anakart/Güç 8, Pil 8, Giriş 5, Ses/Kamera 2, Bağlantılar 3, Fiziksel Durum 2) tekil `Domain` kuralıyla hesaplar. Masaüstünde 8 puanlık pil grubunu düşer (`100 -> 92`); aynı türden birden fazla aygıt varsa kontrol ağırlığını aygıtlar arasında eşit böler; ölçüm yoksa puan uydurmaz.
- **E03 Risk ve Güvenlik Kuralı:** Kritik bulguları en üste taşır, öncelikli 3 işlemi sıralar; güvenlik nedeniyle durdurulan oturumda genel sağlamlık etiketi üretmez ve kritik uyarıyı yüksek bir puanla kapatmaz.
- **E04 Sürümlü Genel Rapor ve Paylaşım Kopyası:** Aynı rapor sürümünden hem çevrim dışı Genel PDF Raporu hem de seri numaraları, yerel cihaz/kullanıcı adları, özel notlar ve kişisel fotoğrafları ayıklanmış `_PaylasimVerisi.json` dosyası üretir (Ekran == PDF == Veri Dosyası).
- **E05 Bakım Öncesi ve Sonrası Kıyaslama (yalnızca kodda, ekranı kaldırıldı):** İki kayıtlı oturumu seçerek puan, kapsam, güç/yük koşul değişikliklerini ve parça değişimlerini karşılaştırır; değişmiş parçaya eski oturumun sonucunu taşımaz ve eski belgeyi sabit tutar.

## Benchmark sonuçlarını okuma

Aynı cihazı karşılaştırırken güç modunu, kullanılan sürümü ve arka plan yükünü sabit tutun. Ana ekrandaki sayaç test edilen bağlı aygıtları gösterir. Genel rapordaki kapsam ise kontrol ağırlıklarına göre hesaplanır.

- **İşlemci** 4096 noktalı FFT ve ters FFT çiftlerini saniye başına sayar. Tek iş parçacığı ve en fazla 16 iş parçacığı ayrı ölçülür. Girişin geri elde edilmesi her çevrimde denetlenir. Sonuç, doğrulama ve kopyalama maliyetini de içerir.
- **Bellek** 32 MiB kaynak ve hedef tamponlarıyla yönetilen kopyalama hızını GiB/sn olarak gösterir. İşlemci önbelleği ve çalışma zamanı sonucu etkiler.
- **İstatistik** her aşamanın ısınmasını dışarıda bırakır. Medyan, P10, P90 ve medyana göre mutlak sapma yüzdesini en az üç örnekten hesaplar. Ham örnekler oturumdaki ilgili denemenin Benchmarks alanında saklanır.
- **Grafik** hızlı testte WinUI çizim bildirimleri arasındaki süreyi ölçer. İlk 500 ms dışarıda kalır. En az 30 aralık gerekir. P99 gecikme ve ortalama çizim hızı uygulama akışını anlatır. GPU işlem gücü, görüntünün monitöre ulaştığı an ve VRAM bütünlüğü bu yöntemle belirlenemez.
- **Disk** sistem dosyalarından ilk 8 MiB ısınma bloğunu ayırıp en fazla 32 blok ölçer. Sonuç Windows dosya önbelleğini içerebilir. Ölçülen dizin tek fiziksel diskle eşleştirilemezse test başlamaz. Geçici yazma kontrolü ayrıca onay ister.

## Derleme ve Çalıştırma Notu

```powershell
dotnet build .\Ekspertiz.sln -p:Platform=x64
dotnet publish .\src\Ekspertiz.Desktop\Ekspertiz.Desktop.csproj -c Release -r win-x64 -p:Platform=x64 --self-contained true -o .\publish\Portable-win-x64
```

> **Windows 11 Akıllı Uygulama Denetimi (Smart App Control) Bilgilendirmesi (`0x800711C7`):**
> Bilgisayarınızda Windows Güvenliği → *Uygulama ve Tarayıcı Denetimi → Akıllı Uygulama Denetimi (Smart App Control)* **"Açık"** kipindeyse, Windows yerel olarak yeni derlenmiş ve ticari kod imzalama sertifikasıyla (EV/OV Code Signing) imzalanmamış tüm `.exe` ve `.dll` dosyalarını `0x800711C7 (Uygulama Denetimi ilkesi bu dosyayı engelledi)` hatasıyla engeller. Yerel geliştirme derlemelerini çalıştırmak için güvenilir bir kod imzalama sertifikası kullanabilir veya Windows Güvenliği'ndeki Akıllı Uygulama Denetimi ayarınızı kontrol edebilirsiniz.
