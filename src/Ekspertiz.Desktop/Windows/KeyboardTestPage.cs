using System.Diagnostics;
using Ekspertiz.Application.Services;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Bütün tuşları klavye haritası üzerinde deneyen test. Yazılan metin ve basış sırası tutulmaz.</summary>
public sealed class KeyboardTestPage : TestPage
{
    private const double Unit = 48;
    private static readonly Color Ink = Theme.Ink, Muted = Theme.Muted,
        Good = Theme.Good, Bad = Theme.Bad,
        Line = Theme.Line, Inner = Theme.Inner;

    private readonly InspectionCoordinator _coordinator;
    private readonly Action _onSaved;
    private readonly HardwareDevice _device;
    private readonly FullKeyboardTest _test = new();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly Dictionary<int, Button> _tiles = new();
    private readonly Dictionary<int, string> _caps = new();
    private readonly Canvas _map = new() { Height = 6.25 * Unit };
    private readonly TextBlock _count = ExpectedResultsPanel.Text("", 22, true);
    private readonly TextBlock _hint = ExpectedResultsPanel.Text("", 13.5, false);
    private readonly ProgressBar _bar = new() { Height = 6, Foreground = new SolidColorBrush(Good) };
    private readonly Button _finish, _measure;
    private const double RateSeconds = 10;
    private readonly TextBlock _rateText = ExpectedResultsPanel.Text("", 15, true);
    private readonly ProgressBar _rateBar = new() { Height = 6, Maximum = RateSeconds, Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _rateTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly HashSet<int> _rateHeld = [];
    private List<double>? _rateTimes; // ölçüm sürerken dolu; hangi tuş olduğu değil yalnızca zaman tutulur
    private long _rateStart;
    private double? _rate;
    private readonly KeyboardReader? _reader;

    public KeyboardTestPage(InspectionCoordinator coordinator, Action onSaved, HardwareDevice device)
    {
        _coordinator = coordinator;
        _onSaved = onSaved;
        _device = device;
        Title = "pCheck-up  /  Klavye testi";

        foreach (var key in FullKeyboardTest.Layout)
            _caps[key.Code] = key.IsCharacter ? KeyboardReader.CapFromLayout(key.Code) ?? key.Cap : key.Cap;

        var back = CreateButton("Parçaya dön", false);
        back.Click += (_, _) => Close();
        _finish = CreateButton("Testi bitir", true);
        _finish.Click += async (_, _) => await SaveAsync();
        _measure = CreateButton("Hızı ölç", true);
        _measure.Click += (_, _) => StartRate();
        _rateTimer.Tick += (_, _) => TickRate();
        _rateText.Visibility = Visibility.Collapsed;
        var reset = CreateButton("Baştan başla", false);
        reset.Click += (_, _) => { _test.Reset(); RefreshAll(); };
        foreach (var button in new[] { back, _finish, reset, _measure }) button.IsTabStop = false;
        var pad = new CheckBox { Content = "Sağda sayı takımı var", IsChecked = true, IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
        pad.Click += (_, _) => { _test.HasNumberPad = pad.IsChecked == true; BuildMap(); };


        Content = new ScrollViewer
        {
            RequestedTheme = ElementTheme.Light,
            Background = Theme.Brush(Theme.Background),
            Content = new StackPanel
            {
                Padding = new Thickness(16, 16, 16, 80), Spacing = 14,
                Children =
                {
                    Theme.Header("Klavye testi", "Bütün tuşlara sırayla bir kez basın. Yazdıklarınız kaydedilmez.", back),
                    Card(new StackPanel
                    {
                        Spacing = 14,
                        Children =
                        {
                            new StackPanel { Spacing = 8, Children = { _count, _bar, _hint } },
                            new Viewbox { Child = _map, Stretch = Stretch.Uniform, MaxHeight = 420 },
                            ExpectedResultsPanel.Text("Basınca yeşil olmayan tuşa fareyle tıklayın. İlk tıklama ✕ çalışmıyor, ikinci tıklama – klavyemde yok demektir. Fn tuşu bilgisayara sinyal göndermediği için denenemez.", 13, false, Muted),
                            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _finish, reset, pad } }
                        }
                    }),
                    Card(new StackPanel
                    {
                        Spacing = 12,
                        Children =
                        {
                            ExpectedResultsPanel.Heading("Klavye hızı (Hz)"),
                            ExpectedResultsPanel.Text("Klavyenin saniyede kaç kez bilgi gönderdiğini ölçer. Düğmeye basın, sonra 10 saniye boyunca iki elinizle birçok tuşa olabildiğince hızlı ve karışık basın.", 13.5, false, Muted),
                            _rateBar, _rateText, _measure
                        }
                    })
                }
            }
        };

        BuildMap();
        try { _reader = new KeyboardReader(WinRT.Interop.WindowNative.GetWindowHandle(MainWindow.Shell), OnKey); }
        catch (InvalidOperationException ex) { _hint.Text = ex.Message; _finish.IsEnabled = _measure.IsEnabled = false; }
        MainWindow.Shell.Activated += OnActivated;
        Closed += () => { _rateTimer.Stop(); MainWindow.Shell.Activated -= OnActivated; _reader?.Dispose(); };
    }

    // Test sürerken tuşlar yalnızca haritaya gider; sohbete yazılamayacağı için simgesi gizlenir.
    public override bool ShowsChat => false;

    public override string? LeaveWarning => _finish.IsEnabled ? "Klavye testi sürüyor. Çıkarsanız denediğiniz tuşlar kaydedilmez." : null;

    private void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState != WindowActivationState.Deactivated) return;
        if (_rateTimes is not null) StopRate("Başka bir pencere açıldığı için ölçüm durdu. Yeniden deneyin.");
        _test.ForgetHeld();
        RefreshAll();
    }

    // ---- Hız ölçümü -----------------------------------------------------------------

    private void StartRate()
    {
        _test.ForgetHeld();
        RefreshAll();
        _rateHeld.Clear();
        _rateTimes = [];
        _rateStart = Stopwatch.GetTimestamp();
        _measure.IsEnabled = _finish.IsEnabled = false;
        _rateBar.Value = 0;
        _rateBar.Visibility = _rateText.Visibility = Visibility.Visible;
        _rateText.Text = "Şimdi birçok tuşa hızlıca basın.";
        _rateTimer.Start();
    }

    private void TickRate()
    {
        double passed = Stopwatch.GetElapsedTime(_rateStart).TotalSeconds;
        _rateBar.Value = passed;
        if (passed < RateSeconds)
        {
            _rateText.Text = $"Basmaya devam edin, {Math.Ceiling(RateSeconds - passed):0} saniye kaldı.";
            return;
        }
        double? found = KeyboardRate.Estimate(_rateTimes!);
        if (found is not null) _rate = found;
        StopRate(found is { } hz ? $"Klavye hızı: yaklaşık {hz:0} Hz. Tuşları da deneyip Testi bitir'e basınca kaydedilir."
            : "Ölçüm için yeterince hızlı basılmadı. İki elinizle, aynı anda birkaç tuşa basarak yeniden deneyin.");
    }

    private void StopRate(string text)
    {
        _rateTimer.Stop();
        _rateTimes = null;
        _rateBar.Visibility = Visibility.Collapsed;
        _rateText.Visibility = Visibility.Visible;
        _rateText.Text = text;
        _measure.IsEnabled = true;
        RefreshProgress();
    }

    private void OnKey(int code, bool down, long time)
    {
        if (_rateTimes is not null)
        {
            // Basılı tutulan tuşun tekrarları klavyenin hızını göstermez; yalnızca basma ve bırakma sayılır.
            if (down ? _rateHeld.Add(code) : _rateHeld.Remove(code)) _rateTimes.Add(Stopwatch.GetElapsedTime(_rateStart).TotalMilliseconds);
            return;
        }
        var known = down ? _test.Press(code, time) : _test.Release(code, time);
        if (!known) return;
        if (_tiles.TryGetValue(code, out var tile)) Paint(tile, code);
        RefreshProgress();
    }

    private void BuildMap()
    {
        _map.Children.Clear();
        _tiles.Clear();
        _map.Width = _test.Keys.Max(k => k.X + k.Width) * Unit;
        foreach (var key in _test.Keys)
        {
            var tile = new Button
            {
                Width = key.Width * Unit - 4, Height = key.Height * Unit - 4, MinWidth = 0, MinHeight = 0,
                Padding = new Thickness(0), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), IsTabStop = false
            };
            tile.Click += (_, _) => { _test.CycleManualMark(key.Code); Paint(tile, key.Code); RefreshProgress(); };
            Canvas.SetLeft(tile, key.X * Unit);
            Canvas.SetTop(tile, key.Y * Unit);
            _tiles[key.Code] = tile;
            _map.Children.Add(tile);
            Paint(tile, key.Code);
        }
        RefreshProgress();
    }

    private void RefreshAll()
    {
        foreach (var (code, tile) in _tiles) Paint(tile, code);
        RefreshProgress();
    }

    private void Paint(Button tile, int code)
    {
        var (icon, word, ink, fill, border) = _test.MarkOf(code) switch
        {
            KeyMark.Held => ("", "basılı", Ink, Theme.Orange, Ink),
            KeyMark.Working => ("✓", "çalışıyor", Good, Theme.GoodFill, Good),
            KeyMark.Bouncing => ("✕", "bir basışta iki kez algılanıyor", Bad, Theme.BadFill, Bad),
            KeyMark.Dead => ("✕", "çalışmıyor", Bad, Theme.BadFill, Bad),
            KeyMark.Absent => ("–", "bu klavyede yok", Muted, Theme.Surface, Line),
            _ => ("", "bekleniyor", Ink, Inner, Line)
        };
        tile.Background = new SolidColorBrush(fill);
        tile.BorderBrush = new SolidColorBrush(border);
        var cap = ExpectedResultsPanel.Text(_caps[code], 13, true, ink);
        cap.TextWrapping = TextWrapping.NoWrap;
        cap.HorizontalAlignment = HorizontalAlignment.Center;
        var content = new StackPanel { Children = { cap } };
        if (icon.Length > 0)
        {
            var mark = ExpectedResultsPanel.Text(icon, 11, true, ink);
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            content.Children.Add(mark);
        }
        tile.Content = content;
        var label = $"{NameOf(FullKeyboardTest.Layout.First(k => k.Code == code))}: {word}";
        AutomationProperties.SetName(tile, label);
        ToolTipService.SetToolTip(tile, label);
    }

    private string NameOf(PhysicalKey key) => key.IsCharacter ? _caps[key.Code] : key.Name;

    private void RefreshProgress()
    {
        var marks = _test.Keys.Select(k => _test.MarkOf(k.Code)).Where(m => m != KeyMark.Absent).ToList();
        int working = marks.Count(m => m == KeyMark.Working), faulty = marks.Count(m => m is KeyMark.Dead or KeyMark.Bouncing);
        int waiting = marks.Count(m => m == KeyMark.Waiting);
        _count.Text = $"{working} / {marks.Count} tuş çalışıyor" + (faulty > 0 ? $", {faulty} sorunlu" : "");
        _bar.Maximum = Math.Max(1, marks.Count);
        _bar.Value = marks.Count - waiting;
        _hint.Text = waiting == 0 ? "Bütün tuşlar denendi. Testi bitirebilirsiniz."
            : waiting <= 10 ? "Kalan tuşlar: " + string.Join("  ", _test.Keys.Where(k => _test.MarkOf(k.Code) == KeyMark.Waiting).Select(NameOf))
            : $"{waiting} tuş kaldı.";
        _finish.IsEnabled = waiting < marks.Count && _rateTimes is null;
    }

    private async Task SaveAsync()
    {
        _finish.IsEnabled = false;
        try
        {
            await _coordinator.RecordKeyboardQuickCheckK1Async(_test.Results(NameOf), _startedAt, selectedDevice: _device, reportRateHz: _rate);
            _onSaved();
            Close();
        }
        catch (Exception ex)
        {
            _hint.Text = "Sonuç kaydedilemedi. " + ex.Message;
            _finish.IsEnabled = true;
        }
    }

    private static Button CreateButton(string text, bool primary) => Theme.Button(text, primary);

    private static Border Card(UIElement child) => Theme.Card(child);
}
