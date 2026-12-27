using Ekspertiz.Application.Services;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.System;
using Windows.UI;

namespace Ekspertiz.Desktop.Windows;

/// <summary>
/// A05 — Seçili monitörde tam ekran 5 renk (Siyah, Beyaz, Kırmızı, Yeşil, Mavi) kontrol penceresi.
/// - Tam olarak seçilen monitörün fiziksel koordinatlarında (BoundsX, BoundsY, WidthPx, HeightPx) tam ekran açılır.
/// - Tıklama ile nokta işaretleme, son işareti geri alma, rengi atlama, ileri/geri renk geçişi ve Esc/Düğme ile güvenli çıkış sunar.
/// - Çözünürlük değişirse veya monitör çıkarılırsa testi anında güvenli biçimde keser ve işaretleri başka ekrana taşımaz.
/// </summary>
public sealed class DisplayColorTestWindow : Window
{
    private readonly HardwareDevice _targetDisplay;
    private readonly IReadOnlyList<DisplayTestColor> _colorSequence;
    private readonly Func<HardwareDevice, Task<bool>> _connectivityChecker;
    private readonly Func<CompleteDisplayColorTestRequest, Task> _onTestFinished;

    private readonly Grid _rootGrid;
    private readonly Canvas _marksCanvas;
    private readonly Border _hudPanel;
    private readonly TextBlock _hudTitleText;
    private readonly TextBlock _hudStepText;
    private readonly TextBlock _hudMarksText;
    private readonly Button _toggleHudButton;
    private readonly Button _nextButton;

    // İşaret noktası basılı tutuldukça büyür; panele göre değil ekrandaki ölçüye göre saklanır.
    private const double SmallestDot = 14, LargestDot = 180, GrowthPerSecond = 90;
    private readonly List<double> _dotSizes = new();
    private readonly DispatcherTimer _growTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly System.Diagnostics.Stopwatch _held = new();
    private global::Windows.Foundation.Point _pressPoint;
    private Ellipse? _growing;

    private readonly DispatcherTimer _monitorWatchdogTimer;
    private readonly DispatcherTimer _timeoutTimer;
    private readonly DateTimeOffset _startedAtUtc = DateTimeOffset.UtcNow;
    private readonly HashSet<DisplayTestColor> _shownColors = new();
    private readonly HashSet<DisplayTestColor> _skippedColors = new();
    private readonly List<RawColorMark> _rawMarks = new();
    private readonly Dictionary<DisplayTestColor, DateTimeOffset> _colorTimestampMap = new();

    private int _currentColorIndex;
    private bool _isFinalized;
    private AppWindow? _appWindow;

    public DisplayColorTestWindow(
        HardwareDevice targetDisplay,
        IReadOnlyList<DisplayTestColor> colorSequence,
        Func<HardwareDevice, Task<bool>> connectivityChecker,
        Func<CompleteDisplayColorTestRequest, Task> onTestFinished)
    {
        _targetDisplay = targetDisplay;
        _colorSequence = colorSequence;
        _connectivityChecker = connectivityChecker;
        _onTestFinished = onTestFinished;

        Title = $"Ekran testi: {_targetDisplay.DisplayTitle}";

        _rootGrid = new Grid
        {
            Background = new SolidColorBrush(Colors.Black),
            IsTabStop = true,
            RequestedTheme = ElementTheme.Dark
        };

        _marksCanvas = new Canvas
        {
            IsHitTestVisible = false
        };

        _hudTitleText = new TextBlock
        {
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White)
        };

        _hudStepText = new TextBlock
        {
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 242, 242, 240)),
            TextWrapping = TextWrapping.Wrap
        };

        _hudMarksText = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 166, 166, 171))
        };

        var buttonsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                (_nextButton = CreateHudButton("Nokta yok, sonraki", (_, _) => AdvanceOrComplete(skippedCurrent: false))),
                CreateHudButton("Geri al", (_, _) => UndoLastMark()),
                CreateHudButton("Önceki renk", (_, _) => MoveColor(-1)),
                CreateHudButton("Bu rengi atla", (_, _) => AdvanceOrComplete(skippedCurrent: true)),
                CreateHudButton("Çık", async (_, _) =>
                    await FinalizeTestAsync(AttemptExecutionState.Cancelled, "Kullanıcı tam ekran renk kontrolünden çıktı."))
            }
        };

        var hudStack = new StackPanel { Spacing = 10, MaxWidth = 720 };
        hudStack.Children.Add(_hudTitleText);
        hudStack.Children.Add(_hudStepText);
        hudStack.Children.Add(_hudMarksText);
        hudStack.Children.Add(buttonsRow);

        _hudPanel = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(235, 28, 28, 31)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(255, 54, 54, 59)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(24, 18, 24, 18),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(16, 18, 16, 0),
            Child = hudStack
        };

        _toggleHudButton = new Button
        {
            Content = "Gizle (H)",
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12),
            Opacity = 0.72,
            Background = new SolidColorBrush(Color.FromArgb(170, 20, 20, 20)),
            Foreground = new SolidColorBrush(Colors.White)
        };
        _toggleHudButton.Click += (_, _) =>
        {
            _hudPanel.Visibility = _hudPanel.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
            _toggleHudButton.Content = _hudPanel.Visibility == Visibility.Visible ? "Gizle (H)" : "Göster (H)";
            _marksCanvas.Visibility = _hudPanel.Visibility;
            _rootGrid.Focus(FocusState.Programmatic);
        };

        // Arka plana tıklanınca kusur noktası işaretlemek için şeffaf yakalayıcı katman
        var clickSurface = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0))
        };
        clickSurface.PointerPressed += OnSurfacePointerPressed;
        clickSurface.PointerReleased += (_, _) => FinishDot();
        clickSurface.PointerCaptureLost += (_, _) => FinishDot();
        _growTimer.Tick += (_, _) => GrowDot();

        _rootGrid.Children.Add(clickSurface);
        _rootGrid.Children.Add(_marksCanvas);
        _rootGrid.Children.Add(_hudPanel);
        _rootGrid.Children.Add(_toggleHudButton);

        _rootGrid.KeyDown += OnRootKeyDown;
        Content = _rootGrid;

        _monitorWatchdogTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1.2)
        };
        _monitorWatchdogTimer.Tick += OnWatchdogTick;

        // B03: Hareketsizlik / test zaman aşımı koruması (5 dakika hareketsiz kalırsa ayrı TimedOut kaydı üretir ve kaynakları serbest bırakır)
        _timeoutTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(5)
        };
        _timeoutTimer.Tick += async (_, _) =>
        {
            _timeoutTimer.Stop();
            await FinalizeTestAsync(AttemptExecutionState.TimedOut, "Renk kontrolü 5 dakika boyunca tamamlanmadığı için zaman aşımıyla sonlandırıldı.");
        };

        Closed += async (_, _) =>
        {
            _growTimer.Stop();
            _monitorWatchdogTimer.Stop();
            _timeoutTimer.Stop();
            if (!_isFinalized)
            {
                await FinalizeTestAsync(AttemptExecutionState.Cancelled, "Test penceresi kapatıldı.");
            }
        };

        PositionOnTargetMonitorAndGoFullScreen();
        ApplyCurrentColor();
        _monitorWatchdogTimer.Start();
        _timeoutTimer.Start();
    }

    public void ActivateAndFocus()
    {
        Activate();
        _rootGrid.Focus(FocusState.Programmatic);
    }

    private void PositionOnTargetMonitorAndGoFullScreen()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        var disp = _targetDisplay.DisplayInfo;
        if (disp is not null && _appWindow is not null)
        {
            // Önce pencereyi hedef monitörün sol üst iç bölgesine taşı, ardından o monitörde FullScreen kipine geçir
            _appWindow.MoveAndResize(new RectInt32(
                disp.BoundsX + 40,
                disp.BoundsY + 40,
                Math.Max(640, disp.WidthPx - 80),
                Math.Max(480, disp.HeightPx - 80)));

            _appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
    }

    private async void OnWatchdogTick(object? sender, object e)
    {
        if (_isFinalized)
        {
            return;
        }

        var stillConnected = await _connectivityChecker(_targetDisplay);
        if (!stillConnected)
        {
            // A05 Kabul Kriteri: Ekran çıkarıldığında veya çözünürlük değiştiğinde test kesilir, işaretler yeni panele taşınmaz!
            await FinalizeTestAsync(
                AttemptExecutionState.InterruptedByHardwareChange,
                "Seçilen monitörün bağlantısı kesildi veya çözünürlük/yerleşim değişti. İşaretler başka ekrana taşınmadı.");
        }
    }

    private void OnSurfacePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(_rootGrid);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (_growing is not null) return;
        ((UIElement)sender).CapturePointer(e.Pointer);
        _pressPoint = point.Position;
        _growing = new Ellipse { StrokeThickness = 2.5, Stroke = new SolidColorBrush(MarkColor()) };
        _marksCanvas.Children.Add(_growing);
        _held.Restart();
        GrowDot();
        _growTimer.Start();
    }

    private void GrowDot()
    {
        if (_growing is null) return;
        double size = Math.Min(LargestDot, SmallestDot + _held.Elapsed.TotalSeconds * GrowthPerSecond);
        PlaceDot(_growing, _pressPoint.X, _pressPoint.Y, size);
    }

    private void FinishDot()
    {
        if (_growing is null) return;
        _growTimer.Stop();
        GrowDot();
        _dotSizes.Add(_growing.Width);
        _growing = null;
        var actualW = _rootGrid.ActualWidth > 0 ? _rootGrid.ActualWidth : 1920;
        var actualH = _rootGrid.ActualHeight > 0 ? _rootGrid.ActualHeight : 1080;
        AddMark(Math.Clamp(_pressPoint.X / actualW, 0d, 1d), Math.Clamp(_pressPoint.Y / actualH, 0d, 1d));
    }

    private static void PlaceDot(Ellipse dot, double x, double y, double size)
    {
        dot.Width = dot.Height = size;
        Canvas.SetLeft(dot, x - size / 2);
        Canvas.SetTop(dot, y - size / 2);
    }

    private Color MarkColor() => _colorSequence[_currentColorIndex] is DisplayTestColor.White or DisplayTestColor.Green
        ? Colors.Black : Colors.White;

    /// <summary>Konum 0–1 aralığındadır; ekran ölçeklemesinden bağımsız olarak panelin gerçek pikseline çevrilir.</summary>
    private void AddMark(double normX, double normY)
    {
        var disp = _targetDisplay.DisplayInfo;
        var panelW = disp?.WidthPx ?? 1920;
        var panelH = disp?.HeightPx ?? 1080;
        var pixelX = Math.Clamp((int)Math.Floor(normX * panelW), 0, Math.Max(0, panelW - 1));
        var pixelY = Math.Clamp((int)Math.Floor(normY * panelH), 0, Math.Max(0, panelH - 1));

        var currentColor = _colorSequence[_currentColorIndex];
        _shownColors.Add(currentColor);
        _skippedColors.Remove(currentColor);

        _rawMarks.Add(new RawColorMark(
            currentColor,
            pixelX,
            pixelY,
            panelW,
            panelH,
            DateTimeOffset.UtcNow));

        RedrawMarkers();
        UpdateHudTexts();
        _rootGrid.Focus(FocusState.Programmatic);
    }

    private async void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                e.Handled = true;
                await FinalizeTestAsync(AttemptExecutionState.Cancelled, "Kullanıcı Esc tuşuyla tam ekrandan çıktı.");
                break;
            case VirtualKey.Right:
            case VirtualKey.Space:
            case VirtualKey.Enter:
                e.Handled = true;
                AdvanceOrComplete(skippedCurrent: false);
                break;
            case VirtualKey.Left:
                e.Handled = true;
                MoveColor(-1);
                break;
            case VirtualKey.S:
                e.Handled = true;
                AdvanceOrComplete(skippedCurrent: true);
                break;
            case VirtualKey.Z:
            case VirtualKey.Back:
                e.Handled = true;
                UndoLastMark();
                break;
            case VirtualKey.H:
                e.Handled = true;
                _hudPanel.Visibility = _hudPanel.Visibility == Visibility.Visible
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                _toggleHudButton.Visibility = _hudPanel.Visibility;
                _toggleHudButton.Content = "Gizle (H)";
                _marksCanvas.Visibility = _hudPanel.Visibility;
                break;
        }
    }

    private void MoveColor(int delta)
    {
        var next = _currentColorIndex + delta;
        if (next >= 0 && next < _colorSequence.Count)
        {
            _currentColorIndex = next;
            ApplyCurrentColor();
        }
    }

    private async void AdvanceOrComplete(bool skippedCurrent)
    {
        var currentColor = _colorSequence[_currentColorIndex];
        if (skippedCurrent)
        {
            var hasMarksOnCurrent = _rawMarks.Any(m => m.Color == currentColor);
            if (!hasMarksOnCurrent)
            {
                _shownColors.Remove(currentColor);
                _skippedColors.Add(currentColor);
            }
        }
        else
        {
            _shownColors.Add(currentColor);
            _skippedColors.Remove(currentColor);
        }

        if (_currentColorIndex + 1 < _colorSequence.Count)
        {
            _currentColorIndex++;
            ApplyCurrentColor();
        }
        else
        {
            await FinalizeTestAsync(AttemptExecutionState.Completed, null);
        }
    }

    private void UndoLastMark()
    {
        if (_rawMarks.Count == 0)
        {
            return;
        }

        _rawMarks.RemoveAt(_rawMarks.Count - 1);
        _dotSizes.RemoveAt(_dotSizes.Count - 1);
        RedrawMarkers();
        UpdateHudTexts();
    }

    private void ApplyCurrentColor()
    {
        FinishDot();
        var color = _colorSequence[_currentColorIndex];
        _shownColors.Add(color);
        _colorTimestampMap[color] = DateTimeOffset.UtcNow;

        _rootGrid.Background = new SolidColorBrush(color switch
        {
            DisplayTestColor.Black => Color.FromArgb(255, 0, 0, 0),
            DisplayTestColor.White => Color.FromArgb(255, 255, 255, 255),
            DisplayTestColor.Red => Color.FromArgb(255, 255, 0, 0),
            DisplayTestColor.Green => Color.FromArgb(255, 0, 255, 0),
            DisplayTestColor.Blue => Color.FromArgb(255, 0, 0, 255),
            _ => Colors.Black
        });

        RedrawMarkers();
        UpdateHudTexts();
    }

    private void RedrawMarkers()
    {
        _marksCanvas.Children.Clear();
        var currentColor = _colorSequence[_currentColorIndex];
        var strokeColor = MarkColor();

        var actualW = _rootGrid.ActualWidth > 0 ? _rootGrid.ActualWidth : (_targetDisplay.DisplayInfo?.WidthPx ?? 1920);
        var actualH = _rootGrid.ActualHeight > 0 ? _rootGrid.ActualHeight : (_targetDisplay.DisplayInfo?.HeightPx ?? 1080);

        for (int i = 0; i < _rawMarks.Count; i++)
        {
            var mark = _rawMarks[i];
            var isCurrentColor = mark.Color == currentColor;
            // İçi boş halka: altındaki noktayı kapatmaz.
            var ring = new Ellipse
            {
                Stroke = new SolidColorBrush(strokeColor),
                StrokeThickness = isCurrentColor ? 2.5 : 1.5,
                Opacity = isCurrentColor ? 1.0 : 0.5
            };
            PlaceDot(ring, mark.NormalizedX * actualW, mark.NormalizedY * actualH, _dotSizes[i]);
            _marksCanvas.Children.Add(ring);
        }
    }

    private void UpdateHudTexts()
    {
        var currentColor = _colorSequence[_currentColorIndex];
        var colorTr = DisplayPointObservationFinding.ToTurkishColorName(currentColor);
        var disp = _targetDisplay.DisplayInfo;
        _hudTitleText.Text = $"{colorTr} ekran, {_currentColorIndex + 1} / {_colorSequence.Count}";
        _hudStepText.Text = "Ekranın tamamı aynı renk olmalı. Farklı renkte bir nokta görürseniz üstüne basın. Leke büyükse basılı tutun, halka büyür.";
        bool marked = _rawMarks.Any(m => m.Color == currentColor);
        _nextButton.Content = _currentColorIndex + 1 == _colorSequence.Count ? (marked ? "Bitir" : "Nokta yok, bitir") : marked ? "Sonraki renk" : "Nokta yok, sonraki";

        var mergedPreviewCount = Ekspertiz.Domain.Rules.DisplayPointDeduplicationRule.MergeMarksIntoFindings(_rawMarks).Count;
        _hudMarksText.Text = mergedPreviewCount == 0 ? "İşaretlenen nokta yok" : $"{mergedPreviewCount} nokta işaretlendi";
    }

    private async Task FinalizeTestAsync(AttemptExecutionState state, string? interruptionReason)
    {
        if (_isFinalized)
        {
            return;
        }

        _isFinalized = true;
        _monitorWatchdogTimer.Stop();
        _timeoutTimer.Stop();

        var disp = _targetDisplay.DisplayInfo;
        var resText = disp is not null ? $"{disp.WidthPx}x{disp.HeightPx} @ {disp.RefreshRateHz} Hz" : "Standart mod";
        var samples = new List<TimeSeriesSample>();

        foreach (var color in _colorSequence)
        {
            var colorTr = DisplayPointObservationFinding.ToTurkishColorName(color);
            var ts = _colorTimestampMap.TryGetValue(color, out var recordedTs) ? recordedTs : DateTimeOffset.UtcNow;
            var isSkipped = _skippedColors.Contains(color) && !_rawMarks.Any(m => m.Color == color);

            if (isSkipped)
            {
                samples.Add(new TimeSeriesSample(
                    TimestampUtc: ts,
                    MetricName: $"E1 {colorTr}",
                    Value: null, // B04: Eksik örnek sıfıra çevrilmez!
                    Unit: "adet",
                    Source: DataSourceKind.UserObservation,
                    ConditionLabel: $"{colorTr} (Atlandı)",
                    MissingSampleReason: "Kullanıcı rengi atladı"));
            }
            else if (_shownColors.Contains(color))
            {
                samples.Add(new TimeSeriesSample(
                    TimestampUtc: ts,
                    MetricName: $"E1 {colorTr}",
                    Value: _rawMarks.Count(m => m.Color == color),
                    Unit: "adet",
                    Source: DataSourceKind.UserObservation,
                    ConditionLabel: $"{colorTr} ({resText})"));
            }
        }

        var request = new CompleteDisplayColorTestRequest(
            DeviceId: _targetDisplay.DeviceId,
            StartedAtUtc: _startedAtUtc,
            EndedAtUtc: DateTimeOffset.UtcNow,
            ShownColors: _shownColors.ToList(),
            SkippedColors: _skippedColors.ToList(),
            RawMarks: _rawMarks.ToList(),
            GeneralObservationNote: null,
            ExecutionState: state,
            InterruptionReason: interruptionReason,
            StepSamples: samples);

        try
        {
            await _onTestFinished(request);
        }
        finally
        {
            try
            {
                if (_appWindow is not null && _appWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
                {
                    _appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
                }
                Close();
            }
            catch
            {
            }
        }
    }

    private static Button CreateHudButton(string text, RoutedEventHandler onClick)
    {
        var btn = new Button
        {
            Content = text,
            FontSize = 13.5,
            Padding = new Thickness(14, 8, 14, 8),
            Background = new SolidColorBrush(Color.FromArgb(255, 54, 54, 59)),
            Foreground = new SolidColorBrush(Colors.White)
        };
        btn.Click += onClick;
        return btn;
    }
}
