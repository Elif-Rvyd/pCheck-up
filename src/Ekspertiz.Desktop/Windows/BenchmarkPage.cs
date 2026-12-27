using Ekspertiz.Application.Services;
using Ekspertiz.Diagnostics.Graphics;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System.Power;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Benchmark: yalnızca hız ölçer. Disk, bellek, işlemci ve ekran kartı tek düğmeyle sırayla çalışır.</summary>
public sealed class BenchmarkPage : TestPage
{
    private const int GraphicsSeconds = 30;

    private readonly InspectionCoordinator _coordinator;
    private readonly Action _onSaved;
    private readonly StackPanel _results = new() { Spacing = 14 };
    private readonly TextBlock _status = ExpectedResultsPanel.Text("", 13.5, true);
    private readonly ProgressBar _bar = new() { Height = 6, Visibility = Visibility.Collapsed };
    private readonly CheckBox _write = new() { Content = "Disk yazma hızını da ölç (256 MB geçici dosya yazılır, sonra silinir)" };
    private readonly Button _start, _stop;
    private readonly DispatcherTimer _power = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, (TextBlock Value, ContentControl State)> _tiles = [];
    private CancellationTokenSource? _running;
    private bool _closed;

    public BenchmarkPage(InspectionCoordinator coordinator, Action onSaved)
    {
        _coordinator = coordinator;
        _onSaved = onSaved;
        Title = "pCheck-up  /  Benchmark";

        _start = Theme.Button("Hızı ölç", true, async (_, _) => await RunAsync());
        _stop = Theme.Button("Durdur", false, (_, _) => { _stop!.IsEnabled = false; _running?.Cancel(); });
        _stop.Visibility = Visibility.Collapsed;
        _write.IsChecked = AppPermissions.IsGranted(AppPermissions.DiskWrite);

        var tiles = new Grid { ColumnSpacing = 10 };
        foreach (string name in new[] { "Disk", "Bellek", "İşlemci", "Ekran kartı" })
        {
            var value = ExpectedResultsPanel.Text("–", 21, true);
            var state = new ContentControl();
            var tile = Theme.InnerBox(new StackPanel { Spacing = 5, Children = { ExpectedResultsPanel.Text(name, 13, false, Theme.Muted), value, state } });
            Grid.SetColumn(tile, tiles.ColumnDefinitions.Count);
            tiles.ColumnDefinitions.Add(new ColumnDefinition());
            tiles.Children.Add(tile);
            _tiles[name] = (value, state);
        }

        var card = Theme.Card(new StackPanel
        {
            Spacing = 14,
            Children =
            {
                tiles,
                ExpectedResultsPanel.Text("1-2 dakika sürer. Açık programları kapatın, hava çıkışlarını açık bırakın. İşlemci ve ekran kartı kısa süre tam güçte çalışır; sıcaklık sınırı aşılırsa test kendiliğinden durur.", 13.5, false),
                _write,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _start, _stop } },
                _bar, _status
            }
        });
        Content = new ScrollViewer
        {
            RequestedTheme = ElementTheme.Light,
            Background = Theme.Brush(Theme.Background),
            Content = new StackPanel
            {
                Padding = new Thickness(16, 16, 16, 84), Spacing = 14,
                Children = { Theme.Header("Benchmark", "Bilgisayarın ne kadar hızlı olduğunu ölçer."), card, _results }
            }
        };

        _power.Tick += (_, _) => ShowReadiness();
        _power.Start();
        Closed += () => { _closed = true; _power.Stop(); _running?.Cancel(); };
        ShowReadiness();
        ShowResults();
    }

    public override string? LeaveWarning => _running is null ? null : "Hız ölçümü sürüyor. Çıkarsanız durdurulur; yalnızca biten ölçümler kaydedilir.";

    private string? _outcome;

    private void ShowReadiness()
    {
        if (_running is not null) return;
        bool plugged = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent;
        _start.IsEnabled = plugged;
        _status.Text = plugged ? _outcome ?? LastRun() : "Şarj aletini takın. Bilgisayar pildeyken yavaşlar ve sonuç yanıltır.";
    }

    private string LastRun() => _coordinator.CurrentSession?.Attempts.LastOrDefault(a => a.TestCode == "İ2") is { } last
        ? $"Son ölçüm: {last.StartedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}" : "Henüz ölçüm yapılmadı.";

    private void ShowResults()
    {
        var attempts = _coordinator.CurrentSession?.Attempts ?? [];
        var rows = ExpectedResultRule.BuildPerformance(attempts, _coordinator.CurrentSession?.MissingParts);
        Fill("Disk", "Disk okuma hızı", "Disk yazma hızı");
        Fill("Bellek", "Bellek okuma hızı", "Bellek yazma hızı", "Bellek kopyalama hızı");
        Fill("İşlemci", "Tek çekirdek hızı", "Çok çekirdek verimi");
        Fill("Ekran kartı", "Grafik gücü", "Grafik yavaşlaması");

        _results.Children.Clear();
        _results.Children.Add(ExpectedResultsPanel.Build(rows));
        if (attempts.LastOrDefault(a => a.TestCode == "İ2") is { } last && BuildDetails(last) is { } details)
            _results.Children.Add(new Expander { Header = "Ölçüm ayrıntıları", Content = details,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        _results.Children.Add(ExpectedResultsPanel.BuildGuide("Benchmark neleri ölçer?", ExpectedResultRule.PerformanceCodes));

        // Kutuda parçanın ana hızı, altında o parçadaki en kötü durum yazar.
        void Fill(string tile, params string[] labels)
        {
            var own = rows.Where(r => labels.Contains(r.Label)).ToList();
            var main = own.FirstOrDefault(r => r.Label == labels[0]);
            _tiles[tile].Value.Text = main?.Value is not null ? main.Measured : "–";
            var worst = own.Max(r => r.Status);
            _tiles[tile].State.Content = worst == ExpectationStatus.Unknown ? ExpectedResultsPanel.Text("Ölçülmedi", 13, false, Theme.Muted)
                : ExpectedResultsPanel.Mark(worst, worst switch { ExpectationStatus.Good => "Yeterince hızlı", ExpectationStatus.Warning => "Biraz yavaş", _ => "Çok yavaş" });
        }
    }

    private async Task RunAsync()
    {
        if (_running is not null) return;
        using var source = _running = new CancellationTokenSource();
        var token = source.Token;
        var devices = _coordinator.CurrentSession?.Devices.Where(d => d.ConnectionStatus == DeviceConnectionStatus.Connected).ToList() ?? [];
        var memory = devices.FirstOrDefault(d => d.Category == HardwareCategory.Memory);
        var graphics = devices.FirstOrDefault(d => d.Category == HardwareCategory.Graphics);

        // Isıtmayan ölçümler önce yapılır; işlemci ve ekran kartı en sona kalır.
        var steps = new List<(string Tile, string Text, Func<Task> Run)>
        {
            ("Disk", "Disk okuma hızı ölçülüyor", () => _coordinator.RunExtendedDiskD2OrD3Async(null, false, false, cancellationToken: token))
        };
        if (_write.IsChecked == true)
            steps.Add(("Disk", "Disk yazma hızı ölçülüyor", () => _coordinator.RunExtendedDiskD2OrD3Async(null, true, true, cancellationToken: token)));
        if (memory is not null) steps.Add(("Bellek", "Bellek hızı ölçülüyor", () => _coordinator.RunDeviceCheckAsync(memory, token)));
        steps.Add(("İşlemci", "İşlemci hızı ölçülüyor", async () =>
        {
            await CoolDownAsync(token);
            await _coordinator.RunDeepComputeAndThermalGroupD02Async(12, true, new LoadSafetyPolicy(),
                liveProgress: new Progress<SynchronizedTelemetrySample>(s => Live("İşlemci hızı ölçülüyor", s.CpuTemperatureCelsius)), cancellationToken: token);
        }));
        if (graphics is not null)
            steps.Add(("Ekran kartı", "Ekran kartı hızı ölçülüyor", async () =>
            {
                await CoolDownAsync(token);
                double next = 0;
                var progress = new Progress<GpuLoadProgress>(p =>
                {
                    if (p.Seconds < next) return;
                    next = p.Seconds + .5;
                    Live($"Ekran kartı hızı ölçülüyor, {Math.Ceiling(Math.Max(0, GraphicsSeconds - p.Seconds)):0} saniye kaldı", p.Celsius);
                });
                await _coordinator.RunGpuLoadG2Async(graphics,
                    (policy, telemetry, cancel) => GpuLoadRunner.RunAsync(graphics.Model, GraphicsSeconds, policy, telemetry, progress, cancel), token);
            }));

        _start.IsEnabled = _write.IsEnabled = false;
        _stop.IsEnabled = true;
        _stop.Visibility = _bar.Visibility = Visibility.Visible;
        (_bar.Value, _bar.Maximum) = (0, steps.Count);
        foreach (var (value, state) in _tiles.Values) { value.Text = "–"; state.Content = ExpectedResultsPanel.Text("Sırada", 13, false, Theme.Muted); }
        var failures = new List<string>();
        GpuLoadPage.KeepAwake(true);
        try
        {
            for (int i = 0; i < steps.Count; i++)
            {
                _tiles[steps[i].Tile].State.Content = ExpectedResultsPanel.Text("Ölçülüyor…", 13, true);
                _status.Text = steps[i].Text + "…";
                // Bir ölçüm yapılamazsa diğerleri yine çalışır.
                try { await steps[i].Run(); }
                catch (Exception ex) when (ex is not OperationCanceledException) { failures.Add(ex.Message); }
                token.ThrowIfCancellationRequested();
                _bar.Value = i + 1;
                if (i + 1 == steps.Count || steps[i + 1].Tile != steps[i].Tile)
                    _tiles[steps[i].Tile].State.Content = ExpectedResultsPanel.Text("Bitti", 13, false, Theme.Muted);
            }
            _outcome = failures.Count == 0 ? $"Ölçüm tamamlandı, {DateTime.Now:HH:mm}." : "Bazı ölçümler yapılamadı. " + string.Join(" ", failures.Distinct());
        }
        catch (OperationCanceledException) { _outcome = "Ölçüm durduruldu. Biten ölçümler kaydedildi."; }
        finally
        {
            GpuLoadPage.KeepAwake(false);
            _running = null;
        }
        if (_closed) return;
        _onSaved();
        _stop.Visibility = _bar.Visibility = Visibility.Collapsed;
        _write.IsEnabled = true;
        ShowReadiness();
        ShowResults();

        void Live(string text, double? celsius)
        {
            if (_running == source && !token.IsCancellationRequested) _status.Text = celsius is { } c ? $"{text}. Sıcaklık {c:0} °C" : text + "…";
        }
    }

    private Task CoolDownAsync(CancellationToken token) => _coordinator.WaitForCoolDownAsync(
        new Progress<double>(now => { if (_running is not null) _status.Text = $"İşlemcinin soğuması bekleniyor, şu an {now:0} °C…"; }), token);

    private static UIElement? BuildDetails(DiagnosticAttempt attempt)
    {
        if (attempt.Benchmarks.Count == 0 || attempt.Benchmarks.Any(b => b.Samples.Length == 0)) return null;
        var summary = new StackPanel { Spacing = 10, Children = { ExpectedResultsPanel.Text(attempt.ConditionsSummary ?? "", 13, false, Theme.Muted) } };
        foreach (var series in attempt.Benchmarks)
        {
            summary.Children.Add(ExpectedResultsPanel.Text(series.Describe(), 13, false, Theme.Muted));
            var bars = new Grid { Height = 30, ColumnSpacing = 3 };
            double max = series.Samples.Max();
            foreach (double sample in series.Samples)
            {
                var bar = new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = 30 * sample / max,
                    Background = Theme.Brush(Theme.Accent), CornerRadius = new CornerRadius(4, 4, 0, 0) };
                ToolTipService.SetToolTip(bar, $"{sample:N2} {series.Unit}");
                Grid.SetColumn(bar, bars.ColumnDefinitions.Count);
                bars.ColumnDefinitions.Add(new ColumnDefinition());
                bars.Children.Add(bar);
            }
            summary.Children.Add(bars);
        }
        summary.Children.Add(ExpectedResultsPanel.Text("Her satır kendi en yüksek değerine göre ölçeklenir. İlk sayı medyan, P10–P90 ortadaki %80, MAD ise medyana göre tipik sapmadır.", 13, false, Theme.Muted));
        return summary;
    }
}
