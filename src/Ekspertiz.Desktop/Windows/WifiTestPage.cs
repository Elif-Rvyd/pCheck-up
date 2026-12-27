using Ekspertiz.Application.Services;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Ekspertiz.Hardware.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Bağlı olunan Wi-Fi'ı izleyen test: sinyal, bağlantı hızı, kopma, yanıt süresi ve istenirse internet hızı.</summary>
public sealed class WifiTestPage : TestPage
{
    private static readonly Color Ink = Theme.Ink, Muted = Theme.Muted, Good = Theme.Good,
        Warn = Theme.Warn, Line = Theme.Line, Inner = Theme.Inner;
    private const double PlotWidth = 1000, PlotHeight = 110;

    private readonly InspectionCoordinator _coordinator;
    private readonly Action _onSaved;
    private readonly HardwareDevice _device;
    private readonly ContentControl _stage = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly CancellationTokenSource _closing = new();
    private int _seconds = 60;
    private bool _internet = AppPermissions.IsGranted(AppPermissions.Internet), _running;

    public WifiTestPage(InspectionCoordinator coordinator, Action onSaved, HardwareDevice device)
    {
        _coordinator = coordinator;
        _onSaved = onSaved;
        _device = device;
        Title = "pCheck-up  /  Wi-Fi testi";

        var back = CreateButton("Parçaya dön", false);
        back.Click += (_, _) => Close();
        Content = new ScrollViewer
        {
            RequestedTheme = ElementTheme.Light,
            Background = Theme.Brush(Theme.Background),
            Content = new StackPanel { Padding = new Thickness(16, 16, 16, 80), Spacing = 14, Children = { Theme.Header("Wi-Fi testi", "Sinyali, bağlantı hızını ve kopmaları ölçer. Ağ adınız okunmaz ve kaydedilmez.", back), _stage } }
        };
        Closed += () => _closing.Cancel();
        ShowPreparation(null);
    }

    public override string? LeaveWarning => _running ? "Wi-Fi testi sürüyor. Çıkarsanız test yarıda kalır ve sonuç kaydedilmez." : null;

    private void ShowPreparation(string? message)
    {
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20 };
        foreach (var (seconds, text) in new[] { (60, "1 dakika"), (300, "5 dakika") })
        {
            var option = new RadioButton { Content = text, GroupName = "sure", IsChecked = seconds == _seconds };
            option.Checked += (_, _) => _seconds = seconds;
            options.Children.Add(option);
        }
        var internet = new CheckBox { Content = "İnternet hızını da ölç", IsChecked = _internet };
        internet.Click += (_, _) => _internet = internet.IsChecked == true;
        var start = CreateButton("Testi başlat", true);
        start.Click += async (_, _) => await RunAsync();

        var stack = new StackPanel { Spacing = 14 };
        if (message is not null)
        {
            stack.Children.Add(ExpectedResultsPanel.Text(message, 14, true, Warn));
            var settings = CreateButton("Wi-Fi ayarını aç", false);
            settings.Click += async (_, _) => await global::Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:network-wifi"));
            stack.Children.Add(settings);
        }
        stack.Children.Add(ExpectedResultsPanel.Text("Başlamadan önce", 16.5, true));
        stack.Children.Add(ExpectedResultsPanel.Text("Bilgisayarı bir Wi-Fi ağına bağlayın ve modeme yakın durun. Uzakta zayıf sinyal normaldir.", 13.5, false));
        stack.Children.Add(ExpectedResultsPanel.Text("Ne kadar izlensin? Arada bir kopan bağlantıyı uzun test yakalar.", 13.5, false));
        stack.Children.Add(options);
        stack.Children.Add(new StackPanel
        {
            Spacing = 2,
            Children =
            {
                internet,
                ExpectedResultsPanel.Text("Cloudflare hız sunucusundan en çok 50 MB indirir. Sunucu yalnızca internet adresinizi görür. İşaretlemezseniz test yerel ağda kalır.", 13, false, Muted)
            }
        });
        stack.Children.Add(start);
        _stage.Content = Card(stack);
    }

    private async Task RunAsync()
    {
        using var reader = WifiReader.Open();
        if (reader is null) { ShowPreparation("Wi-Fi kartı bulunamadı veya kapalı."); return; }
        if (!reader.Read().Connected) { ShowPreparation("Bilgisayar bir Wi-Fi ağına bağlı değil. Önce bağlanın."); return; }

        var status = ExpectedResultsPanel.Text("Hazırlanıyor…", 13.5, false);
        var bar = new ProgressBar { Height = 6, Maximum = _seconds, Foreground = new SolidColorBrush(Good) };
        TextBlock Value() => ExpectedResultsPanel.Text("–", 18, true);
        TextBlock signal = Value(), link = Value(), drops = Value(), answer = Value();
        var facts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 36 };
        foreach (var (caption, value) in new[] { ("Sinyal", signal), ("Bağlantı hızı", link), ("Kopma", drops), ("Yanıt süresi", answer) })
            facts.Children.Add(new StackPanel { Children = { ExpectedResultsPanel.Text(caption, 12, false), value } });
        var plot = new Canvas { Width = PlotWidth, Height = PlotHeight };
        _stage.Content = Card(new StackPanel
        {
            Spacing = 14,
            Children = { bar, status, facts, PlotCard(plot) }
        });

        var test = new WifiRunTest();
        var startedAt = DateTimeOffset.UtcNow;
        _running = true;
        try
        {
            var (modem, local) = reader.Addresses();
            var probe = await WifiProbe.CreateAsync(modem, local, _internet, _closing.Token);
            test.Target = probe.Target;
            using var tick = new PeriodicTimer(TimeSpan.FromSeconds(1));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                var reading = reader.Read();
                test.Add(reading);
                if (reading.Connected && probe.Target != WifiProbeTarget.None)
                {
                    var ms = await probe.MeasureAsync(_closing.Token);
                    // Ölçüm sırasında kopan bağlantı kopma olarak sayılır, kayıp olarak değil.
                    if (ms is not null || reader.Read().Connected) test.AddProbe(ms);
                }
                double elapsed = Math.Min(_seconds, clock.Elapsed.TotalSeconds);
                bar.Value = elapsed;
                status.Text = reading.Connected ? $"Bağlantı izleniyor, {Math.Ceiling(_seconds - elapsed):0} saniye kaldı." : "Bağlantı koptu, geri gelmesi bekleniyor.";
                signal.Text = reading.SignalDbm is { } dbm ? $"%{WifiRunTest.SignalPercent(dbm):0}" : "–";
                link.Text = reading.LinkMbps is { } speed ? $"{speed:0} Mbps" : "–";
                drops.Text = test.Drops.ToString();
                answer.Text = test.Latency is { } latency ? $"{latency:0} ms" : probe.Target == WifiProbeTarget.None ? "Modem yanıt vermiyor" : "–";
                Draw(plot, test.Readings, _seconds);
                if (clock.Elapsed.TotalSeconds >= _seconds) break;
            } while (await tick.WaitForNextTickAsync(_closing.Token));

            if (!test.HasResult) { ShowPreparation("Bağlantı yeterince açık kalmadığı için ölçüm tamamlanamadı."); return; }
            string? note = null;
            if (_internet)
            {
                status.Text = "İnternet hızı ölçülüyor…";
                test.InternetMbps = await probe.DownloadAsync(_closing.Token);
                if (test.InternetMbps is null) note = "İnternet hızı ölçülemedi. Hız sunucusuna ulaşılamadı.";
            }
            var attempt = await _coordinator.RecordWifiW1Async(test, _device, startedAt);
            if (_closing.IsCancellationRequested) return;
            _onSaved();
            ShowResult(attempt, test, note);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!_closing.IsCancellationRequested) ShowPreparation("Test tamamlanamadı. " + ex.Message); }
        finally { _running = false; }
    }

    private void ShowResult(DiagnosticAttempt attempt, WifiRunTest test, string? note)
    {
        var again = CreateButton("Yeniden test et", false);
        again.Click += (_, _) => ShowPreparation(null);
        var plot = new Canvas { Width = PlotWidth, Height = PlotHeight };
        Draw(plot, test.Readings, test.Count);
        var stack = new StackPanel { Spacing = 16 };
        if (note is not null) stack.Children.Add(ExpectedResultsPanel.Text(note, 14, true, Warn));
        stack.Children.Add(ExpectedResultsPanel.Build(ExpectedResultRule.Build("W1", attempt)));
        stack.Children.Add(PlotCard(plot));
        stack.Children.Add(ExpectedResultsPanel.Text(attempt.MeasuredValueSummary ?? "", 13, false, Muted));
        stack.Children.Add(again);
        _stage.Content = stack;
    }

    private static UIElement PlotCard(Canvas plot) => new Border
    {
        Background = Theme.Glass(), BorderBrush = Theme.GlassEdge(Theme.Accent), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 12, 14, 14),
        Child = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                ExpectedResultsPanel.Text("Sinyalin zamanla değişimi", 14, true),
                ExpectedResultsPanel.Text($"Üst kenar %100, alt kenar %0. Kesikli çizgi iyi sinyal sınırıdır (%{WifiRunTest.GoodSignal:0}). Çizgideki boşluk kopmadır.", 12.5, false, Muted),
                new Viewbox { Child = plot, Stretch = Stretch.Fill, Height = PlotHeight }
            }
        }
    };

    private static void Draw(Canvas plot, IReadOnlyList<WifiReading> readings, int expected)
    {
        plot.Children.Clear();
        double y0 = PlotHeight * (1 - WifiRunTest.GoodSignal / 100);
        plot.Children.Add(new Microsoft.UI.Xaml.Shapes.Line
        {
            X1 = 0, X2 = PlotWidth, Y1 = y0, Y2 = y0, StrokeThickness = 1.5,
            Stroke = new SolidColorBrush(Muted), StrokeDashArray = new DoubleCollection { 4, 4 }
        });
        plot.Children.Add(new Microsoft.UI.Xaml.Shapes.Line { X1 = 0, X2 = PlotWidth, Y1 = PlotHeight, Y2 = PlotHeight, StrokeThickness = 1, Stroke = new SolidColorBrush(Line) });
        double step = PlotWidth / Math.Max(1, Math.Max(expected, readings.Count) - 1);
        PointCollection? points = null;
        for (int i = 0; i < readings.Count; i++)
        {
            if (readings[i] is not { Connected: true, SignalDbm: { } dbm }) { points = null; continue; }
            if (points is null)
            {
                points = new PointCollection();
                plot.Children.Add(new Polyline { Points = points, Stroke = new SolidColorBrush(Good), StrokeThickness = 2.5, StrokeLineJoin = PenLineJoin.Round });
            }
            points.Add(new Point(i * step, PlotHeight * (1 - WifiRunTest.SignalPercent(dbm) / 100)));
        }
        AutomationProperties.SetName(plot, "Sinyal grafiği");
    }

    private static Button CreateButton(string text, bool primary) => Theme.Button(text, primary);

    private static Border Card(UIElement child) => Theme.Card(child);
}
