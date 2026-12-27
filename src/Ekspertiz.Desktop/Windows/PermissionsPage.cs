using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Ekspertiz.Desktop.Windows;

/// <summary>
/// İlk açılışta bir kez, sonra menüden açılan izinler sayfası. Uygulamanın gerçekten kullandığı her erişim burada yazar;
/// yeni bir test yeni bir şeye erişirse bu listeye de eklenmelidir.
/// </summary>
public sealed class PermissionsPage : TestPage
{
    private sealed record Access(string Glyph, string Name, string Reason, string State, bool? On = null, string? Action = null, Action? Run = null);

    private static readonly Access[] Automatic =
    [
        new("\uE9D9", "İşlemci ve ekran kartını çalıştırma", "Isınma ve hız testlerinde bilgisayarı kısa süre zorlar.", "Testi siz başlatırsınız"),
        new("\uE74E", "Rapor kaydetme", "PDF raporu yalnızca seçtiğiniz klasöre yazar.", "Yeri siz seçersiniz"),
        new("\uE950", "Donanım bilgisi", "İşlemci, bellek, ekran ve diğer parçaların adını ve durumunu okur.", "Yalnızca okur"),
        new("\uE9F9", "Windows hata kayıtları", "Donanım hatalarını ve ani kapanmaları sayar.", "Yalnızca okur"),
        new("\uE83F", "Pil durumu", "Şarjı, tüketimi ve pilin ne kadar yıprandığını okur.", "Yalnızca okur"),
        new("\uE9CA", "Sıcaklık ve fan", "Windows'un izin verdiği sıcaklık ve fan sensörlerini okur.", "Yalnızca okur"),
        new("\uE701", "Wi-Fi durumu", "Sinyali ve bağlantı hızını okur. Ağ adınızı okumaz.", "Yalnızca okur"),
        new("\uE702", "Bluetooth ve USB", "Bağlantı noktalarının çalışıp çalışmadığına bakar.", "Yalnızca okur"),
        new("\uE765", "Klavye ve fare", "Tuşları yalnızca test sayfası açıkken algılar. Yazdığınız metni saklamaz.", "Test sırasında"),
        new("\uE7F4", "Ekranı açık tutma", "Pil ve ağır grafik testi bitene kadar uykuyu erteler.", "Test sırasında"),
        new("\uE8B7", "Test kayıtları", "Sonuçları yalnızca bu bilgisayarda saklar.", "Bu bilgisayarda")
    ];

    private static readonly Access UpdateCheck =
        new("\uE895", "Yeni sürüm kontrolü", "Açılışta internetten yalnızca yeni sürüm var mı diye bakar. Bilgisayarınızın bilgisini göndermez.", "Güncellemeyi siz başlatırsınız");

    private static readonly Access Chat =
        new("\uE8BD", "Yapay zeka sohbeti", "Soru sorunca sorunuz ve test sonuçlarınız internetten yapay zekaya gönderilir. Adınız ve seri numaraları gönderilmez.", "Soruyu siz sorarsınız");

    private static readonly Access[] NeverAsked =
    [
        new("\uE707", "Konum", "Nerede olduğunuza bakmaz.", "İstenmez"),
        new("\uE716", "Kişiler ve takvim", "Rehberinizi ve randevularınızı açmaz.", "İstenmez"),
        new("\uE715", "E-posta ve mesajlar", "Yazışmalarınızı okumaz.", "İstenmez"),
        new("\uE8A5", "Belgeleriniz", "Kişisel dosyalarınızı açmaz.", "İstenmez"),
        new("\uE8D7", "Şifreler ve tarayıcı geçmişi", "Hesaplarınıza ve girdiğiniz sitelere bakmaz.", "İstenmez"),
        new("\uE928", "Parmak izi ve yüz verisi", "Windows'a giriş bilgilerinize erişmez.", "İstenmez")
    ];

    private readonly StackPanel _windows = new() { Spacing = 12 };
    private readonly TextBlock _summary = ExpectedResultsPanel.Text("", 14, true);
    private string? _shown;

    public PermissionsPage()
    {
        Title = "pCheck-up  /  İzinler";
        var done = Theme.Button("Tamam", true, (_, _) => Close());

        var figure = AssistantFigure.Logo(88);
        var intro = new StackPanel
        {
            Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                ExpectedResultsPanel.Text("İzinler", 24, true),
                ExpectedResultsPanel.Text("pCheck-up'ın bilgisayarınızda neye, neden eriştiği burada yazar. İzinleri istediğiniz zaman kapatabilirsiniz.", 14, false, Theme.Muted),
                _summary
            }
        };
        Grid.SetColumn(intro, 1);
        var top = new Grid
        {
            ColumnSpacing = 22, Children = { figure, intro },
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() }
        };

        var glass = new Border
        {
            CornerRadius = new CornerRadius(24), Padding = new Thickness(28), BorderThickness = new Thickness(1.5),
            Background = Theme.Glass(), BorderBrush = Theme.GlassEdge(Theme.Accent),
            Child = new StackPanel
            {
                Spacing = 28,
                Children =
                {
                    top,
                    Section("İzin verebilecekleriniz", "Kapalı olan izin yalnızca kendi testini etkiler, diğer testler çalışır.", _windows),
                    Section("Ayrıca izin gerekmeyenler", "Windows bunlar için izin istemez, bu yüzden düğmeleri yok. Bilmeniz için yazıyoruz.", Rows([.. Automatic, .. UpdateCard.IsEnabled ? [UpdateCheck] : Array.Empty<Access>(), .. AssistantPanel.Assistant.IsConnected ? [Chat] : Array.Empty<Access>()])),
                    Section("Hiç istemediklerimiz", "Testlerin bunlara ihtiyacı yok, bu yüzden erişmiyoruz.", Rows(NeverAsked)),
                    done
                }
            }
        };

        Content = new Grid
        {
            RequestedTheme = ElementTheme.Light, Background = Theme.Brush(Theme.Background),
            Children =
            {
                new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = new Grid { Padding = new Thickness(20, 16, 20, 84), Children = { glass } } }
            }
        };
        // Windows ayarından dönüldüğünde durumlar yenilenir.
        MainWindow.Shell.Activated += OnActivated;
        Closed += () => MainWindow.Shell.Activated -= OnActivated;
        Refresh();
    }

    private void OnActivated(object sender, WindowActivatedEventArgs e) => Refresh();

    private void Refresh()
    {
        Access Windows(string glyph, string name, string reason, string capability)
        {
            bool on = AppPermissions.IsAllowed(capability);
            return new(glyph, name, reason, on ? "Açık" : "Kapalı", on, on ? "Değiştir" : "İzin ver", () => AppPermissions.OpenSettings(capability));
        }
        Access Own(string glyph, string name, string reason, string key)
        {
            bool on = AppPermissions.IsGranted(key);
            return new(glyph, name, reason, on ? "Açık" : "Kapalı", on, on ? "Kapat" : "İzin ver", () => { AppPermissions.SetGranted(key, !on); Refresh(); });
        }
        Access[] items =
        [
            Windows("\uE720", "Mikrofon", "Ses testinde yalnızca ses düzeyini ölçer. Ses kaydedilmez.", AppPermissions.Microphone),
            Windows("\uE722", "Kamera", "Kamera testinde görüntüyü size canlı gösterir. Görüntü kaydedilmez.", AppPermissions.Camera),
            new("\uE7EF", "Yönetici izni", "Fan devrini ve işlemcinin gerçek sıcaklığını okumak için çoğu bilgisayarda gerekir. Program yeniden açılır.",
                AppPermissions.IsElevated ? "Açık" : "Kapalı", AppPermissions.IsElevated, AppPermissions.IsElevated ? null : "İzin ver", () => AppPermissions.RestartElevated()),
            Own("\uE896", "İnternet", "Wi-Fi testinde internet hızını ölçer, en çok 50 MB indirir. Kapalıysa testte siz işaretlersiniz.", AppPermissions.Internet),
            Own("\uEDA2", "Diske yazma", "Yazma hızı için 256 MB geçici dosya yazar ve hemen siler. Kapalıysa her testte sorar.", AppPermissions.DiskWrite)
        ];
        // Değişen bir şey yoksa satırlar yeniden kurulmaz; klavye odağı yerinde kalır.
        var states = string.Join(",", items.Select(i => i.On));
        if (_shown == states) return;
        _shown = states;
        _windows.Children.Clear();
        _windows.Children.Add(Rows(items));
        int on = items.Count(i => i.On == true);
        _summary.Text = on == items.Length ? "Bütün izinler açık, her test yapılabilir." : $"{items.Length} izinden {on} tanesi açık.";
        _summary.Foreground = Theme.Brush(on == items.Length ? Theme.Good : Theme.Warn);
    }

    private static StackPanel Section(string title, string note, UIElement body) => new()
    {
        Spacing = 12,
        Children = { new StackPanel { Spacing = 2, Children = { ExpectedResultsPanel.Text(title, 16, true), ExpectedResultsPanel.Text(note, 13, false, Theme.Muted) } }, body }
    };

    /// <summary>Tek kart içinde alt alta satırlar; aralarında ince çizgi vardır.</summary>
    private static Border Rows(IReadOnlyList<Access> items)
    {
        var list = new StackPanel();
        for (int i = 0; i < items.Count; i++)
        {
            if (i > 0) list.Children.Add(new Border { Height = 1, Background = Theme.Brush(Theme.Line) });
            list.Children.Add(Row(items[i]));
        }
        return new Border
        {
            Padding = new Thickness(20, 4, 20, 4), CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Child = list,
            Background = Theme.Brush(Color.FromArgb(150, 255, 255, 255)), BorderBrush = Theme.Brush(Color.FromArgb(210, 255, 255, 255))
        };
    }

    private static Grid Row(Access item)
    {
        var icon = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Background = Theme.Brush(Theme.Accent), VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = item.Glyph, FontSize = 18, Foreground = Theme.Brush(Theme.Ink) }
        };
        var text = new StackPanel
        {
            Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
            Children = { ExpectedResultsPanel.Text(item.Name, 15, true), ExpectedResultsPanel.Text(item.Reason, 13, false, Theme.Muted) }
        };
        var state = item.On switch
        {
            true => ExpectedResultsPanel.Text("✓  " + item.State, 13, true, Theme.Good),
            false => ExpectedResultsPanel.Text("✕  " + item.State, 13, true, Theme.Warn),
            _ => ExpectedResultsPanel.Text(item.State, 13, false, Theme.Muted)
        };
        state.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 1);
        Grid.SetColumn(state, 2);
        var row = new Grid
        {
            ColumnSpacing = 16, Padding = new Thickness(0, 12, 0, 12),
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto },
                // Düğmeler alt alta aynı hizada durur.
                new ColumnDefinition { Width = item.On is null ? GridLength.Auto : new GridLength(112) }
            },
            Children = { icon, text, state }
        };
        if (item.Action is not null)
        {
            var button = Theme.Button(item.Action, item.On == false, (_, _) => item.Run!());
            button.Padding = new Thickness(12, 8, 12, 8);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(button, $"{item.Name}: {item.Action}");
            Grid.SetColumn(button, 3);
            row.Children.Add(button);
        }
        return row;
    }
}
