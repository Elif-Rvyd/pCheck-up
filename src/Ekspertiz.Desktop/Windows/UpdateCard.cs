using System.Diagnostics;
using Ekspertiz.Infrastructure.Updates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Yeni sürüm çıkınca Genel bakış sayfasında görünen kart. İndirmeyi ve kurulumu kullanıcı başlatır.</summary>
internal static class UpdateCard
{
    /// <summary>Yayın adresi derlemeye Directory.Build.props içindeki UpdateUrl değerinden yazılır.</summary>
    private static readonly UpdateClient Client = new(
        BuildSetting.Read("UpdateUrl"),
        Path.Combine(Path.GetTempPath(), "EkspertizGuncelleme"));

    public static bool IsEnabled => Client.IsEnabled;

    /// <param name="canInstall">Kullanıcı o sırada test yapmıyorsa true; yapıyorsa program kapatılmaz, düğme bekler.</param>
    /// <param name="exit">Kurulum dosyaları değiştirebilsin diye programı kapatır.</param>
    public static async Task<UIElement?> BuildAsync(Func<bool> canInstall, Action exit)
    {
        if (!IsEnabled) return null;
        Client.DeleteLeftover();
        var current = typeof(UpdateCard).Assembly.GetName().Version!;
        return await Client.CheckAsync(current) is { } update ? Build(update, current, canInstall, exit) : null;
    }

    private static Border Build(UpdateInfo update, Version current, Func<bool> canInstall, Action exit)
    {
        string ready = $"Sizdeki sürüm {current.ToString(3)}, yeni sürüm {update.Version}. Test kayıtlarınız korunur.";
        var note = ExpectedResultsPanel.Text(ready, 13, false, Theme.Muted);
        var bar = new ProgressBar { Maximum = 100, Foreground = Theme.Brush(Theme.Data), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        var button = Theme.Button("Güncelle", true);
        button.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(button, "Programı güncelle");
        string? setup = null;

        void Install()
        {
            try
            {
                Process.Start(new ProcessStartInfo(setup!) { UseShellExecute = true });
                exit();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
            {
                setup = null;
                button.Content = "Yeniden dene";
                Say("Kurulum açılamadı. Yeniden deneyin.", true);
            }
        }
        void Say(string text, bool bad = false)
        {
            note.Text = text;
            note.Foreground = Theme.Brush(bad ? Theme.Bad : Theme.Muted);
        }

        button.Click += async (_, _) =>
        {
            if (setup is not null) { Install(); return; }
            button.IsEnabled = false;
            bar.Value = 0;
            bar.Visibility = Visibility.Visible;
            Say("Yeni sürüm indiriliyor…");
            try
            {
                setup = await Client.DownloadAsync(update, new Progress<int>(p =>
                {
                    if (setup is not null || button.IsEnabled) return;
                    bar.Value = p;
                    note.Text = $"Yeni sürüm indiriliyor, %{p}";
                }));
                Say("İndirme bitti. Kurulum açılınca program kapanır.");
                button.Content = "Şimdi kur";
                if (canInstall()) Install();
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or UnauthorizedAccessException)
            {
                Say("Güncelleme indirilemedi. İnternet bağlantınızı kontrol edip yeniden deneyin.", true);
                button.Content = "Yeniden dene";
            }
            finally
            {
                bar.Visibility = Visibility.Collapsed;
                button.IsEnabled = true;
            }
        };

        var icon = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Background = Theme.Brush(Theme.Accent), VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = "\uE896", FontSize = 18, Foreground = Theme.Brush(Theme.OnAccent) }
        };
        var text = new StackPanel
        {
            Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
            Children = { ExpectedResultsPanel.Text("Programı yeni sürüme güncelleyin", 16, true), note, bar }
        };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(button, 2);
        return Theme.Card(new Grid
        {
            ColumnSpacing = 16, Children = { icon, text, button },
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }
        });
    }
}
