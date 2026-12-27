using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Hoparlör dinleme testi. Hızlı test ile Ses ve kamera sayfası aynı sesleri ve aynı kuralı kullanır.</summary>
internal sealed class SpeakerCheck
{
    private readonly List<(string Problem, RadioButton Good, RadioButton Bad)> _answers = [];
    private readonly Grid _sounds = new() { ColumnSpacing = 16, RowSpacing = 8 };
    private readonly TextBlock _message = ExpectedResultsPanel.Text("", 13, true);

    public UIElement View { get; }

    public SpeakerCheck()
    {
        for (int c = 0; c < 4; c++) _sounds.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Add("Sol hoparlör", "sol hoparlör", "Soldan duydum", "Duymadım", () => SoundPlayer.Channel(true));
        Add("Sağ hoparlör", "sağ hoparlör", "Sağdan duydum", "Duymadım", () => SoundPlayer.Channel(false));
        Add("Müzik", "müzik", "Temiz", "Cızırtılı veya boğuk", SoundPlayer.Music);
        Add("Kalından inceye", "kalın ve ince sesler", "Titreme yok", "Titreme veya cızırtı var", SoundPlayer.Sweep);
        var stop = Theme.Button("Sesi durdur", false, (_, _) => SoundPlayer.Stop());
        View = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                ExpectedResultsPanel.Text("Ses düzeyini orta seviyeye getirin, kulaklığı çıkarın. Her sesi çalıp duyduğunuzu seçin.", 13, false, Theme.Muted),
                _sounds, stop, _message
            }
        };
    }

    public bool Answered => _answers.Any(a => a.Good.IsChecked == true || a.Bad.IsChecked == true);

    public string Problems => string.Join(", ", _answers.Where(a => a.Bad.IsChecked == true).Select(a => a.Problem));

    /// <summary>Tek hoparlör denenip "ses net" denmesin: sorun hemen sonuçtur, olumlu sonuç için ilk üç ses gerekir.</summary>
    public bool? Result => Problems.Length > 0 ? false : _answers.Take(3).All(a => a.Good.IsChecked == true) ? true : null;

    private void Add(string name, string problem, string good, string bad, Func<byte[]> wave)
    {
        int row = _sounds.RowDefinitions.Count;
        _sounds.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var yes = new RadioButton { Content = good, GroupName = name, IsEnabled = false };
        var no = new RadioButton { Content = bad, GroupName = name, IsEnabled = false };
        var label = ExpectedResultsPanel.Text(name, 13, false);
        label.VerticalAlignment = VerticalAlignment.Center;
        var play = Theme.Button("Çal", false, async (sender, _) =>
        {
            var button = (Button)sender;
            button.IsEnabled = false;
            var data = await Task.Run(wave);
            button.IsEnabled = true;
            if (!button.IsLoaded) return; // sayfadan çıkıldıysa ses başlamasın
            bool playing = SoundPlayer.Play(data);
            _message.Text = playing ? "" : "Ses çalınamadı. Windows'ta bir ses çıkışı seçili mi kontrol edin.";
            if (playing) yes.IsEnabled = no.IsEnabled = true;
        });
        AutomationProperties.SetName(play, name + " çal");
        var cells = new FrameworkElement[] { label, play, yes, no };
        for (int c = 0; c < cells.Length; c++)
        {
            Grid.SetRow(cells[c], row);
            Grid.SetColumn(cells[c], c);
            _sounds.Children.Add(cells[c]);
        }
        _answers.Add((problem, yes, no));
    }
}
