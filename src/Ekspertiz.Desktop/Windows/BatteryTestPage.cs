using System.Diagnostics;
using System.Runtime.InteropServices;
using Ekspertiz.Application.Services;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Ekspertiz.Hardware.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Bilgisayar pildeyken tüketimi ölçüp dolu pilin kaç dakika dayanacağını bulan test.</summary>
public sealed class BatteryTestPage : TestPage
{
    private static readonly Color Ink = Theme.Ink, Warn = Theme.Warn,
        Bad = Theme.Bad, Line = Theme.Line,
        Inner = Theme.Inner;
    private static readonly int[] Durations = [5, 15, 30];

    private readonly InspectionCoordinator _coordinator;
    private readonly Action _onSaved;
    private readonly HardwareDevice _device;
    private readonly ContentControl _stage = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Stopwatch _clock = new();
    private BatteryRunTest? _test;
    private DateTimeOffset _startedAt;
    private int _minutes = 15;
    private bool _saving, _closed;

    // Bir öğe iki ekranda kullanılamadığı için her ekran kendi öğelerini yeniden oluşturur.
    private TextBlock _power = null!, _estimate = null!, _left = null!, _charge = null!, _watts = null!, _remaining = null!, _sudden = null!;
    private ProgressBar _bar = null!;
    private Button _start = null!, _finish = null!;

    public BatteryTestPage(InspectionCoordinator coordinator, Action onSaved, HardwareDevice device)
    {
        _coordinator = coordinator;
        _onSaved = onSaved;
        _device = device;
        Title = "pCheck-up  /  Pil süresi testi";

        var back = CreateButton("Parçaya dön", false);
        back.Click += (_, _) => Close();


        Content = new ScrollViewer
        {
            RequestedTheme = ElementTheme.Light,
            Background = Theme.Brush(Theme.Background),
            Content = new StackPanel { Padding = new Thickness(16, 16, 16, 80), Spacing = 14, Children = { Theme.Header("Pil süresi testi", "Dolu pilin sizin kullanımınızda ne kadar dayanacağını ölçer.", back), _stage } }
        };

        _timer.Tick += async (_, _) => await TickAsync();
        Closed += () =>
        {
            _closed = true;
            _timer.Stop();
            KeepAwake(false);
        };
        ShowPreparation(null);
    }

    public override string? LeaveWarning => _test is null ? null : "Pil ölçümü sürüyor. Çıkarsanız ölçüm yarıda kalır ve sonuç kaydedilmez.";

    private void ShowPreparation(string? message)
    {
        _test = null;
        KeepAwake(false);
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20 };
        foreach (var minutes in Durations)
        {
            var option = new RadioButton { Content = $"{minutes} dakika", GroupName = "sure", IsChecked = minutes == _minutes };
            option.Checked += (_, _) => _minutes = minutes;
            options.Children.Add(option);
        }
        _power = ExpectedResultsPanel.Text("", 14, true);
        _start = CreateButton("Ölçümü başlat", true);
        _start.Click += (_, _) => Start();
        var stack = new StackPanel { Spacing = 14 };
        if (message is not null) stack.Children.Add(ExpectedResultsPanel.Text(message, 14, true, Warn));
        stack.Children.Add(ExpectedResultsPanel.Text("Başlamadan önce", 16.5, true));
        stack.Children.Add(ExpectedResultsPanel.Text("Şarj aletini çıkarın, ekran parlaklığını her zamanki seviyeye getirin. Test sürerken bilgisayarı normal kullanabilirsiniz. Süre, o sırada yaptığınız işe göre değişir.", 13.5, false));
        stack.Children.Add(ExpectedResultsPanel.Text("Ne kadar ölçülsün? Uzun ölçüm daha doğru sonuç verir.", 13.5, false));
        stack.Children.Add(options);
        stack.Children.Add(_power);
        stack.Children.Add(_start);
        _stage.Content = Card(stack);
        RefreshPreparation();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Start();
    }

    private void RefreshPreparation()
    {
        var reading = BatteryStateReader.Read(0);
        double? percent = reading is null ? null : 100 * reading.RemainingMwh / reading.FullMwh;
        _start.IsEnabled = reading is { OnBattery: true } && percent >= 15;
        _power.Text = reading is null ? "Pil bilgisi okunamadı."
            : !reading.OnBattery ? "Şarj aleti takılı. Çıkarınca başlatabilirsiniz."
            : percent < 15 ? $"Şarj %{percent:0}. Test için en az %15 gerekir, önce biraz şarj edin."
            : $"Hazır. Bilgisayar pilde, şarj %{percent:0}.";
    }

    private void Start()
    {
        _test = new BatteryRunTest();
        _startedAt = DateTimeOffset.UtcNow;
        _clock.Restart();
        KeepAwake(true);
        _timer.Interval = TimeSpan.FromSeconds(5);

        var facts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 36 };
        _estimate = ExpectedResultsPanel.Text("", 26, true);
        _left = ExpectedResultsPanel.Text("", 13.5, false);
        _charge = ExpectedResultsPanel.Text("", 18, true);
        _watts = ExpectedResultsPanel.Text("", 18, true);
        _remaining = ExpectedResultsPanel.Text("", 18, true);
        _sudden = ExpectedResultsPanel.Text("", 13.5, true, Bad);
        _bar = new ProgressBar { Height = 6, Foreground = Theme.Brush(Theme.Good) };
        _finish = CreateButton("Şimdi bitir", false);
        _finish.Click += async (_, _) => await FinishAsync();
        foreach (var (caption, value) in new[] { ("Şarj", _charge), ("Ortalama tüketim", _watts), ("Kalan şarjla", _remaining) })
            facts.Children.Add(new StackPanel { Children = { ExpectedResultsPanel.Text(caption, 12, false), value } });
        _stage.Content = Card(new StackPanel
        {
            Spacing = 14,
            Children =
            {
                ExpectedResultsPanel.Text("Dolu pilin tahmini süresi", 13.5, false), _estimate, _bar, _left, facts, _sudden,
                ExpectedResultsPanel.Text("Bilgisayarı kullanmaya devam edebilirsiniz. Bu sayfadan ayrılmayın ve şarj aletini takmayın.", 13.5, false),
                _finish
            }
        });
        _ = TickAsync();
    }

    private async Task TickAsync()
    {
        if (_closed || _saving) return;
        if (_test is not { } test)
        {
            RefreshPreparation();
            return;
        }

        var reading = BatteryStateReader.Read(_clock.Elapsed.TotalSeconds) ?? new BatteryReading(_clock.Elapsed.TotalSeconds, true, 0, 0, null);
        bool going = test.Add(reading);
        if (!going || test.ElapsedSeconds >= _minutes * 60)
        {
            await FinishAsync();
            return;
        }

        bool ready = test.HasResult;
        _estimate.Text = ready ? BatteryRunTest.FormatMinutes(test.FullRuntimeMinutes!.Value) : "Ölçülüyor…";
        _bar.Maximum = _minutes * 60;
        _bar.Value = test.ElapsedSeconds;
        var left = TimeSpan.FromSeconds(Math.Max(0, _minutes * 60 - test.ElapsedSeconds));
        _left.Text = $"Kalan ölçüm süresi {(int)left.TotalMinutes}:{left.Seconds:00}" + (ready ? "" : ". İlk tahmin 3 dakika sonra görünür.");
        _charge.Text = $"%{test.ChargePercent:0}";
        _watts.Text = test.AveragePowerMw is { } power ? $"{power / 1000:0.0} W" : "–";
        _remaining.Text = ready ? BatteryRunTest.FormatMinutes(test.RemainingMinutes!.Value) : "–";
        _sudden.Text = test.SuddenDropPercent > 0 ? $"✕ Şarj bir anda %{test.SuddenDropPercent:0} düştü." : "";
        _sudden.Visibility = test.SuddenDropPercent > 0 ? Visibility.Visible : Visibility.Collapsed;
        _finish.IsEnabled = ready;
    }

    private async Task FinishAsync()
    {
        if (_test is not { } test || _saving) return;
        string? reason = test.Stop switch
        {
            BatteryRunStop.ChargerConnected => "Şarj aleti takıldığı için ölçüm durdu.",
            BatteryRunStop.ComputerSlept => "Bilgisayar uyuduğu için ölçüm durdu.",
            BatteryRunStop.BatteryLow => "Şarj çok azaldığı için ölçüm durdu. Bilgisayarı şarja takın.",
            BatteryRunStop.Unreadable => "Pil bilgisi okunamadığı için ölçüm durdu.",
            _ => null
        };
        if (!test.HasResult)
        {
            ShowPreparation($"{reason} Sonuç için en az 3 dakika gerekir.".Trim());
            return;
        }

        _saving = true;
        _timer.Stop();
        KeepAwake(false);
        _finish.IsEnabled = false;
        try
        {
            var attempt = await _coordinator.RecordBatteryRunB2Async(test, _device, _startedAt);
            if (_closed) return;
            _onSaved();
            ShowResult(attempt, reason);
        }
        catch (Exception ex)
        {
            _left.Text = "Sonuç kaydedilemedi. " + ex.Message;
            _finish.IsEnabled = true;
        }
        finally { _saving = false; }
    }

    private void ShowResult(DiagnosticAttempt attempt, string? reason)
    {
        _test = null;
        var again = CreateButton("Yeniden ölç", false);
        again.Click += (_, _) => ShowPreparation(null);
        var stack = new StackPanel { Spacing = 16 };
        if (reason is not null) stack.Children.Add(ExpectedResultsPanel.Text(reason + " O ana kadarki ölçüm kullanıldı.", 14, true, Warn));
        stack.Children.Add(ExpectedResultsPanel.Text(attempt.MeasuredValueSummary ?? "", 14, false));
        stack.Children.Add(ExpectedResultsPanel.Build(ExpectedResultRule.Build("B2", attempt)));
        stack.Children.Add(again);
        _stage.Content = stack;
    }

    /// <summary>Ölçüm sürerken ekranın kapanmasını ve uykuyu erteler; test bitince eski hâline döner.</summary>
    private static void KeepAwake(bool on) => SetThreadExecutionState(on ? 0x80000003 : 0x80000000);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private static Button CreateButton(string text, bool primary) => Theme.Button(text, primary);

    private static Border Card(UIElement child) => Theme.Card(child);
}
