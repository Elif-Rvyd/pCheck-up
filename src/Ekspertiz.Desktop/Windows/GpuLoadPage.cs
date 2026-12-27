using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Ekspertiz.Application.Services;
using Ekspertiz.Diagnostics.Graphics;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System.Power;
using Windows.UI;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Ağır grafik testi: kartı yük altında tutar, sonuçları doğrular, sıcaklık ve yavaşlamayı izler.</summary>
public sealed class GpuLoadPage : TestPage
{
    private static readonly Color Ink = Theme.Ink, Muted = Theme.Muted, Good = Theme.Good,
        Warn = Theme.Warn, Line = Theme.Line, Inner = Theme.Inner;

    private readonly InspectionCoordinator _coordinator;
    private readonly Action _onSaved;
    private readonly HardwareDevice _device;
    private readonly ContentControl _stage = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly DispatcherTimer _power = new() { Interval = TimeSpan.FromSeconds(1) };
    private CancellationTokenSource? _running;
    private int _seconds = 60;
    private bool _closed;

    public GpuLoadPage(InspectionCoordinator coordinator, Action onSaved, HardwareDevice device)
    {
        _coordinator = coordinator;
        _onSaved = onSaved;
        _device = device;
        Title = "pCheck-up  /  Ağır grafik testi";

        var back = CreateButton("Parçaya dön", false);
        back.Click += (_, _) => Close();
        Content = new ScrollViewer
        {
            RequestedTheme = ElementTheme.Light,
            Background = Theme.Brush(Theme.Background),
            Content = new StackPanel { Padding = new Thickness(16, 16, 16, 80), Spacing = 14, Children = { Theme.Header("Ağır grafik testi", device.DisplayTitle, back), _stage } }
        };
        Closed += () =>
        {
            _closed = true;
            _power.Stop();
            _running?.Cancel();
        };
        ShowPreparation(null);
    }

    public override string? LeaveWarning => _running is null ? null : "Grafik testi sürüyor. Çıkarsanız test durdurulur.";

    private void ShowPreparation(string? message)
    {
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20 };
        foreach (var (seconds, text) in new[] { (60, "1 dakika"), (300, "5 dakika") })
        {
            var option = new RadioButton { Content = text, GroupName = "sure", IsChecked = seconds == _seconds };
            option.Checked += (_, _) => _seconds = seconds;
            options.Children.Add(option);
        }
        var state = ExpectedResultsPanel.Text("", 14, true);
        var start = CreateButton("Testi başlat", true);
        start.Click += async (_, _) => await RunAsync();
        void Refresh()
        {
            bool plugged = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent;
            start.IsEnabled = plugged;
            state.Text = plugged ? "Hazır." : "Şarj aletini takın. Pildeyken ekran kartı yavaş çalışır ve sonuç yanıltır.";
        }
        _power.Stop();
        _power.Tick -= OnTick;
        _tick = Refresh;
        _power.Tick += OnTick;
        _power.Start();
        Refresh();

        var stack = new StackPanel { Spacing = 14 };
        if (message is not null) stack.Children.Add(ExpectedResultsPanel.Text(message, 14, true, Warn));
        stack.Children.Add(ExpectedResultsPanel.Text("Başlamadan önce", 16.5, true));
        stack.Children.Add(ExpectedResultsPanel.Text("Oyunları ve videoları kapatın, hava çıkışlarını açık bırakın. Fan hızlanır, bilgisayar ısınır; bu normaldir. Sıcaklık sınırı aşılırsa test kendiliğinden durur.", 13.5, false));
        stack.Children.Add(ExpectedResultsPanel.Text("Ne kadar sürsün? Isınınca çıkan sorunları uzun test yakalar.", 13.5, false));
        stack.Children.Add(options);
        stack.Children.Add(state);
        stack.Children.Add(start);
        _stage.Content = Card(stack);
    }

    private Action? _tick;
    private void OnTick(object? sender, object e) => _tick?.Invoke();

    private async Task RunAsync()
    {
        if (_running is not null) return;
        _power.Stop();
        using var running = _running = new CancellationTokenSource();
        int seconds = _seconds;

        var status = ExpectedResultsPanel.Text("Hazırlanıyor. Sıcaklık sensörleri okunuyor, bu 10 saniye sürebilir.", 13.5, false);
        var bar = new ProgressBar { Height = 6, Maximum = seconds, Foreground = new SolidColorBrush(Good) };
        TextBlock Value() => ExpectedResultsPanel.Text("–", 18, true);
        TextBlock heat = Value(), power = Value(), errors = Value();
        var facts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 36 };
        foreach (var (caption, value) in new[] { ("Sıcaklık", heat), ("Grafik gücü", power), ("Hata", errors) })
            facts.Children.Add(new StackPanel { Children = { ExpectedResultsPanel.Text(caption, 12, false), value } });
        var bitmap = new WriteableBitmap(GpuLoad.SceneWidth, GpuLoad.SceneHeight);
        var picture = new Image { Source = bitmap, Stretch = Stretch.Uniform, MaxHeight = 290, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(picture, "Ekran kartının çizdiği dönen şekil");
        var finish = CreateButton("Durdur", false);
        finish.Click += (_, _) => { finish.IsEnabled = false; running.Cancel(); };
        _stage.Content = Card(new StackPanel { Spacing = 14, Children = { bar, status, facts, new Border { CornerRadius = new CornerRadius(8), HorizontalAlignment = HorizontalAlignment.Left, Child = picture }, finish } });

        // Ekran yetişemezse ara kareler atlanır; bekleyen kare birikmez.
        var queue = DispatcherQueue;
        int pending = 0;
        double nextText = 0;
        var progress = new DirectProgress(p =>
        {
            if (Interlocked.Exchange(ref pending, 1) == 1) return;
            if (!queue.TryEnqueue(() =>
            {
                Volatile.Write(ref pending, 0);
                if (_closed) return;
                if (p.Picture is { } pixels)
                {
                    using var stream = bitmap.PixelBuffer.AsStream();
                    stream.Write(pixels);
                    bitmap.Invalidate();
                }
                bar.Value = Math.Min(seconds, p.Seconds);
                if (p.Seconds < nextText) return;
                nextText = p.Seconds + 0.5;
                status.Text = $"Ekran kartı yük altında, {Math.Ceiling(Math.Max(0, seconds - p.Seconds)):0} saniye kaldı.";
                heat.Text = p.Celsius is { } c ? $"{c:0} °C" : "–";
                power.Text = $"{p.Gflops:N0} GFLOPS";
                errors.Text = p.Errors.ToString("N0");
            })) Volatile.Write(ref pending, 0);
        });

        KeepAwake(true);
        try
        {
            var (test, attempt) = await _coordinator.RunGpuLoadG2Async(_device,
                (policy, telemetry, token) => GpuLoadRunner.RunAsync(_device.Model, seconds, policy, telemetry, progress, token), running.Token);
            if (_closed) return;
            if (attempt is null) { ShowPreparation("Test erken durduruldu. Sonuç için en az 20 saniye gerekir."); return; }
            _onSaved();
            ShowResult(attempt, test);
        }
        catch (Exception ex) { if (!_closed) ShowPreparation("Test tamamlanamadı. " + ex.Message); }
        finally
        {
            KeepAwake(false);
            _running = null;
        }
    }

    private void ShowResult(DiagnosticAttempt attempt, GpuLoadTest test)
    {
        var again = CreateButton("Yeniden test et", false);
        again.Click += (_, _) => ShowPreparation(null);
        var stack = new StackPanel { Spacing = 16 };
        if (test.Stop == SafetyStopReason.UserCancelled)
            stack.Children.Add(ExpectedResultsPanel.Text($"Testi {test.Elapsed:0}. saniyede durdurdunuz. O ana kadarki ölçüm kullanıldı.", 14, true, Warn));
        stack.Children.Add(ExpectedResultsPanel.Build(ExpectedResultRule.Build("G2", attempt)));
        stack.Children.Add(ExpectedResultsPanel.Text(attempt.MeasuredValueSummary ?? "", 13, false, Muted));
        stack.Children.Add(again);
        _stage.Content = stack;
    }

    private sealed class DirectProgress(Action<GpuLoadProgress> report) : IProgress<GpuLoadProgress>
    {
        public void Report(GpuLoadProgress value) => report(value);
    }

    /// <summary>Test sürerken ekranın kapanmasını ve uykuyu erteler.</summary>
    internal static void KeepAwake(bool on) => SetThreadExecutionState(on ? 0x80000003 : 0x80000000);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private static Button CreateButton(string text, bool primary) => Theme.Button(text, primary);

    private static Border Card(UIElement child) => Theme.Card(child);
}
