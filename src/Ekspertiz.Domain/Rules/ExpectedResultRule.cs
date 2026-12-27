using System.Globalization;
using System.Text.RegularExpressions;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Domain.Rules;

public enum ExpectationStatus
{
    /// <summary>Henüz ölçülmedi veya okunamadı. Arıza anlamına gelmez.</summary>
    Unknown,
    Good,
    Warning,
    Bad
}

/// <summary>Tek bir ölçümün normal değeri, durumu ve sade dille açıklaması.</summary>
public sealed record ExpectedResultRow(
    string TestCode,
    string Label,
    string Expected,
    string Measured,
    ExpectationStatus Status,
    string? Problem = null,
    string? Advice = null,
    double? Value = null,
    double? Limit = null,
    bool LowerIsBetter = false,
    bool Absent = false);

/// <summary>
/// Her kontrol için beklenen değeri ve ölçülen sonucun ne anlama geldiğini üretir.
/// Yalnızca açıklama amaçlıdır; parça puanını ve genel kararı değiştirmez.
/// Hız sınırları işlemci modeline özel değildir, yaklaşık alt sınırlardır.
/// </summary>
public static class ExpectedResultRule
{
    public const double SingleThreadGood = 2000, SingleThreadBad = 1000;
    public const double MemoryGood = 4, MemoryBad = 2;
    public const double MemoryReadGood = 5, MemoryReadBad = 2.5, MemoryWriteGood = 2, MemoryWriteBad = 1;
    public const double DiskGood = 400, DiskBad = 80;
    public const double DiskWriteGood = 200, DiskWriteBad = 50;
    public const string ApproximateTemperatureNote = "Yaklaşık sıcaklık (Windows sistem sensörü)";
    /// <summary>Yarısı mikrofonun kendi uğultusundan yüksektir; konuşulduğunda kolayca geçilir.</summary>
    public const double MicrophoneGood = 2, MicrophoneBad = 0.1;
    public const string NotMeasured = "Henüz ölçülmedi";

    /// <summary>Ölçülemeyen bir önkoşul (sensör, onay, meşgul motor) tehlike nedeniyle durdurma sayılmaz.</summary>
    public static bool IsHazardStop(DiagnosticAttempt attempt)
    {
        if (attempt.ExecutionState != AttemptExecutionState.StoppedBySafetyGuard) return false;
        return ResolveStopReason(attempt) is not (SafetyStopReason.MissingRequiredThermalMonitoring
            or SafetyStopReason.MissingUserConsentForWriteOrLoad
            or SafetyStopReason.ConcurrentHeavyLoadBlocked);
    }

    // Eski oturumlarda neden yalnızca koşul metninde duruyor.
    private static SafetyStopReason? ResolveStopReason(DiagnosticAttempt attempt) =>
        attempt.SafetyStop ?? Enum.GetValues<SafetyStopReason>()
            .Where(r => r != SafetyStopReason.None)
            .Cast<SafetyStopReason?>()
            .FirstOrDefault(r => attempt.ConditionsSummary?.Contains(r.ToString()!, StringComparison.Ordinal) == true);

    public static IReadOnlyList<string> CodesForDevice(HardwareDevice device)
    {
        if (device.Category != HardwareCategory.Peripheral)
            return device.Category switch
            {
                HardwareCategory.Motherboard => ["A1", "F1", "P1"],
                HardwareCategory.Processor => ["İ1", "İ2"],
                HardwareCategory.Graphics => ["G1", "G2"],
                HardwareCategory.Memory => ["R1", "R2"],
                HardwareCategory.Storage => ["D1", "D2", "D3"],
                HardwareCategory.Display => ["E1"],
                HardwareCategory.PowerAndBattery => ["B1", "B2"],
                HardwareCategory.Cooling => ["S2", "S1"],
                _ => []
            };

        var info = $"{device.CapacityOrSpec} {device.DisplayTitle}".ToLowerInvariant();
        bool Has(params string[] words) => words.Any(info.Contains);
        if (device.CapacityOrSpec == "Wi-Fi") return ["W1"];
        if (Has("klavye", "keyboard")) return ["K1"];
        if (Has("fare", "mouse", "işaretleme", "touchpad")) return ["K3"];
        if (Has("ses", "audio", "sound", "kamera")) return ["M1", "M2"];
        return ["P1"];
    }

    /// <summary>
    /// Tamamlanıp ölçüm veren son denemeyi seçer; yoksa en son denemeyi döndürür.
    /// Tehlike nedeniyle daha sonra durdurulan bir deneme eski iyi sonucun arkasında gizlenmez.
    /// </summary>
    public static DiagnosticAttempt? SelectAttempt(IEnumerable<DiagnosticAttempt> attempts, string code)
    {
        var ordered = attempts.Where(a => a.TestCode == code).OrderByDescending(a => a.StartedAtUtc).ToList();
        return ordered.FirstOrDefault(a => IsHazardStop(a) ||
                   a.ExecutionState == AttemptExecutionState.Completed && a.Outcome != FindingOutcome.Unmeasurable)
               ?? ordered.FirstOrDefault();
    }

    /// <param name="missing">Bu bilgisayarda bulunmayan parçalar; "ölçülmedi" yerine olmadıkları yazılır.</param>
    public static IReadOnlyList<ExpectedResultRow> BuildMany(IEnumerable<DiagnosticAttempt> attempts, IEnumerable<string> codes,
        IReadOnlyCollection<string>? missing = null)
    {
        var list = attempts.ToList();
        var rows = codes.SelectMany(c => Build(c, SelectAttempt(list, c)).Concat(c == "P1" && missing is not null
            ? MissingPart.Ports.Where(missing.Contains).Select(p =>
                new ExpectedResultRow(c, p, "Her bilgisayarda bulunmaz", MissingPart.Describe(p), ExpectationStatus.Unknown, Absent: true))
            : []));
        if (missing is not null)
            rows = rows.Select(r => r.Status == ExpectationStatus.Unknown && PartOf(r) is { } part && missing.Contains(part)
                ? r with { Measured = MissingPart.NotHere, Problem = null, Advice = null, Absent = true } : r);
        return rows.ToList();
    }

    public static readonly string[] PerformanceCodes = ["D2", "D3", "R1", "İ2", "G2", "S2"];
    private const string Overheated = "Aşırı ısındı";

    /// <summary>Benchmark sayfası: yalnızca hız, sıcaklık ve yavaşlama. Doğruluk satırı ancak hata bulunduysa görünür.</summary>
    public static IReadOnlyList<ExpectedResultRow> BuildPerformance(IEnumerable<DiagnosticAttempt> attempts, IReadOnlyCollection<string>? missing = null) =>
        BuildMany(attempts, PerformanceCodes, missing)
            // Aşırı ısınma zaten sıcaklık satırında yazar; ikinci bir sorun gibi sayılmaz.
            .Where(r => r.TestCode != "S2" || r.Measured != Overheated)
            .Where(r => r.Status is ExpectationStatus.Bad or ExpectationStatus.Warning
                || r.Label is not ("Bellek hatası" or "Yazma doğruluğu" or "Yük altında doğruluk" or "Ekran belleği"))
            .Select(r => r.Label switch
            {
                "Yük altında yavaşlama" => r with { Label = "Grafik yavaşlaması" },
                "Isınınca yavaşlama" => r with { Label = "İşlemci yavaşlaması" },
                _ => r
            }).ToList();

    private static string? PartOf(ExpectedResultRow row) => row.TestCode switch
    {
        "B1" or "B2" => MissingPart.Battery,
        "M2" => MissingPart.Camera,
        "M1" => row.Label == "Hoparlör" ? MissingPart.Speaker : MissingPart.Microphone,
        _ => null
    };

    /// <summary>Oturumdaki bağlı parçaların tüm sonuçları. Aynı türden birden fazla parça varsa satıra adı eklenir.</summary>
    public static IReadOnlyList<ExpectedResultRow> BuildForSession(InspectionSession session)
    {
        var connected = session.Devices.Where(d => d.ConnectionStatus == DeviceConnectionStatus.Connected).ToList();
        return connected.SelectMany(device =>
        {
            var rows = BuildMany(session.Attempts.Where(a => a.DeviceId == device.DeviceId), CodesForDevice(device), MissingFor(session, device));
            bool repeated = connected.Count(d => d.Category == device.Category) > 1 && device.Category != HardwareCategory.Peripheral;
            return repeated ? rows.Select(r => r with { Label = $"{r.Label} ({device.DisplayTitle})" }) : rows;
        }).ToList();
    }

    /// <summary>Olmayan girişler yalnızca anakartta yazar, her çevre biriminde tekrarlanmaz.</summary>
    public static IReadOnlyCollection<string> MissingFor(InspectionSession session, HardwareDevice device) =>
        device.Category == HardwareCategory.Motherboard ? session.MissingParts : session.MissingParts.Except(MissingPart.Ports).ToList();

    /// <summary>Deneme yoksa yalnızca normal değerler döner.</summary>
    public static IReadOnlyList<ExpectedResultRow> Build(string code, DiagnosticAttempt? attempt)
    {
        var template = BuildCore(code, null);
        if (attempt is null || template.Count == 0) return template;

        if (attempt.ExecutionState != AttemptExecutionState.Completed)
        {
            bool hazard = IsHazardStop(attempt);
            var reason = attempt.InterruptionReason ?? attempt.MeasuredValueSummary ?? "Test tamamlanmadı.";
            var (problem, advice) = ResolveStopReason(attempt) switch
            {
                SafetyStopReason.MissingRequiredThermalMonitoring when code == "G2" => (
                    reason + " Bu bir arıza değildir.", "Görüntüyü ve renkleri bu sayfadaki Test et ile kontrol edebilirsiniz."),
                SafetyStopReason.MissingRequiredThermalMonitoring => (
                    "Windows işlemci sıcaklığını okumaya izin vermediği için test başlatılmadı. Bu bir arıza değildir.",
                    "İşlemcinin doğru çalıştığını Hızlı test ile kontrol edebilirsiniz."),
                SafetyStopReason.ThermalLimitExceeded => (
                    reason, "Hava çıkışlarını açın ve bilgisayarı soğutun. Tekrarlarsa fan temizliği ve termal macun değişimi gerekir."),
                SafetyStopReason.CriticalDiskHealthWarning => (
                    reason, "Önce önemli dosyaları yedekleyin. Diski değiştirmeden satın almayın."),
                _ => (reason, "Testi yeniden çalıştırın.")
            };
            // İşlemci ısındığında tek sorun sıcaklıktır; yarım kalan hız ölçümleri ayrı birer sorun gibi gösterilmez.
            if (code == "İ2" && hazard && ResolveStopReason(attempt) == SafetyStopReason.ThermalLimitExceeded)
                return BuildCore(code, attempt).Select(row => row.Label.StartsWith("En yüksek sıcaklık", StringComparison.Ordinal)
                    ? row with { Measured = row.Value.HasValue ? row.Measured : "Güvenlik için durduruldu", Status = ExpectationStatus.Bad, Problem = problem, Advice = advice }
                    : row is { Status: ExpectationStatus.Unknown, Absent: false }
                        ? row with { Measured = "Isınınca durdu", Problem = "Bilgisayar soğuyunca testi tekrarlayın", Advice = null } : row).ToList();
            // Fan, yük kesildiği için ölçülemedi; bu fanın bozuk olduğunu göstermez.
            if (code == "S1" && hazard)
                return template.Select(row => row with { Measured = "Test yarıda kaldı", Problem = "Bilgisayar soğuyunca testi tekrarlayın" }).ToList();
            if (code == "S2" && hazard && ResolveStopReason(attempt) == SafetyStopReason.ThermalLimitExceeded)
                return template.Select(row => row with { Measured = Overheated, Status = ExpectationStatus.Bad, Problem = problem, Advice = advice }).ToList();
            return template.Select((row, i) => row with
            {
                Measured = hazard ? "Güvenlik için durduruldu" : "Ölçülemedi",
                Status = hazard ? ExpectationStatus.Bad : ExpectationStatus.Unknown,
                Problem = i == 0 ? problem : null,
                Advice = i == 0 ? advice : null
            }).ToList();
        }

        if (attempt.Outcome is FindingOutcome.Unmeasurable or FindingOutcome.NotApplicable)
        {
            bool absent = attempt.Outcome == FindingOutcome.NotApplicable;
            return template.Select((row, i) => row with
            {
                Measured = absent ? MissingPart.NotHere : "Ölçülemedi",
                Absent = absent,
                Problem = i == 0 ? attempt.MissingDataReason ?? attempt.MeasuredValueSummary : null
            }).ToList();
        }
        return BuildCore(code, attempt);
    }

    private static IReadOnlyList<ExpectedResultRow> BuildCore(string code, DiagnosticAttempt? a) => code switch
    {
        "İ2" => Benchmark(a),
        "S2" => [Classified(code, "Isınınca yavaşlama", "Hiç yavaşlama olmamalı", a,
            "Bilgisayar yük altında ısınıp kendini yavaşlatıyor. Soğutma yetersiz kalıyor.",
            "Fanı ve hava çıkışlarını temizletin. Sorun sürerse termal macunu yeniletin.", "Yavaşlama görülmedi")],
        "S1" => [Classified(code, "Fan", "Yük altında dönmeli", a,
            "Fan beklenen tepkiyi vermedi.", "Fanı servise kontrol ettirin.")],
        "İ1" => [Count(code, "İşlemci hesap hatası", Sample(a, "Hesap Tutarsızlığı"), a, ExpectationStatus.Bad,
            "İşlemci aynı hesabı farklı sonuçlarla yaptı. Donma, mavi ekran ve veri bozulması görülebilir.",
            "Hız aşırtma açıksa kapatıp testi tekrarlayın. Sorun sürerse satın almayın.")],
        "R1" => [MemoryErrors(code, "Bellek hatası", a),
            MemorySpeed(a, "Bellek okuma hızı", "Bellek okuma", MemoryReadGood, MemoryReadBad),
            MemorySpeed(a, "Bellek yazma hızı", "Bellek yazma", MemoryWriteGood, MemoryWriteBad)],
        "R2" => [MemoryErrors(code, "Geniş bellek hatası", a)],
        "A1" =>
        [
            Count(code, "Sorunlu aygıt", Sample(a, "PnP Aygıt Uyarıları"), a, ExpectationStatus.Bad,
                "Aygıt Yöneticisi'nde hatalı aygıt var. Sürücü eksik ya da parça arızalı olabilir.",
                "Aygıt Yöneticisi'nde sarı ünlemli aygıtın sürücüsünü kurun ve yeniden test edin."),
            Count(code, "Kritik sistem hatası", Sample(a, "Kritik Olay Kayıtları"), a, ExpectationStatus.Warning,
                "Windows geçmişinde donanım veya ani kapanma hatası var. Tek başına arıza kanıtı değildir.",
                "Satıcıya ani kapanma ya da mavi ekran yaşayıp yaşamadığını sorun.")
        ],
        "B1" => [Battery(a)],
        "B2" => BatteryRun(a),
        "D1" => [FreeSpace(a), Classified(code, "Disk sağlığı", "Sağlıklı, uyarı yok", a,
            "Disk kritik uyarı veriyor. Yakında bozulabilir ve dosyalar kaybolabilir.",
            "Dosyaları hemen yedekleyin. Disk değişim ücretini fiyattan düşün.", "Sağlıklı")],
        "D2" => [DiskSpeed(a)],
        "D3" => [Classified(code, "Yazma doğruluğu", "Yazılan veri aynen okunmalı", a,
            "Diske yazılan veri bozuk okundu. Disk güvenilir değil.",
            "Dosyaları yedekleyin ve diski değiştirin.", "Aynen okundu"),
            AtLeast(code, "Disk yazma hızı", Median(a, "Sıralı yazma"), DiskWriteGood, DiskWriteBad, "N0", " MiB/sn",
                "Yazma hızı SSD için düşük. Disk neredeyse doluysa veya HDD ise bu beklenir.",
                "Disk çok yavaş yazıyor. Dosya kopyalama ve güncellemeler uzun sürer.",
                "Diskte yer açıp testi tekrarlayın.", expectedNote: " (SSD için)")],
        "G1" => [FrameRate(a), RenderedColors(a)],
        "G2" => GraphicsLoad(a),
        "E1" => Screen(a),
        "K1" => [Keyboard(a), KeyboardSpeed(a)],
        "K3" => Mouse(a),
        "M1" => Audio(a),
        "M2" => [Classified(code, "Kamera", "Görüntü net olmalı", a,
            "Kamera görüntüsünde sorun bildirildi.", "Kamera sürücüsünü ve varsa kapağını kontrol edin.", "Net")],
        "F1" => [Classified(code, "Kasa ve güç", "Tüm parçalar normal olmalı", a,
            $"Kasada yıpranma veya sorun işaretlendi. {After(a?.MeasuredValueSummary, "Bulgular: ")}".Trim(),
            "Şişkin pil varsa cihazı kullanmayın. Diğer sorunlarda tamir ücretini fiyattan düşün.", "Normal")],
        "W1" => Wifi(a),
        "P1" => [Classified(code, "Bağlantı noktaları", "Denenen tüm girişler çalışmalı", a,
            $"Çalışmayan bağlantı var. {After(a?.MeasuredValueSummary, "Sorunlu Portlar: ")}".Trim(),
            "Başka bir kablo ve aygıtla tekrar deneyin. Sonuç aynıysa giriş arızalıdır.", "Denenenler çalışıyor")],
        _ => []
    };

    private static List<ExpectedResultRow> Benchmark(DiagnosticAttempt? a)
    {
        var (single, multi, memory) = a?.Benchmarks switch
        {
            null => (null, null, null),
            { Count: 3 } all => (all[0], all[1], all[2]),
            var some => ( // Yarıda kesilen testte eksik ölçüm olabilir.
                some.FirstOrDefault(s => s.Name.Contains("tek iş parçacığı", StringComparison.Ordinal)),
                some.FirstOrDefault(s => s.Unit != "GiB/sn" && !s.Name.Contains("tek iş parçacığı", StringComparison.Ordinal)),
                some.FirstOrDefault(s => s.Unit == "GiB/sn"))
        };
        var workers = multi is null ? null : FirstNumber(multi.Name);

        var rows = new List<ExpectedResultRow>
        {
            AtLeast("İ2", "Tek çekirdek hızı", single?.Median, SingleThreadGood, SingleThreadBad, "N0", " çift/sn",
                "İşlemci günlük kullanımda yavaş kalabilir.",
                "İşlemci çok yavaş çalışıyor. Eski bir model, güç tasarrufu modu ya da aşırı ısınma olabilir.",
                "Şarj aletini takın, güç modunu En iyi performans yapın, açık programları kapatıp tekrarlayın.")
        };

        const string scalingExpected = "İş parçacığı başına en az %40 verim";
        if (single is null || multi is null || workers is not > 0)
            rows.Add(new("İ2", "Çok çekirdek verimi", scalingExpected, NotMeasured, ExpectationStatus.Unknown));
        else if (workers.Value <= 1)
            rows.Add(new("İ2", "Çok çekirdek verimi", scalingExpected, "Bu işlemcide yok", ExpectationStatus.Unknown,
                "İşlemcinizin birlikte sınanacak kadar çekirdeği yok.", Absent: true));
        else
        {
            double efficiency = 100 * multi.Median / single.Median / workers.Value;
            var status = efficiency >= 40 ? ExpectationStatus.Good : efficiency >= 20 ? ExpectationStatus.Warning : ExpectationStatus.Bad;
            rows.Add(new("İ2", "Çok çekirdek verimi", scalingExpected,
                $"%{efficiency:0} ({multi.Median:N0} çift/sn)", status,
                status == ExpectationStatus.Good ? null : "Tüm çekirdekler birlikte çalışınca hız beklenenden çok düşüyor. Isınma ya da güç sınırı olabilir.",
                status == ExpectationStatus.Good ? null : "Arka plan programlarını kapatın, şarj aletini takın ve testi tekrarlayın."));
        }

        rows.Add(AtLeast("İ2", "Bellek kopyalama hızı", memory?.Median, MemoryGood, MemoryBad, "0.0", " GiB/sn",
            "Bellek biraz yavaş. RAM tek modülle çalışıyor olabilir.",
            "Bellek çok yavaş. RAM düşük hızda çalışıyor ya da sistem çok meşgul olabilir.",
            "RAM'in iki modül takılı olup olmadığına ve BIOS'taki hızına bakın."));

        double? hottest = a?.TimeSeriesSamples.Where(s => s.MetricName == "CPU Sıcaklığı" && s.Value.HasValue)
            .Select(s => s.Value).Max();
        bool approximate = a?.ConditionsSummary?.Contains(ApproximateTemperatureNote, StringComparison.Ordinal) == true;
        rows.Add(AtMost("İ2", approximate ? "En yüksek sıcaklık (yaklaşık)" : "En yüksek sıcaklık", hottest, 85, 95, "0", " °C",
            "İşlemci sıcak çalışıyor. Uzun kullanımda yavaşlayabilir.",
            "İşlemci aşırı ısınıyor. Fan tıkalı ya da termal macun kurumuş olabilir.",
            "Fanı ve hava çıkışlarını temizletin, termal macunu kontrol ettirin."));
        return rows;
    }

    private static ExpectedResultRow Battery(DiagnosticAttempt? a) =>
        // Eşikler B1 değerlendirmesiyle aynıdır (75 / 55).
        AtLeast("B1", "Pil sağlığı", Sample(a, "Tam Dolum / Tasarım Oranı"), 75, 55, "0", "",
            "Pil yıpranmış. İlk günkü süresinden belirgin kısa dayanır.",
            "Pil çok yıpranmış. Prizsiz kullanım süresi çok kısa olur.",
            "Pil değişim ücretini fiyattan düşün.", prefix: "%", expectedNote: " (yeni pil %100)");

    private static List<ExpectedResultRow> GraphicsLoad(DiagnosticAttempt? a)
    {
        const string code = "G2";
        double? wrong = Sample(a, "Hesap Hatası"), memory = Sample(a, "Ekran Belleği Hatası"), power = Sample(a, "Grafik Gücü");
        bool crashed = Sample(a, "Sürücü Çökmesi") > 0, approximate = Sample(a, "Yaklaşık Sıcaklık") is not null;
        double? celsius = Sample(a, approximate ? "Yaklaşık Sıcaklık" : "Sıcaklık");
        bool hot = celsius >= GpuLoadTest.HotCelsius;
        const string powerExpected = "En az 150 GFLOPS (günlük kullanım)";
        return
        [
            wrong is null ? new(code, "Yük altında doğruluk", "Hata ve çökme olmamalı", NotMeasured, ExpectationStatus.Unknown)
                : Row(code, "Yük altında doğruluk", "Hata ve çökme olmamalı", crashed ? "Sürücü çöktü" : wrong > 0 ? $"{wrong:N0} hata" : "Hata yok",
                    crashed || wrong > 0 ? ExpectationStatus.Bad : ExpectationStatus.Good, "",
                    crashed ? "Ekran kartı yük altında çöktü. Oyunlarda donma ve siyah ekran görülebilir."
                        : "Ekran kartı yük altında yanlış sonuç üretti. Görüntüde bozulma ve çökme görülebilir.",
                    "Ekran kartı sürücüsünü güncelleyin, hız aşırtma varsa kapatıp tekrarlayın. Sürerse satın almayın."),
            memory is null ? new(code, "Ekran belleği", "Hata olmamalı", NotMeasured, ExpectationStatus.Unknown)
                : Row(code, "Ekran belleği", "Hata olmamalı", memory > 0 ? $"{memory:N0} hata" : $"Hata yok ({Sample(a, "Denenen Ekran Belleği"):N0} MB denendi)",
                    memory > 0 ? ExpectationStatus.Bad : ExpectationStatus.Good, "", "Ekran belleği veriyi bozuk sakladı.",
                    "Testi tekrarlayın. Hata yine çıkarsa kart arızalıdır; satın almayın."),
            // Kart serinken görülen yavaşlama soğutma sorunu değildir; kırmızı gösterilmez.
            AtMost(code, "Yük altında yavaşlama", Sample(a, "Yavaşlama"), GpuLoadTest.GoodSlowdown, hot ? GpuLoadTest.BadSlowdown : double.PositiveInfinity, "0", "",
                hot ? "Ekran kartı ısındıkça yavaşladı." : "Hız düştü ama kart ısınmadı. Başka bir program veya bilgisayarın güç sınırı neden olmuş olabilir.",
                "Ekran kartı ısındıkça çok yavaşladı. Oyunlar bir süre sonra takılır.",
                hot ? "Hava çıkışlarını açın, fanı temizletin." : "Açık programları kapatıp testi tekrarlayın.", prefix: "%"),
            AtMost(code, approximate ? "Grafik sıcaklığı (yaklaşık)" : "Grafik sıcaklığı", celsius,
                GpuLoadTest.GoodTemperature, GpuLoadTest.BadTemperature, "0", " °C",
                "Yük altında fazla ısınıyor.", "Yük altında tehlikeli derecede ısınıyor.", "Fanı temizletin, gerekirse termal macunu yeniletin."),
            power is null ? new(code, "Grafik gücü", powerExpected, NotMeasured, ExpectationStatus.Unknown)
                : Row(code, "Grafik gücü", powerExpected, $"{power:N0} GFLOPS", power >= GpuLoadTest.GoodPower ? ExpectationStatus.Good : ExpectationStatus.Warning,
                    "Ekran kartı zayıf. Bu bir arıza değildir; oyun ve video düzenleme zorlanır.", "",
                    "Yalnızca internet, belge ve video izlemek için uygundur.") with { Value = power, Limit = GpuLoadTest.GoodPower }
        ];
    }

    private static List<ExpectedResultRow> Wifi(DiagnosticAttempt? a)
    {
        const string code = "W1", closer = "Modeme yaklaşıp testi tekrarlayın.";
        double? drops = Sample(a, "Kopma"), loss = Sample(a, "Kayıp");
        bool internet = Sample(a, "İnternet Yanıtı") is not null;
        string who = internet ? "İnternet yanıtı" : "Modem yanıtı";
        var rows = new List<ExpectedResultRow>
        {
            drops is null ? new(code, "Kopma", "Hiç kopmamalı", NotMeasured, ExpectationStatus.Unknown)
                : Row(code, "Kopma", "Hiç kopmamalı", drops == 0 ? "Yok" : $"{drops:0} kez",
                    drops == 0 ? ExpectationStatus.Good : drops == 1 ? ExpectationStatus.Warning : ExpectationStatus.Bad,
                    "Bağlantı bir kez koptu.", "Bağlantı sık kopuyor. Wi-Fi kartı, sürücüsü veya modem sorunlu olabilir.",
                    "Telefonunuzun paylaştığı ağda da deneyin. Orada da kopuyorsa sorun bilgisayardadır."),
            AtLeast(code, "Wi-Fi sinyali", Sample(a, "Sinyal"), WifiRunTest.GoodSignal, WifiRunTest.WeakSignal, "0", "",
                "Sinyal zayıf.", "Sinyal çok zayıf. Bağlantı yavaşlar ve kopar.",
                closer + " Yakında da zayıfsa bilgisayarın anteni sorunlu olabilir.", prefix: "%"),
            AtLeast(code, "Bağlantı hızı", Sample(a, "Bağlantı Hızı"), WifiRunTest.GoodLink, WifiRunTest.SlowLink, "0", " Mbps",
                "Bilgisayar ile modem arasındaki hız düşük. 2,4 GHz ağda bu beklenir.", "Bilgisayar ile modem arasındaki hız çok düşük.",
                "Varsa 5 GHz ağa bağlanın. " + closer)
        };

        double good = WifiRunTest.GoodLatency(internet), bad = WifiRunTest.BadLatency(internet);
        string expected = $"En çok {good:0} ms, kayıp en çok %{WifiRunTest.GoodLossPercent:0}";
        if (Sample(a, internet ? "İnternet Yanıtı" : "Modem Yanıtı") is { } ms && loss is { } lost)
            rows.Add(Row(code, who, expected, lost > 0 ? $"{ms:0} ms, kayıp %{lost:0.#}" : $"{ms:0} ms, kayıp yok",
                ms > bad || lost > WifiRunTest.BadLossPercent ? ExpectationStatus.Bad
                    : ms > good || lost > WifiRunTest.GoodLossPercent ? ExpectationStatus.Warning : ExpectationStatus.Good,
                "Yanıtlar biraz geç geliyor ya da kayboluyor.", "Yanıtlar çok geç geliyor ya da kayboluyor. Görüntülü görüşme ve oyun takılır.",
                "Başka cihazların indirmesini durdurup tekrarlayın. " + closer));
        else
            rows.Add(new(code, who, expected, a is null ? NotMeasured : "Modem yanıt vermedi", ExpectationStatus.Unknown));

        if (Sample(a, "İnternet Hızı") is { } net)
            rows.Add(AtLeast(code, "İnternet hızı", net, WifiRunTest.GoodInternet, WifiRunTest.SlowInternet, "0.#", " Mbps",
                "İnternet biraz yavaş.", "İnternet çok yavaş.",
                "Bu hız internet paketinize de bağlıdır. Aynı ağda telefonunuz hızlıysa sorun bilgisayardadır."));
        return rows;
    }

    private static List<ExpectedResultRow> BatteryRun(DiagnosticAttempt? a)
    {
        const string label = "Pil süresi", expected = "En az 3 saat", dropLabel = "Ani şarj düşüşü", dropExpected = "Olmamalı";
        if (Sample(a, "Pil Süresi") is not { } minutes)
            return [new("B2", label, expected, NotMeasured, ExpectationStatus.Unknown), new("B2", dropLabel, dropExpected, NotMeasured, ExpectationStatus.Unknown)];
        var status = minutes >= BatteryRunTest.GoodMinutes ? ExpectationStatus.Good
            : minutes >= BatteryRunTest.BadMinutes ? ExpectationStatus.Warning : ExpectationStatus.Bad;
        string asNew = Sample(a, "Yeni Pille Süre") is { } fresh ? $" Pil yeni olsaydı yaklaşık {BatteryRunTest.FormatMinutes(fresh)} dayanırdı." : "";
        double drop = Sample(a, "Ani Düşüş") ?? 0;
        return
        [
            Row("B2", label, expected, "Yaklaşık " + BatteryRunTest.FormatMinutes(minutes), status,
                "Dolu pil bu kullanımda 3 saati doldurmuyor." + asNew, "Dolu pil bu kullanımda bir saat bile dayanmıyor." + asNew,
                "Oyun veya video gibi ağır işler süreyi kısaltır. Hafif kullanımda da kısaysa pil değişim ücretini fiyattan düşün.")
                with { Value = minutes, Limit = BatteryRunTest.GoodMinutes },
            Row("B2", dropLabel, dropExpected, drop > 0 ? $"%{drop:0} düştü" : "Yok", drop > 0 ? ExpectationStatus.Bad : ExpectationStatus.Good, "",
                "Şarj bir anda düştü. Pil hücreleri zayıflamış, bilgisayar şarj varken kapanabilir.",
                "Pil değişim ücretini fiyattan düşün.")
        ];
    }

    private static ExpectedResultRow DiskSpeed(DiagnosticAttempt? a) =>
        AtLeast("D2", "Disk okuma hızı", a?.Benchmarks.FirstOrDefault()?.Median, DiskGood, DiskBad, "N0", " MiB/sn",
            "Bu hız SSD için düşük. Disk eski tip (HDD) ise normaldir.",
            "Disk çok yavaş. Bilgisayar geç açılır ve programlar takılır.",
            "Açık programları kapatıp tekrarlayın. HDD varsa SSD takmak bilgisayarı belirgin hızlandırır.",
            expectedNote: " (SSD için)");

    private static ExpectedResultRow MemoryErrors(string code, string label, DiagnosticAttempt? a) =>
        Count(code, label, SumSamples(a), a, ExpectationStatus.Bad,
            "Belleğe yazılan veri geri doğru okunamadı. RAM arızalı olabilir; donma ve mavi ekran yapar.",
            "Kapsamlı bir RAM testi yapın. Birden fazla modül varsa tek tek deneyin.");

    private static ExpectedResultRow MemorySpeed(DiagnosticAttempt? a, string label, string series, double good, double bad) =>
        AtLeast("R1", label, Median(a, series), good, bad, "0.0", " GiB/sn",
            "Bellek biraz yavaş. RAM tek modülle çalışıyor olabilir.",
            "Bellek çok yavaş. RAM düşük hızda çalışıyor ya da sistem çok meşgul olabilir.",
            "Açık programları kapatıp tekrarlayın. RAM'in takılı modül sayısına ve hızına bakın.");

    private static ExpectedResultRow FreeSpace(DiagnosticAttempt? a)
    {
        const string label = "Boş disk alanı", expected = "En az %15 boş";
        if (Sample(a, "Boş Alan") is not { } free || Sample(a, "Toplam Alan") is not { } total || total <= 0)
            return new("D1", label, expected, NotMeasured, ExpectationStatus.Unknown);
        double percent = 100 * free / total;
        var status = percent >= 15 ? ExpectationStatus.Good : percent >= 5 ? ExpectationStatus.Warning : ExpectationStatus.Bad;
        return Row("D1", label, expected, $"%{percent:0.#} ({free:0.0} / {total:0} GB)", status,
            "Disk dolmak üzere. Güncellemeler kurulamayabilir ve bilgisayar yavaşlar. Bu bir arıza değildir.",
            "Diskte neredeyse yer kalmamış. Windows takılabilir ve güncelleme alamaz. Bu bir arıza değildir.",
            "Kullanmadığınız programları silin, Depolama ayarlarından geçici dosyaları temizleyin.") with { Value = percent, Limit = 15 };
    }

    private static ExpectedResultRow RenderedColors(DiagnosticAttempt? a)
    {
        const string label = "Çizilen renkler", expected = "Yanlış piksel olmamalı";
        if (Sample(a, "Denetlenen Piksel") is not { } total || Sample(a, "Yanlış Piksel") is not { } wrong)
            return new("G1", label, expected, NotMeasured, ExpectationStatus.Unknown);
        bool bad = wrong > total * .001;
        return new("G1", label, expected, $"{total:N0} pikselde {wrong:N0} yanlış", bad ? ExpectationStatus.Bad : ExpectationStatus.Good,
            bad ? "Ekran kartı bazı renkleri yanlış üretiyor." : null,
            bad ? "Grafik sürücüsünü yeniden kurup testi tekrarlayın. Sürerse ekran kartı arızalı olabilir." : null);
    }

    private static double? Median(DiagnosticAttempt? a, string series) =>
        a?.Benchmarks.FirstOrDefault(b => b.Name == series && b.Samples.Length > 0)?.Median;

    private static ExpectedResultRow FrameRate(DiagnosticAttempt? a)
    {
        const string label = "Görüntü akıcılığı", fix = "Grafik sürücüsünü güncelleyin ve testi tekrarlayın.";
        double target = a?.RefreshRateHz is > 0 and var hz ? hz * .75 : 45;
        var expected = $"En az {target:0} kare/sn, bozulma yok";
        if (a is null) return new("G1", label, "Ekran hızının en az %75'i, bozulma yok", NotMeasured, ExpectationStatus.Unknown);
        var fps = Sample(a, "Hafif Sahne Akıcılığı");
        var measured = fps.HasValue ? $"{fps:0} kare/sn" : "Hız ölçülemedi";
        if (a.Outcome == FindingOutcome.Issue && RenderedColors(a).Status != ExpectationStatus.Bad)
            return new("G1", label, expected, measured + ", bozulma var", ExpectationStatus.Bad,
                "Görüntüde bozulma veya titreme bildirildi. Ekran kartı, kablo ya da sürücü sorunu olabilir.",
                "Sürücüyü güncelleyip harici ekranla deneyin. Bozulma iki ekranda da varsa ekran kartı arızalı olabilir.");
        if (fps is null) return new("G1", label, expected, measured, ExpectationStatus.Unknown);
        if (fps >= target) return new("G1", label, expected, measured, ExpectationStatus.Good, Value: fps, Limit: target);
        return new("G1", label, expected, measured, fps < 20 ? ExpectationStatus.Bad : ExpectationStatus.Warning,
            "Basit bir sahne bile akıcı çizilemiyor. Sürücü eksik ya da ekran kartı zorlanıyor olabilir.", fix, fps, target);
    }

    private static List<ExpectedResultRow> Screen(DiagnosticAttempt? a)
    {
        int shown = a is null ? 0 : a.ShownColors.Except(a.SkippedColors).Count();
        int points = a?.DisplayPointFindings.Count ?? 0;
        return
        [
            new("E1", "Ölü piksel veya leke", "0 nokta", a is null ? NotMeasured : $"{points} nokta",
                a is null ? ExpectationStatus.Unknown : points > 0 ? ExpectationStatus.Bad
                    : shown == 0 ? ExpectationStatus.Unknown : ExpectationStatus.Good,
                points > 0 ? "Ekranda kusurlu nokta işaretlendi. Ölü piksel onarılamaz, ancak panel değişir." : null,
                points > 0 ? "Noktanın toz olmadığını silerek kontrol edin. Kalıcıysa fiyata yansıtın." : null),
            new("E1", "İncelenen renk", "5 rengin tamamı", a is null ? NotMeasured : $"{shown} / 5",
                a is null || shown == 0 ? ExpectationStatus.Unknown : shown < 5 ? ExpectationStatus.Warning : ExpectationStatus.Good,
                shown is > 0 and < 5 ? "Bazı renkler atlandı. Kusur gözden kaçmış olabilir." : null,
                shown is > 0 and < 5 ? "Testi beş renkle yeniden yapın." : null)
        ];
    }

    private static ExpectedResultRow Keyboard(DiagnosticAttempt? a)
    {
        const string label = "Çalışan tuş", expected = "Denenen tüm tuşlar basılıp bırakılmalı";
        if (a is null || a.TimeSeriesSamples.Count == 0) return new("K1", label, expected, NotMeasured, ExpectationStatus.Unknown);
        int total = a.TimeSeriesSamples.Count;
        int good = a.TimeSeriesSamples.Count(s => s.Value >= 1);
        var stuck = a.TimeSeriesSamples.Where(s => s.Value is > 0 and < 1).Select(s => s.MetricName).ToList();
        string Names(Func<TimeSeriesSample, bool> pick) =>
            string.Join(", ", a.TimeSeriesSamples.Where(pick).Select(s => Regex.Replace(s.MetricName, @"^Tuş \[(.+)\]$", "$1")));
        var dead = Names(s => s.Value == 0);
        var bouncing = Names(s => s.Value is > 0 and < 1 && s.MissingSampleReason == "Çift basıyor");
        if (dead.Length > 0 || bouncing.Length > 0)
        {
            var held = Names(s => s.Value is > 0 and < 1 && s.MissingSampleReason != "Çift basıyor");
            return new("K1", label, expected, $"{good} / {total}", ExpectationStatus.Bad,
                string.Join(" ", new[]
                {
                    dead.Length > 0 ? $"Çalışmayan tuş: {dead}." : "",
                    bouncing.Length > 0 ? $"Bir basışta iki kez yazan tuş: {bouncing}." : "",
                    held.Length > 0 ? $"Takılı kalan tuş: {held}." : ""
                }.Where(t => t.Length > 0)),
                "Tuşun altını temizleyip tekrar deneyin. Düzelmezse klavye değişim ücretini fiyattan düşün.");
        }
        int skipped = total - good - stuck.Count;
        if (stuck.Count > 0)
            return new("K1", label, expected, $"{good} / {total}", ExpectationStatus.Bad,
                $"Takılı kalan veya algılanmayan tuş var: {string.Join(", ", stuck)}.",
                "Tuşun altını temizleyip tekrar deneyin. Düzelmezse klavye değişimi gerekir.");
        return new("K1", label, expected, $"{good} / {total}", skipped > 0 ? ExpectationStatus.Warning : ExpectationStatus.Good,
            skipped > 0 ? $"{skipped} tuş denenmedi. Bu tuşlar bozuk olabilir ya da atlanmıştır." : null,
            skipped > 0 ? "Eksik tuşlara basarak testi tekrarlayın." : null);
    }

    private static ExpectedResultRow KeyboardSpeed(DiagnosticAttempt? a) =>
        AtLeast("K1", "Klavye hızı (yaklaşık)",
            Regex.Match(a?.MeasuredValueSummary ?? "", @"Klavye hızı: ~(\d+) Hz") is { Success: true } m ? double.Parse(m.Groups[1].Value) : null,
            100, 40, "0", " Hz",
            "Tuşlar çok az gecikmeli algılanır. Yazı yazarken fark edilmez, hızlı oyunlarda hissedilebilir.",
            "Tuşlar geç algılanıyor.",
            "Testi daha hızlı basarak tekrarlayın. Kablosuz klavyede pili kontrol edin.");

    /// <summary>Üç kart boyu kaydırmanın ortalaması; elle ölçüldüğü için 50'ye yuvarlanır.</summary>
    private static ExpectedResultRow MouseDpi(DiagnosticAttempt? a)
    {
        var trials = a?.TimeSeriesSamples.Where(s => s.MetricName.StartsWith("DPI Deneme") && s.Value > 0).Select(s => s.Value!.Value).ToList() ?? [];
        return AtLeast("K3", "Fare DPI değeri (yaklaşık)", trials.Count == 0 ? null : Math.Max(50, Math.Round(trials.Average() / 50) * 50),
            400, 200, "0", " DPI",
            "İmleç yavaş ilerler, fareyi daha çok kaydırmanız gerekir. Bu bir arıza değildir.",
            "Fare hareketi çok az algılıyor.",
            "Farenin altındaki DPI düğmesine basıp tekrar ölçün. Düğme yoksa sensörü silin ve mat bir yüzeyde deneyin.");
    }

    private static List<ExpectedResultRow> Mouse(DiagnosticAttempt? a)
    {
        var text = a?.MeasuredValueSummary ?? "";
        var buttons = Regex.Match(text, @"Sol/Sağ/Tekerlek: (\S)/(\S)/(\S)");
        // "Algılanmayan" kullanıcının deneyip bildirdiği arızadır; işaretsiz ama bildirilmemiş tuş ise denenmemiş olabilir.
        var faults = Regex.Match(text, "Algılanmayan: ([^•]+)") is { Success: true } f
            ? f.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries) : [];
        var missing = new[] { "sol tuş", "sağ tuş", "tekerlek" }
            .Where((_, i) => buttons.Success && buttons.Groups[i + 1].Value != "✓").ToList();
        bool broken = missing.Any(faults.Contains);
        var clicks = Regex.Match(text, @"Çift Tıklama: (\d)/3") is { Success: true } c ? int.Parse(c.Groups[1].Value) : (int?)null;
        return
        [
            new("K3", "Tuşlar ve tekerlek", "Sol, sağ ve tekerlek çalışmalı",
                !buttons.Success ? NotMeasured : missing.Count == 0 ? "Üçü de çalışıyor" : $"Algılanmayan: {string.Join(", ", missing)}",
                !buttons.Success ? ExpectationStatus.Unknown : missing.Count == 0 ? ExpectationStatus.Good
                    : broken ? ExpectationStatus.Bad : ExpectationStatus.Warning,
                missing.Count == 0 ? null : broken ? "Denediniz ama bilgisayara sinyal gelmedi." : "Denenmemiş ya da arızalı olabilir.",
                missing.Count > 0 ? "Fareyi başka bir USB girişine takıp testi tekrarlayın. Kablosuzsa pilini değiştirin. Sonuç aynıysa fare arızalıdır." : null),
            new("K3", "Kaydırma ve çift tıklama", "3 denemenin 3'ü algılanmalı",
                clicks is null ? NotMeasured : $"{clicks} / 3",
                clicks switch { null => ExpectationStatus.Unknown, 3 => ExpectationStatus.Good, 0 => ExpectationStatus.Bad, _ => ExpectationStatus.Warning },
                clicks is null or 3 ? null : faults.Contains("hareket") ? "İmleç soldan sağa sorunsuz ilerlemedi." : "Çift tıklamaların bir kısmı algılanmadı.",
                clicks is null or 3 ? null : faults.Contains("hareket") ? "Farenin altındaki sensörü silin ve mat bir yüzeyde deneyin."
                    : "Testi tekrarlayın. Yine olmuyorsa sol düğme yıpranmış olabilir."),
            AtLeast("K3", "Fare bildirim hızı", Sample(a, "Bildirim Hızı"), 100, 50, "0", " Hz",
                "Fare imleci biraz gecikebilir. Dokunmatik yüzeyde ve kablosuz farede normal olabilir.",
                "İmleç takılarak hareket edebilir. Fareyi yavaş gezdirmek de düşük sonuç verir.",
                "Fareyi hızlıca gezdirip tekrar ölçün. Kablosuz farede pili kontrol edin."),
            MouseDpi(a)
        ];
    }

    /// <summary>Kayıtlı ses denemesindeki mikrofon düzeyi; ölçülmediyse null.</summary>
    public static double? MicrophonePeak(DiagnosticAttempt? a) =>
        Regex.Match(a?.MeasuredValueSummary ?? "", @"tepe seviyesi %([\d.,]+)") is { Success: true } m ? FirstNumber(m.Groups[1].Value) : null;

    /// <summary>Kayıtlı ses denemesindeki hoparlör cevabı ve varsa sorunlu taraf; denenmediyse null.</summary>
    public static (bool? Clean, string? Problem) SpeakerAnswer(DiagnosticAttempt? a)
    {
        var text = a?.MeasuredValueSummary ?? "";
        if (text.StartsWith("Ses net")) return (true, null);
        return text.StartsWith("Ses bozuk")
            ? (false, Regex.Match(text, @"^Ses bozuk veya yok \(([^)]+)\)") is { Success: true } d ? d.Groups[1].Value : null) : (null, null);
    }

    private static List<ExpectedResultRow> Audio(DiagnosticAttempt? a)
    {
        var text = a?.MeasuredValueSummary ?? "";
        var speaker = text.StartsWith("Ses net") ? ExpectationStatus.Good
            : text.StartsWith("Ses bozuk") ? ExpectationStatus.Bad : ExpectationStatus.Unknown;
        double? peak = MicrophonePeak(a);
        return
        [
            new("M1", "Hoparlör", "Ses net duyulmalı",
                speaker switch { ExpectationStatus.Good => "Net", ExpectationStatus.Bad => "Bozuk veya yok", _ => NotMeasured }, speaker,
                speaker == ExpectationStatus.Bad ? "Hoparlörden ses gelmiyor ya da cızırtılı geliyor."
                    + (Regex.Match(text, @"^Ses bozuk veya yok \(([^)]+)\)") is { Success: true } d ? $" Sorunlu olan: {d.Groups[1].Value}." : "") : null,
                speaker == ExpectationStatus.Bad ? "Ses düzeyini ve çıkış aygıtını kontrol edin. Kulaklıkta ses varsa hoparlör arızalıdır." : null),
            AtLeast("M1", "Mikrofon seviyesi", peak, MicrophoneGood, MicrophoneBad, "0.#", "",
                "Mikrofon çok az ses alıyor.", "Mikrofon ses almıyor. Kapalı ya da arızalı olabilir.",
                "Ölçüm sırasında mikrofona yakın konuşun. Klavyedeki mikrofon kapatma tuşunu ve Windows ses düzeyini kontrol edin.", prefix: "%")
        ];
    }

    private static ExpectedResultRow AtLeast(string code, string label, double? value, double good, double bad, string format,
        string unit, string weak, string failing, string advice, string prefix = "", string expectedNote = "")
    {
        var expected = $"En az {prefix}{good.ToString(format)}{unit}{expectedNote}";
        if (value is not { } v || !double.IsFinite(v)) return new(code, label, expected, NotMeasured, ExpectationStatus.Unknown);
        var status = v >= good ? ExpectationStatus.Good : v >= bad ? ExpectationStatus.Warning : ExpectationStatus.Bad;
        return Row(code, label, expected, $"{prefix}{v.ToString(format)}{unit}", status, weak, failing, advice) with { Value = v, Limit = good };
    }

    private static ExpectedResultRow AtMost(string code, string label, double? value, double good, double bad, string format,
        string unit, string weak, string failing, string advice, string prefix = "")
    {
        var expected = $"En fazla {prefix}{good.ToString(format)}{unit}";
        if (value is not { } v || !double.IsFinite(v)) return new(code, label, expected, NotMeasured, ExpectationStatus.Unknown);
        var status = v <= good ? ExpectationStatus.Good : v < bad ? ExpectationStatus.Warning : ExpectationStatus.Bad;
        return Row(code, label, expected, $"{prefix}{v.ToString(format)}{unit}", status, weak, failing, advice) with { Value = v, Limit = good, LowerIsBetter = true };
    }

    private static ExpectedResultRow Row(string code, string label, string expected, string measured,
        ExpectationStatus status, string weak, string failing, string advice) =>
        new(code, label, expected, measured, status,
            status switch { ExpectationStatus.Warning => weak, ExpectationStatus.Bad => failing, _ => null },
            status is ExpectationStatus.Warning or ExpectationStatus.Bad ? advice : null);

    private static ExpectedResultRow Count(string code, string label, double? value, DiagnosticAttempt? a,
        ExpectationStatus whenPresent, string problem, string advice)
    {
        if (a is null || value is null) return new(code, label, "0", NotMeasured, ExpectationStatus.Unknown);
        return value > 0
            ? new(code, label, "0", $"{value:N0}", whenPresent, problem, advice)
            : new(code, label, "0", "0", ExpectationStatus.Good);
    }

    private static ExpectedResultRow Classified(string code, string label, string expected, DiagnosticAttempt? a,
        string problem, string advice, string goodText = "Çalışıyor")
    {
        var status = a?.Outcome switch
        {
            FindingOutcome.Pass => ExpectationStatus.Good,
            FindingOutcome.Issue => ExpectationStatus.Bad,
            FindingOutcome.Warning or FindingOutcome.ObservationNoted => ExpectationStatus.Warning,
            _ => ExpectationStatus.Unknown
        };
        bool off = status is ExpectationStatus.Bad or ExpectationStatus.Warning;
        return new(code, label, expected,
            status == ExpectationStatus.Good ? goodText : off ? "Sorun var" : NotMeasured,
            status, off ? problem : null, off ? advice : null);
    }

    private static double? Sample(DiagnosticAttempt? a, string metric) =>
        a?.TimeSeriesSamples.LastOrDefault(s => s.MetricName == metric)?.Value;

    private static double? SumSamples(DiagnosticAttempt? a) =>
        a is null || a.TimeSeriesSamples.All(s => s.Value is null) ? null : a.TimeSeriesSamples.Sum(s => s.Value ?? 0);

    private static string After(string? text, string marker)
    {
        int at = text?.IndexOf(marker, StringComparison.Ordinal) ?? -1;
        return at < 0 ? "" : text![(at + marker.Length)..].Trim().TrimEnd('.') + ".";
    }

    private static double? FirstNumber(string text)
    {
        var match = Regex.Match(text, @"\d+(?:[.,]\d+)?");
        return match.Success && double.TryParse(match.Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : null;
    }
}
