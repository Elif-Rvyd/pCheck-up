using System.Runtime.InteropServices;
using Ekspertiz.Application.Services;
using Ekspertiz.Diagnostics.Deep;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Fareyi adım adım denetir: üç kez kaydırıp çift tıklama, sol ve sağ düğme, tekerlekle topu taşıma, banka kartıyla DPI ölçümü.</summary>
public sealed class MouseTestPage : TestPage
{
    private enum Step { Slide1, Slide2, Slide3, Left, Right, Wheel, Dpi, Done }

    private const double Left = 110, Right = 650, Middle = 150, BallSize = 52;
    private const double WheelTop = 40, WheelBottom = 260;

    private readonly InspectionCoordinator _coordinator;
    private readonly Action _onSaved;
    private readonly HardwareDevice? _device;
    private readonly Grid _root;
    private readonly StackPanel _pills = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _title = Center(ExpectedResultsPanel.Text("", 26, true));
    private readonly TextBlock _hint = Center(ExpectedResultsPanel.Text("", 15, false, Theme.Muted));
    private readonly Canvas _stage = new() { Width = 760, Height = 300 };
    private readonly HyperlinkButton _broken = new() { Content = "Algılamıyor, bu adımı geç", HorizontalAlignment = HorizontalAlignment.Center, Foreground = Theme.Brush(Theme.Muted) };
    private readonly DispatcherTimer _pause = new() { Interval = TimeSpan.FromMilliseconds(Theme.Animated ? 750 : 400) };

    private Step _step;
    private bool _started, _arrived, _finishedStep, _wheelUp;
    private double _ballY, _lastClick;
    private TranslateTransform _ball = new(), _wheelBall = new();
    private ScaleTransform _fill = new();
    private Canvas _ghost = new();
    private Border _pressArea = new();
    private Storyboard? _loop;

    private readonly List<double> _intervals = [];
    private readonly List<string> _faults = [];
    private readonly HashSet<int> _failedSteps = [];
    private ulong _lastMove;
    private int _doubleClicks;
    private bool _leftOk, _rightOk, _wheelOk;
    private DateTimeOffset _startedAt;
    private readonly MouseDpiTest _dpi = new();
    private readonly MouseReader? _reader;
    private TranslateTransform _cardMouse = new();

    public MouseTestPage(InspectionCoordinator coordinator, Action onSaved, HardwareDevice? device)
    {
        _coordinator = coordinator;
        _onSaved = onSaved;
        _device = device;
        Title = "pCheck-up  /  Fare testi";

        _root = new Grid { Background = Theme.Brush(Theme.Background), Padding = new Thickness(32, 20, 32, 28), RowSpacing = 20, IsTabStop = true };
        _root.PointerMoved += OnMoved;
        _root.PointerPressed += OnPressed;
        _root.PointerReleased += OnReleased;
        _root.PointerWheelChanged += OnWheel;
        _root.KeyDown += (_, e) => { if (e.Key == global::Windows.System.VirtualKey.Escape) Close(); };
        _broken.Click += (_, _) => ReportBroken();
        _pause.Tick += (_, _) => { _pause.Stop(); Show(_step + 1); };
        // Okunamazsa yalnızca DPI adımı atlanır.
        try { _reader = new MouseReader(WinRT.Interop.WindowNative.GetWindowHandle(MainWindow.Shell), OnRaw); }
        catch (InvalidOperationException) { }
        Closed += () => { _pause.Stop(); _loop?.Stop(); _reader?.Dispose(); };
        _root.Loaded += (_, _) => _root.Focus(FocusState.Programmatic);
        Content = _root;
        Begin();
    }

    public override bool ShowsChat => false;

    private void Begin()
    {
        _intervals.Clear();
        _faults.Clear();
        _failedSteps.Clear();
        _doubleClicks = 0;
        _dpi.Reset();
        _leftOk = _rightOk = _wheelOk = false;
        _startedAt = DateTimeOffset.UtcNow;

        _root.Children.Clear();
        _root.RowDefinitions.Clear();
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            _root.RowDefinitions.Add(new RowDefinition { Height = height });
        var close = Theme.Button("Kapat", false, (_, _) => Close());
        close.HorizontalAlignment = HorizontalAlignment.Right;
        _pills.VerticalAlignment = VerticalAlignment.Center;
        Place(new Grid { Children = { _pills, close } }, 0);
        Place(new StackPanel { Spacing = 10, Margin = new Thickness(0, 24, 0, 0), Children = { _title, _hint } }, 1);
        Place(new Viewbox { Child = _stage, Stretch = Stretch.Uniform, MaxWidth = 1000 }, 2);
        Place(_broken, 3);
        Show(Step.Slide1);
        _root.Focus(FocusState.Programmatic);
    }

    private void Place(FrameworkElement element, int row)
    {
        Grid.SetRow(element, row);
        _root.Children.Add(element);
    }

    private void Show(Step step)
    {
        if (step >= Step.Done || step == Step.Dpi && _reader is null) { _ = FinishAsync(); return; }
        _step = step;
        _started = _arrived = _finishedStep = _wheelUp = false;
        _lastClick = _lastMove = 0;
        _loop?.Stop();
        _loop = null;
        _stage.Children.Clear();
        _broken.Visibility = Visibility.Visible;
        _broken.Content = step == Step.Dpi ? "Dokunmatik yüzey kullanıyorum, bu adımı geç" : "Algılamıyor, bu adımı geç";
        PaintPills();
        switch (step)
        {
            case Step.Left:
                Say("Sol düğmeye basın", "Basıp bırakmanız yeterli.");
                DrawMouse(290, step);
                break;
            case Step.Right:
                Say("Şimdi sağ düğmeye basın", "Basıp bırakmanız yeterli.");
                DrawMouse(290, step);
                break;
            case Step.Wheel:
                Say("Tekerlekle topu hareket ettirin", "Önce topu yukarıdaki halkaya çıkarın.");
                DrawMouse(180, step);
                DrawWheelTrack();
                break;
            case Step.Dpi:
                AskDpi("Fareyi kartın sol kenarına koyun. Sol düğmeyi basılı tutup sağ kenara kadar kaydırın, sonra bırakın.");
                DrawCard();
                break;
            default:
                Say(step switch { Step.Slide1 => "İmleci soldan sağa kaydırın", Step.Slide2 => "Güzel. Bir kez daha", _ => "Son bir kez daha" },
                    step == Step.Slide1 ? "Topu sağdaki halkaya götürün, sonra iki kez tıklayın." : "Soldan sağa kaydırın, sonra iki kez tıklayın.");
                DrawSlide();
                break;
        }
        Theme.Appear(_stage);
    }

    private void Say(string title, string hint)
    {
        _title.Text = title;
        _hint.Text = hint;
        AutomationProperties.SetLiveSetting(_title, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        Theme.Appear(_title, 10, 400);
    }

    private void PaintPills()
    {
        _pills.Children.Clear();
        for (int i = 0; i < (int)Step.Done; i++)
        {
            bool now = i == (int)_step, passed = i < (int)_step || now && _finishedStep;
            _pills.Children.Add(new Border { Width = now ? 34 : 10, Height = 10, CornerRadius = new CornerRadius(5), Background = Theme.Brush(_failedSteps.Contains(i) ? Theme.Bad : passed ? Theme.Good : now ? Theme.Ink : Theme.Raised) });
        }
        AutomationProperties.SetName(_pills, $"Adım {(int)_step + 1} / {(int)Step.Done}");
    }

    // ---- Kaydırma ve çift tıklama -------------------------------------------------

    private void DrawSlide()
    {
        AddAt(new Border { Width = Right - Left, Height = 6, CornerRadius = new CornerRadius(3), Background = Theme.Brush(Theme.Raised) }, Left, Middle - 3);
        _fill = new ScaleTransform { ScaleX = 0 };
        AddAt(new Border { Width = Right - Left, Height = 6, CornerRadius = new CornerRadius(3), Background = Theme.Brush(Theme.Ink), RenderTransform = _fill }, Left, Middle - 3);
        AddAt(new Ellipse { Width = 76, Height = 76, Stroke = Theme.Brush(Theme.Muted), StrokeThickness = 2 }, Right - 38, Middle - 38);
        _ball = new TranslateTransform();
        AddAt(new Ellipse { Width = BallSize, Height = BallSize, Fill = Theme.Brush(Theme.Ink), RenderTransform = _ball }, Left - BallSize / 2, Middle - BallSize / 2);

        // Hareketi gösteren örnek imleç; kullanıcı başlayınca kaybolur.
        var move = new TranslateTransform();
        var ring = new ScaleTransform { CenterX = 26, CenterY = 26, ScaleX = .4, ScaleY = .4 };
        var ripple = new Ellipse { Width = 52, Height = 52, Stroke = Theme.Brush(Theme.Ink), StrokeThickness = 2, Opacity = 0, RenderTransform = ring };
        Canvas.SetLeft(ripple, -26);
        Canvas.SetTop(ripple, -26);
        _ghost = new Canvas { RenderTransform = move, IsHitTestVisible = false, Children = { ripple, Arrow() } };
        AddAt(_ghost, Left, Middle + 34);
        if (!Theme.Animated) { move.X = (Right - Left) / 2; return; }

        const double length = Right - Left;
        _loop = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        Keys(move, "X", (0, 0), (.4, 0), (1.9, length), (3.6, length));
        Keys(_ghost, "Opacity", (0, 0), (.3, 1), (3.1, 1), (3.5, 0), (3.6, 0));
        Keys(ripple, "Opacity", (0, 0), (2.1, 0), (2.12, .9), (2.4, 0), (2.42, .9), (2.8, 0), (3.6, 0));
        foreach (var axis in new[] { "ScaleX", "ScaleY" }) Keys(ring, axis, (0, .4), (2.12, .4), (2.4, 1.3), (2.42, .4), (2.8, 1.3), (3.6, 1.3));
        _loop.Begin();
    }

    private void Keys(DependencyObject target, string property, params (double Second, double Value)[] frames)
    {
        var animation = new DoubleAnimationUsingKeyFrames();
        foreach (var (second, value) in frames)
            animation.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromSeconds(second), Value = value, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        _loop!.Children.Add(animation);
    }

    private static Polygon Arrow()
    {
        var points = new PointCollection();
        foreach (var (x, y) in new[] { (0, 0), (0, 25), (6, 20), (11, 30), (16, 28), (11, 18), (19, 18) }) points.Add(new Point(x, y));
        return new Polygon { Points = points, Fill = Theme.Brush(Theme.Ink), Stroke = Theme.Brush(Theme.Background), StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };
    }

    private bool Sliding => _step <= Step.Slide3 && !_finishedStep;

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_step >= Step.Done) return;
        // Windows birden çok hareketi tek olayda toplar; gerçek bildirim hızı ara noktaların zaman damgasından çıkar.
        foreach (var point in e.GetIntermediatePoints(_stage).OrderBy(p => p.Timestamp))
        {
            if (_lastMove > 0 && point.Timestamp > _lastMove && (point.Timestamp - _lastMove) / 1000d is > .25 and < 50 and var gap) _intervals.Add(gap);
            _lastMove = point.Timestamp;
        }
        if (_intervals.Count > 4000) _intervals.RemoveRange(0, 2000);
        if (!Sliding || _arrived) return;

        double x = e.GetCurrentPoint(_stage).Position.X;
        if (!_started)
        {
            if (x > Left + 60) return;
            _started = true;
            StopGuide();
        }
        double part = Math.Clamp((x - Left) / (Right - Left), 0, 1);
        _ball.X = part * (Right - Left);
        _fill.ScaleX = part;
        if (part < .97) return;
        _arrived = true;
        _ball.X = Right - Left;
        _fill.ScaleX = 1;
        Say("Şimdi iki kez tıklayın", "Sol düğmeye arka arkaya iki kez basın.");
    }

    private void StopGuide()
    {
        _loop?.Stop();
        _loop = null;
        _ghost.Visibility = Visibility.Collapsed;
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_finishedStep || _step >= Step.Done) return;
        var point = e.GetCurrentPoint(_stage);
        var kind = point.Properties.PointerUpdateKind;
        bool left = kind == PointerUpdateKind.LeftButtonPressed, right = kind == PointerUpdateKind.RightButtonPressed;
        if (Sliding && _arrived && left)
        {
            double now = point.Timestamp / 1000d;
            if (_lastClick > 0 && now - _lastClick <= GetDoubleClickTime())
            {
                _doubleClicks++;
                Complete();
            }
            else _lastClick = now;
        }
        else if (_step == Step.Left && left || _step == Step.Right && right) Press(true);
        else if (_step == Step.Left && right) _hint.Text = "Bu sağ düğmeydi. Sol düğmeye basın.";
        else if (_step == Step.Right && left) _hint.Text = "Bu sol düğmeydi. Sağ düğmeye basın.";
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_finishedStep || !_started) return;
        var kind = e.GetCurrentPoint(_stage).Properties.PointerUpdateKind;
        if (_step == Step.Left && kind == PointerUpdateKind.LeftButtonReleased) { _leftOk = true; Complete(); }
        else if (_step == Step.Right && kind == PointerUpdateKind.RightButtonReleased) { _rightOk = true; Complete(); }
    }

    // ---- Düğmeler ve tekerlek -----------------------------------------------------

    private void DrawMouse(double x, Step step)
    {
        const double width = 180, height = 280;
        var line = Theme.Brush(Theme.Raised);
        AddAt(new Border { Width = width, Height = height, CornerRadius = new CornerRadius(90), Background = Theme.Brush(Theme.Surface), BorderBrush = line, BorderThickness = new Thickness(2) }, x, 10);
        var left = new Border { Width = 86, Height = 118, CornerRadius = new CornerRadius(86, 10, 10, 10), Background = Theme.Brush(Theme.Inner) };
        var right = new Border { Width = 86, Height = 118, CornerRadius = new CornerRadius(10, 86, 10, 10), Background = Theme.Brush(Theme.Inner) };
        AddAt(left, x + 3, 13);
        AddAt(right, x + 91, 13);
        var wheel = new Border { Width = 20, Height = 50, CornerRadius = new CornerRadius(10), Background = Theme.Brush(Theme.Raised), BorderBrush = Theme.Brush(Theme.Surface), BorderThickness = new Thickness(3) };
        AddAt(wheel, x + 80, 52);
        _pressArea = step switch { Step.Left => left, Step.Right => right, _ => wheel };
        _pressArea.Background = Theme.Brush(Theme.Ink);
        if (!Theme.Animated) return;
        _loop = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        Keys(_pressArea, "Opacity", (0, .25), (.8, .85), (1.6, .25));
        _loop.Begin();
    }

    private void Press(bool down)
    {
        _started = down;
        _loop?.Stop();
        _loop = null;
        _pressArea.Opacity = 1;
    }

    private void DrawWheelTrack()
    {
        const double x = 560;
        AddAt(new Border { Width = 6, Height = WheelBottom - WheelTop, CornerRadius = new CornerRadius(3), Background = Theme.Brush(Theme.Raised) }, x - 3, WheelTop);
        foreach (var y in new[] { WheelTop, WheelBottom })
            AddAt(new Ellipse { Width = 68, Height = 68, Stroke = Theme.Brush(Theme.Muted), StrokeThickness = 2 }, x - 34, y - 34);
        _ballY = (WheelTop + WheelBottom) / 2;
        _wheelBall = new TranslateTransform { Y = _ballY };
        AddAt(new Ellipse { Width = BallSize - 4, Height = BallSize - 4, Fill = Theme.Brush(Theme.Ink), RenderTransform = _wheelBall }, x - (BallSize - 4) / 2, -(BallSize - 4) / 2);
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_step != Step.Wheel || _finishedStep) return;
        e.Handled = true;
        if (_loop is not null) Press(true);
        _ballY = Math.Clamp(_ballY - e.GetCurrentPoint(_stage).Properties.MouseWheelDelta / 120d * 28, WheelTop, WheelBottom);
        if (Theme.Animated)
        {
            var glide = new Storyboard();
            Theme.Animate(glide, _wheelBall, "Y", _wheelBall.Y, _ballY, 220);
            glide.Begin();
        }
        else _wheelBall.Y = _ballY;
        if (!_wheelUp && _ballY <= WheelTop)
        {
            _wheelUp = true;
            Say("Şimdi aşağı indirin", "Tekerleği ters yöne çevirip topu alttaki halkaya getirin.");
        }
        else if (_wheelUp && _ballY >= WheelBottom)
        {
            _wheelOk = true;
            Complete();
        }
    }

    // ---- DPI: banka kartı boyunca kaydırma ----------------------------------------

    private void AskDpi(string hint) => Say($"Fareyi bir banka kartı boyu kaydırın ({_dpi.Counts.Count + 1} / 3)", hint);

    private void DrawCard()
    {
        const double x = 210, y = 24, width = 340, height = 214;
        AddAt(new Border { Width = width, Height = height, CornerRadius = new CornerRadius(16), Background = Theme.Brush(Theme.Orange), BorderBrush = Theme.Brush(Theme.Ink), BorderThickness = new Thickness(3) }, x, y);
        AddAt(new Border { Width = 46, Height = 34, CornerRadius = new CornerRadius(6), Background = Theme.Brush(Theme.Surface), BorderBrush = Theme.Brush(Theme.Ink), BorderThickness = new Thickness(2) }, x + 28, y + 40);
        AddAt(ExpectedResultsPanel.Text("Banka kartı, 8,6 cm", 17, true), x + 28, y + 96);
        foreach (double edge in new[] { x, x + width })
            AddAt(new Line { X1 = 0, Y1 = 0, X2 = 0, Y2 = 282, Stroke = Theme.Brush(Theme.Muted), StrokeThickness = 2, StrokeDashArray = [4, 3] }, edge, 8);
        _cardMouse = new TranslateTransform();
        var mouse = new Canvas { RenderTransform = _cardMouse };
        mouse.Children.Add(new Border { Width = 58, Height = 88, CornerRadius = new CornerRadius(29), Background = Theme.Brush(Theme.Surface), BorderBrush = Theme.Brush(Theme.Ink), BorderThickness = new Thickness(3) });
        var button = new Border { Width = 23, Height = 32, CornerRadius = new CornerRadius(23, 3, 3, 3), Background = Theme.Brush(Theme.Accent) };
        Canvas.SetLeft(button, 5);
        Canvas.SetTop(button, 6);
        mouse.Children.Add(button);
        AddAt(mouse, x - 29, 176);
        if (!Theme.Animated) { _cardMouse.X = width / 2; return; }
        _loop = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        Keys(_cardMouse, "X", (0, 0), (.6, 0), (2.2, width), (3.2, width));
        Keys(button, "Opacity", (0, .2), (.5, 1), (2.3, 1), (2.6, .2), (3.2, .2));
        _loop.Begin();
    }

    /// <summary>Adımlar farenin kendisinden gelir; imleç ekranın kenarına dayansa bile saymaya devam eder.</summary>
    private void OnRaw(int x, int y, bool pressed, bool released)
    {
        if (_step != Step.Dpi || _finishedStep) return;
        if (pressed) _dpi.Press();
        _dpi.Move(x, y);
        if (!released || !_dpi.Moving) return;
        if (_dpi.Release() is not { } dpi) AskDpi("Hareket algılanmadı. Sol düğmeyi basılı tutarak kartın bir kenarından öbürüne kaydırın.");
        else if (!_dpi.IsComplete) AskDpi($"Yaklaşık {dpi:0} DPI. Fareyi başa alıp aynısını bir kez daha yapın.");
        else if (_dpi.IsConsistent) Complete();
        else
        {
            _dpi.Reset();
            AskDpi("Üç ölçüm birbirini tutmadı. Baştan alalım, fareyi tam kart boyu kaydırın.");
        }
    }

    // ---- Adım geçişi ve sonuç -----------------------------------------------------

    private void Complete()
    {
        _finishedStep = true;
        StopGuide();
        _broken.Visibility = Visibility.Collapsed;
        PaintPills();
        var (x, y) = _step switch { Step.Left or Step.Right => (380d, 185d), Step.Wheel => (560d, WheelBottom), Step.Dpi => (380d, 131d), _ => (Right, Middle) };
        var grow = new ScaleTransform { CenterX = 38, CenterY = 38 };
        var badge = new Grid
        {
            Width = 76, Height = 76, RenderTransform = grow,
            Children = { new Ellipse { Fill = Theme.Brush(Theme.Good) }, new FontIcon { Glyph = "\uE73E", FontSize = 30, Foreground = Theme.Brush(Theme.Background) } }
        };
        AddAt(badge, x - 38, y - 38);
        if (Theme.Animated)
        {
            var pop = new Storyboard();
            Theme.Animate(pop, grow, "ScaleX", .5, 1, 450);
            Theme.Animate(pop, grow, "ScaleY", .5, 1, 450);
            Theme.Animate(pop, badge, "Opacity", 0, 1, 250);
            pop.Begin();
        }
        _pause.Start();
    }

    private void ReportBroken()
    {
        if (_finishedStep) return;
        // Dokunmatik yüzeyin DPI değeri olmaz; atlamak arıza sayılmaz.
        if (_step == Step.Dpi) { _dpi.Reset(); Show(Step.Done); return; }
        _faults.Add(_step switch { Step.Left => "sol tuş", Step.Right => "sağ tuş", Step.Wheel => "tekerlek", _ => _arrived ? "çift tıklama" : "hareket" });
        // Kaydırma algılanmıyorsa aynı adımı yeniden istemenin anlamı yok.
        var next = _step <= Step.Slide3 ? Step.Left : _step + 1;
        for (var step = _step; step < next; step++) _failedSteps.Add((int)step);
        Show(next);
        _root.Focus(FocusState.Programmatic);
    }

    private async Task FinishAsync()
    {
        _step = Step.Done;
        _loop?.Stop();
        try
        {
            var trials = _dpi.IsConsistent ? _dpi.Counts.Select((counts, i) => new MouseDistanceTrial(i + 1, MouseDpiTest.CardCentimeters, counts)).ToList() : [];
            var analysis = DeepDiagnosticsEngine.AnalyzeMousePollingAndDpi(_intervals, trials, _leftOk, _rightOk, _wheelOk)
                with { DoubleClicksOutOfThree = _doubleClicks, ReportedFaults = _faults };
            var attempt = await _coordinator.RecordMousePrecisionCheckK3Async(analysis, selectedDevice: _device);
            _onSaved();
            ShowResult(attempt);
        }
        catch (Exception ex)
        {
            Say("Sonuç kaydedilemedi", ex.Message);
        }
    }

    private void ShowResult(DiagnosticAttempt attempt)
    {
        // Adım öğeleri "Yeniden dene" için saklanır; kapsayıcılarından ayrılmazsa ikinci kez eklenemez.
        foreach (var panel in _root.Children.OfType<Panel>()) panel.Children.Clear();
        foreach (var box in _root.Children.OfType<Viewbox>()) box.Child = null;
        _root.Children.Clear();
        _root.RowDefinitions.Clear();
        var rows = ExpectedResultRule.Build("K3", attempt);
        bool sound = attempt.Outcome == FindingOutcome.Pass, bad = rows.Any(r => r.Status == ExpectationStatus.Bad);
        var icon = new Grid
        {
            Width = 84, Height = 84, HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new Ellipse { Fill = Theme.Brush(sound ? Theme.Good : bad ? Theme.Bad : Theme.Warn) },
                new FontIcon { Glyph = sound ? "\uE73E" : "\uE7BA", FontSize = 34, Foreground = Theme.Brush(Theme.Background) }
            }
        };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 8),
            Children = { Theme.Button("Bitti", true, (_, _) => Close()), Theme.Button("Yeniden dene", false, (_, _) => Begin()) }
        };
        var page = new StackPanel
        {
            Spacing = 14, MaxWidth = 1100, Padding = new Thickness(0, 24, 0, 24),
            Children =
            {
                icon, Center(ExpectedResultsPanel.Text(sound ? "Fareniz düzgün çalışıyor" : bad ? "Farede sorun var" : "Farede bakılması gereken bir şey var", 22, true)),
                Center(ExpectedResultsPanel.Text("Sonuç kaydedildi.", 13, false, Theme.Muted)), actions,
                ExpectedResultsPanel.Build(rows)
            }
        };
        _root.Children.Add(new ScrollViewer { Content = new Grid { Children = { page } } });
        Theme.Appear(page);
    }

    private void AddAt(FrameworkElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        _stage.Children.Add(element);
    }

    private static TextBlock Center(TextBlock block)
    {
        block.HorizontalAlignment = HorizontalAlignment.Center;
        block.TextAlignment = TextAlignment.Center;
        return block;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();
}
