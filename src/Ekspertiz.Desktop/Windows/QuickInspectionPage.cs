using System.Diagnostics;
using Ekspertiz.Application.Services;
using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Microsoft.UI;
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
/// Faz C — Satıcı Yanında 3-5 Dakikalık Hızlı Ekspertiz Penceresi (C01 - C08).
/// - Üst barda geçen süre (kullanıcı beklemeleri dahil), 275 sn hedef ve 300 sn kısmi rapor sayacı ile her an görünür [Durdur] düğmesi yer alır.
/// - 300. saniyeye ulaşıldığında oturum henüz bitmemişse tamamlanan testleri koruyarak otomatik kısmi özeti (C08) açar ve "Kaldığım Yerden Devam Et" seçeneği sunar.
/// - K1 Klavye kontrolünde hiçbir TextBox veya metin kaydı yoktur; yalnızca hedef örnek tuşların KeyDown (Basma) ve KeyUp (Bırakma) sinyalleri doğrulanır.
/// </summary>
public sealed class QuickInspectionPage : TestPage
{
    private readonly InspectionCoordinator _coordinator;
    private readonly Action _onSessionUpdated;

    private readonly Grid _rootGrid;
    private readonly TextBlock _timerBadgeText;
    private readonly TextBlock _phaseStepTitleText;
    private readonly Button _alwaysVisibleStopButton;
    private readonly ContentControl _stageHost;

    private readonly DispatcherTimer _masterClockTimer;
    private EventHandler<object>? _renderHandler;
    private void StopGraphics()
    {
        if (_renderHandler is null) return;
        CompositionTarget.Rendering -= _renderHandler;
        _renderHandler = null;
    }
    private CancellationTokenSource? _automatedStepCts;

    private bool _isSummaryStageOpen;
    private bool _starting;
    private bool _closed;
    private bool _partialTimeoutTriggered;
    private bool _resumeMode;

    // K1 klavye durumu (metin saklanmaz!)
    private sealed class KeySlotState
    {
        public required string Group { get; init; }
        public required string Label { get; init; }
        public required VirtualKey Key { get; init; }
        public VirtualKey? AlternateKey { get; init; }
        public bool DownSeen { get; set; }
        public bool UpSeen { get; set; }
        public bool SuspiciousRetryRequested { get; set; }
        public bool Skipped { get; set; }
        public Border? TileBorder { get; set; }
        public TextBlock? StatusLabel { get; set; }
    }

    private readonly List<KeySlotState> _keyboardSlots = new();
    private DateTimeOffset _currentInteractiveStepStartUtc;

    private readonly HardwareDevice? _singleDevice;

    public QuickInspectionPage(InspectionCoordinator coordinator, Action onSessionUpdated, HardwareDevice? singleDevice = null)
    {
        _coordinator = coordinator;
        _onSessionUpdated = onSessionUpdated;

        _singleDevice = singleDevice;
        Title = singleDevice == null ? "pCheck-up  /  Hızlı test" : "pCheck-up  /  Donanım testi";

        _rootGrid = new Grid
        {
            RequestedTheme = ElementTheme.Light,
            Background = Theme.Brush(Theme.Background),
            RowSpacing = 12,
            Padding = new Thickness(16, 16, 16, 0),
            IsTabStop = true
        };
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Üst Sayaç ve Her Zaman Görünür Durdurma Çubuğu (C01: "Durdurmayı görünür tut")
        _phaseStepTitleText = new TextBlock
        {
            Text = "C01 — Hazırlık ve Fiziksel Güvenlik Kontrolü",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Theme.Brush(Theme.Ink)
        };

        _timerBadgeText = new TextBlock
        {
            FontSize = 13,
            Foreground = Theme.Brush(Theme.Muted)
        };

        _alwaysVisibleStopButton = new Button
        {
            Width = 32, Height = 32, MinWidth = 0, MinHeight = 0, CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(1.25),
            VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(0)
        };
        SetStopIcon(true);
        _alwaysVisibleStopButton.Click += async (_, _) => await StopAndOpenPartialOrCancelledSummaryAsync();

        var topHeaderGrid = new Grid();
        topHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topHeaderGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Spacing = 4 };
        titleStack.Children.Add(_phaseStepTitleText);
        titleStack.Children.Add(_timerBadgeText);

        Grid.SetColumn(titleStack, 0);

        topHeaderGrid.Children.Add(titleStack);


        var headerBorder = topHeaderGrid;

        _stageHost = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };

        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_alwaysVisibleStopButton, 1);
        header.Children.Add(headerBorder);
        header.Children.Add(_alwaysVisibleStopButton);
        var scroll = new ScrollViewer { Content = _stageHost, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
        _stageHost.RegisterPropertyChangedCallback(ContentControl.ContentProperty, (_, _) =>
            DispatcherQueue.TryEnqueue(() => scroll.ChangeView(null, 0, null, true)));
        Grid.SetRow(scroll, 1);
        _rootGrid.Children.Add(WrapInCard(header));
        _rootGrid.Children.Add(scroll);

        _rootGrid.KeyDown += OnWindowKeyDown;
        _rootGrid.KeyUp += OnWindowKeyUp;

        Content = _rootGrid;

        _masterClockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _masterClockTimer.Tick += OnMasterClockTick;

        Closed += () =>
        {
            _closed = true;
            _masterClockTimer.Stop();
            StopGraphics();
            SoundPlayer.Stop();
            _automatedStepCts?.Cancel();
        };

        // Test daha önce yapıldıysa menüden gelen kullanıcı sonuç panosunu görür.
        if (singleDevice == null && _coordinator.CurrentSession?.LatestQuickInspection is { SummaryOpenedAtUtc: not null } last)
            BuildC08SummaryStage(last);
        else if (singleDevice == null) BuildC01PreparationStage();
        else
        {
            _timerBadgeText.Visibility = Visibility.Collapsed;
            BuildC05GraphicsStage();
        }
    }

    private bool Running => !_isSummaryStageOpen && _masterClockTimer.IsEnabled;

    public override string? LeaveWarning => Running ? "Hızlı test sürüyor. Çıkarsanız biten adımlar kaydedilir, sonra kaldığınız yerden devam edebilirsiniz." : null;

    public override Task PrepareToLeaveAsync() => Running ? StopAndOpenPartialOrCancelledSummaryAsync() : Task.CompletedTask;

    /// <summary>Hızlı testte yalnızca test sürerken görünür; başka sayfaya yan menüden geçilir.</summary>
    private void SetStopIcon(bool close)
    {
        _alwaysVisibleStopButton.Visibility = close && _singleDevice == null ? Visibility.Collapsed : Visibility.Visible;
        close |= _singleDevice != null;
        var label = close ? "Kapat" : "Hızlı testi durdur";
        var color = new SolidColorBrush(close ? Theme.Ink : Theme.Bad);
        _alwaysVisibleStopButton.BorderBrush = color;
        _alwaysVisibleStopButton.Content = close
            ? new FontIcon { Glyph = "\uE8BB", FontSize = 11, Foreground = color }
            : new Rectangle { Width = 10, Height = 10, RadiusX = 1.5, RadiusY = 1.5, Fill = color };
        foreach (var state in new[] { "PointerOver", "Pressed" })
        {
            _alwaysVisibleStopButton.Resources["ButtonBackground" + state] = new SolidColorBrush(Color.FromArgb(28, color.Color.R, color.Color.G, color.Color.B));
            _alwaysVisibleStopButton.Resources["ButtonBorderBrush" + state] = color;
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_alwaysVisibleStopButton, label);
        ToolTipService.SetToolTip(_alwaysVisibleStopButton, label);
    }

    private async void OnMasterClockTick(object? sender, object e)
    {
        var elapsed = _coordinator.GetQuickInspectionElapsedSeconds();
        var mm = elapsed / 60;
        var ss = elapsed % 60;
        _timerBadgeText.Text = $"{mm:00}:{ss:00}  /  {QuickInspectionScoringRule.TimeLimitSeconds / 60:00}:00";

        // C08 Kabul Kriteri 1: Süre dolduğunda bitmemiş oturum için kısmi özet otomatik açılır!
        if (!_closed && !_isSummaryStageOpen && !_partialTimeoutTriggered && elapsed >= QuickInspectionScoringRule.TimeLimitSeconds)
        {
            _partialTimeoutTriggered = true;
            SoundPlayer.Stop();
            _masterClockTimer.Stop();
            StopGraphics();
            _automatedStepCts?.Cancel();

            var summary = await _coordinator.FinalizeOrOpenQuickSummaryAsync(isPartialAt300s: true);
            _onSessionUpdated();
            BuildC08SummaryStage(summary);
        }
    }

    // =========================================================================
    // C01 — HAZIRLIK VE TEHLİKE BEYANI (0 - 20 sn)
    // =========================================================================
    private void BuildC01PreparationStage()
    {
        _isSummaryStageOpen = false;
        _keyboardSlots.Clear();
        SetStopIcon(true);
        _phaseStepTitleText.Text = "Hızlı test";
        _timerBadgeText.Text = $"{TestGuide.QuickCodes.Length} kontrol, yaklaşık 5 dakika";

        var openWorkCheck = new CheckBox
        {
            Content = "Açık belgelerimi kaydettim ve hızlı testi onaylıyorum.",
            IsChecked = false,
            Foreground = Theme.Brush(Theme.Ink)
        };

        var hazardYes = new RadioButton { Content = "Evet, var", GroupName = "tehlike", MinWidth = 0 };
        var hazardNo = new RadioButton { Content = "Hayır, yok", GroupName = "tehlike", MinWidth = 0 };
        var hazardNoteBox = new TextBox
        {
            Header = "Ne gördünüz?",
            PlaceholderText = "Örnek: pil şişmiş, kapak kalkmış",
            Visibility = Visibility.Collapsed
        };
        var hazardAdvice = CreateBody("Bu durumda test başlamaz, sonuç tehlikeli olarak kaydedilir. Cihazı prizden çekin.");
        hazardAdvice.Foreground = Theme.Brush(Theme.Bad);
        hazardAdvice.Visibility = Visibility.Collapsed;

        var restrictionInfo = new Border
        {
            Background = Theme.Brush(Theme.Inner),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14),
            Child = new TextBlock
            {
                Text = "İlk beş kontrol kendi kendine yapılır. Ardından grafik ölçülür; ekran, klavye, fare ve hoparlör için yardımınız istenir. Diske yazılmaz. Atlanan veya ölçülemeyen kontroller arıza sayılmaz.",
                Foreground = Theme.Brush(Theme.Ink),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13
            }
        };

        var startBtn = CreatePrimaryButton("Testi başlat", async (_, _) =>
        {
            if (_starting) return;
            _starting = true;
            try
            {
                _resumeMode = false;
                _partialTimeoutTriggered = false;
                var summary = await _coordinator.StartOrResumeQuickInspectionAsync(
                    visiblePhysicalHazardDeclared: hazardYes.IsChecked == true,
                    hazardNote: hazardNoteBox.Text,
                    resumeFromPartial: false);

                _onSessionUpdated();

                if (_closed) return;
                if (summary.BlockedByHazardDeclaration)
                {
                    BuildC08SummaryStage(summary);
                    return;
                }

                SetStopIcon(false);
                _masterClockTimer.Start();
                await RunC02ToC04AutomatedStageAsync(skipCompleted: false);
            }
            catch (Exception ex) { _timerBadgeText.Text = ex.Message; }
            finally { _starting = false; }
        });

        var stack = new StackPanel { Spacing = 14 };
        stack.Children.Add(CreateCardTitle("Başlamadan önce"));
        stack.Children.Add(restrictionInfo);
        void Refresh()
        {
            startBtn.IsEnabled = openWorkCheck.IsChecked == true && (hazardYes.IsChecked == true || hazardNo.IsChecked == true);
            hazardNoteBox.Visibility = hazardAdvice.Visibility = hazardYes.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }
        startBtn.IsEnabled = false;
        openWorkCheck.Checked += (_, _) => Refresh();
        openWorkCheck.Unchecked += (_, _) => Refresh();
        hazardYes.Checked += (_, _) => Refresh();
        hazardNo.Checked += (_, _) => Refresh();
        stack.Children.Add(openWorkCheck);
        stack.Children.Add(CreateBody("Cihazda şişmiş pil, sıvı teması, yanık kokusu, açık kablo veya aşırı ısınma var mı?"));
        stack.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, Children = { hazardNo, hazardYes } });
        stack.Children.Add(hazardAdvice);
        stack.Children.Add(hazardNoteBox);
        stack.Children.Add(startBtn);

        _stageHost.Content = Page(WrapInCard(stack), Guide("Hızlı test ne ölçer?", TestGuide.QuickCodes));
    }

    // =========================================================================
    // C02, C03, C04 — OTOMATİK SİSTEM, DİSK/PİL, İŞLEMCİ/RAM ADIMLARI (20 - 120 sn)
    // =========================================================================
    private async Task RunC02ToC04AutomatedStageAsync(bool skipCompleted)
    {
        _phaseStepTitleText.Text = "Sistem, disk, pil, işlemci ve bellek";

        var progressRing = new ProgressRing { IsActive = true, Width = 42, Height = 42 };
        var liveStepLabel = new TextBlock
        {
            Text = "Otomatik kontroller başlatılıyor...",
            FontSize = 15,
            Foreground = Theme.Brush(Theme.Ink),
            TextWrapping = TextWrapping.Wrap
        };

        var resultsLog = new StackPanel { Spacing = 8 };
        var container = new StackPanel { Spacing = 16 };
        container.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Children = { progressRing, liveStepLabel }
        });

        _stageHost.Content = Page(WrapInCard(container), resultsLog,
            Guide("Bu adım ne ölçer?", "A1", "D1", "B1", "İ1", "R1"));

        _automatedStepCts?.Cancel();
        _automatedStepCts = new CancellationTokenSource();

        var stepReporter = new Progress<string>(msg =>
        {
            DispatcherQueue.TryEnqueue(() => liveStepLabel.Text = msg);
        });

        try
        {
            await _coordinator.RunQuickAutomatedStepsC02ToC04Async(skipCompleted, stepReporter, _automatedStepCts.Token);
            _onSessionUpdated();

            if (_isSummaryStageOpen)
            {
                return; // 300 sn zaman aşımı devreye girdiyse çık
            }

            // Otomatik sonuçların kısa özetini gösterip 1.2 sn içinde veya düğmeyle C05 Grafik adımına geç
            progressRing.IsActive = false;
            progressRing.Visibility = Visibility.Collapsed;
            liveStepLabel.Text = "Sistem, disk, pil, işlemci ve bellek kontrolü bitti.";

            resultsLog.Children.Add(ExpectedResultsPanel.Build(_coordinator.CurrentSession?.Attempts, "A1", "D1", "B1", "İ1", "R1"));

            var nextToGpuBtn = CreatePrimaryButton("Grafik testine geç", (_, _) => BuildC05GraphicsStage());
            container.Children.Insert(1, nextToGpuBtn);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            progressRing.IsActive = false;
            liveStepLabel.Text = $"Hızlı test tamamlanamadı. {ex.Message}";
            container.Children.Add(CreatePrimaryButton("Yeniden dene", async (_, _) => await RunC02ToC04AutomatedStageAsync(true)));
        }
    }

    // =========================================================================
    // C05 — GRAFİK HAFİF SAHNE VE ETKİN HZ KONTROLÜ (G1 / 120 - 145 sn)
    // =========================================================================
    private void BuildC05GraphicsStage()
    {
        if (_resumeMode && _coordinator.HasValidCompletedAttempt("G1"))
        {
            BuildC06DisplayFiveColorStage();
            return;
        }

        _currentInteractiveStepStartUtc = DateTimeOffset.UtcNow;
        _phaseStepTitleText.Text = "Grafik akıcılığı";

        var session = _coordinator.CurrentSession;
        var gpus = session?.Devices.Where(d => d.Category == HardwareCategory.Graphics).ToList() ?? new List<HardwareDevice>();
        var gpuNames = gpus.Count > 0 ? string.Join("  +  ", gpus.Select(g => g.DisplayTitle)) : "Standart Grafik Bağdaştırıcısı";
        var primaryDisp = session?.Devices.FirstOrDefault(d => d.Category == HardwareCategory.Display && d.DisplayInfo is not null)?.DisplayInfo;
        var resText = primaryDisp is not null
            ? $"Ekran {primaryDisp.WidthPx}×{primaryDisp.HeightPx}, {primaryDisp.RefreshRateHz} Hz"
            : "Aktif Masaüstü Çıkışı";

        var sceneCanvas = new Canvas
        {
            Height = 200,
            Background = new SolidColorBrush(Color.FromArgb(255, 244, 241, 232))
        };

        var orb1 = new Ellipse { Width = 46, Height = 46, Fill = new SolidColorBrush(Color.FromArgb(255, 0x87, 0xA9, 0x6B)) };
        var orb2 = new Ellipse { Width = 34, Height = 34, Fill = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xA9, 0x3C)) };
        var bar = new Rectangle { Width = 16, Height = 170, Fill = new SolidColorBrush(Color.FromArgb(255, 0x5A, 0x3E, 0x2B)), RadiusX = 4, RadiusY = 4 };
        Canvas.SetTop(orb1, 45);
        Canvas.SetTop(orb2, 115);
        Canvas.SetTop(bar, 15);
        sceneCanvas.Children.Add(bar);
        sceneCanvas.Children.Add(orb1);
        sceneCanvas.Children.Add(orb2);

        var fpsText = new TextBlock
        {
            Text = "Ölçülüyor…",
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Theme.Brush(Theme.Ink)
        };

        var firstMotion = new TranslateTransform();
        var secondMotion = new TranslateTransform();
        var sweepMotion = new TranslateTransform();
        orb1.RenderTransform = firstMotion;
        orb2.RenderTransform = secondMotion;
        bar.RenderTransform = sweepMotion;
        var sw = Stopwatch.StartNew();
        var intervals = new Queue<double>();
        double previousMs = 0, lastUpdate = 0;
        BenchmarkSeries? FrameTimes() => intervals.Count < 30 ? null :
            new BenchmarkSeries("WinUI çizim aralığı", "ms", intervals.ToArray());
        // Düz renkli kareler çizilip geri okunur; kenar yumuşatması sayılmasın diye yalnızca iç bölge denetlenir.
        Color[] cardColors = [Color.FromArgb(255, 255, 0, 0), Color.FromArgb(255, 0, 255, 0), Color.FromArgb(255, 0, 0, 255),
            Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 128, 128, 128), Color.FromArgb(255, 0, 0, 0)];
        var colorCard = new Grid { Height = 48 };
        foreach (var color in cardColors)
        {
            var cell = new Border { Background = new SolidColorBrush(color) };
            Grid.SetColumn(cell, colorCard.ColumnDefinitions.Count);
            colorCard.ColumnDefinitions.Add(new ColumnDefinition());
            colorCard.Children.Add(cell);
        }
        var progress = new ProgressBar { Maximum = 6000 };
        var resultHost = new StackPanel { Spacing = 16 };
        var rowsHost = new StackPanel();
        bool finished = false;
        async Task FinishAsync()
        {
            if (finished || _closed) return;
            finished = true;
            var startedAt = _currentInteractiveStepStartUtc;
            StopGraphics();
            Ekspertiz.Application.Interfaces.GraphicsRenderCheck? check = null;
            try { check = await CheckRenderedColorsAsync(colorCard, cardColors); }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException) { }
            if (_closed || _isSummaryStageOpen) return;
            double fps = intervals.Count >= 30 ? 1000 / intervals.Average() : 0;
            async Task<DiagnosticAttempt> RecordAsync(bool artifact)
            {
                var saved = await _coordinator.RecordGraphicsQuickCheckG1Async(fps, userConfirmedSmooth: !artifact,
                    userReportedArtifact: artifact, startedAt, frameTimes: FrameTimes(), selectedDevice: _singleDevice, renderCheck: check);
                _onSessionUpdated();
                return saved;
            }
            void Show(DiagnosticAttempt attempt, bool canReport)
            {
                resultHost.Children.Clear();
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                actions.Children.Add(CreatePrimaryButton(_singleDevice != null ? "Parçaya dön" : "Ekran testine geç", (_, _) => BuildC06DisplayFiveColorStage()));
                if (canReport)
                    actions.Children.Add(CreateSecondaryButton("Titreme gördüm", async (_, _) => Show(await RecordAsync(true), false)));
                resultHost.Children.Add(actions);
                rowsHost.Children.Clear();
                rowsHost.Children.Add(ExpectedResultsPanel.Build(ExpectedResultRule.Build("G1", attempt)));
            }
            try
            {
                var result = await RecordAsync(false);
                if (_closed || _isSummaryStageOpen) return;
                progress.Visibility = Visibility.Collapsed;
                Show(result, true);
            }
            catch (Exception ex) { fpsText.Text = $"Sonuç kaydedilemedi. {ex.Message}"; }
        }
        StopGraphics();
        _renderHandler = (_, _) =>
        {
            var width = sceneCanvas.ActualWidth;
            if (width < 100) { previousMs = 0; return; }
            double now = sw.Elapsed.TotalMilliseconds;
            progress.Value = now;
            if (now >= 6000) { _ = FinishAsync(); return; }
            double x = 5 + (width - 58) * (.5 + .5 * Math.Sin(now * .0018));
            firstMotion.X = x;
            secondMotion.X = width - x - 40;
            sweepMotion.X = (now * .21) % (width - 20);
            if (now < 500) return;
            if (previousMs > 0 && now > previousMs)
            {
                intervals.Enqueue(now - previousMs);
                if (intervals.Count > 4096) intervals.Dequeue();
            }
            previousMs = now;
            if (now - lastUpdate < 500 || intervals.Count < 30) return;
            lastUpdate = now;
            var measuredFps = 1000 / intervals.Average();
            fpsText.Text = $"{measuredFps:0} kare/sn   •   {resText}";
        };
        CompositionTarget.Rendering += _renderHandler;
        sceneCanvas.Unloaded += (_, _) => StopGraphics();

        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(CreateCardTitle(gpuNames));
        stack.Children.Add(CreateBody("Altı saniye boyunca kare hızı ölçülür, ardından çizilen renkler denetlenir. Sonucu bilgisayar kendisi verir."));
        stack.Children.Add(fpsText);
        stack.Children.Add(progress);
        stack.Children.Add(resultHost);
        stack.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderBrush = Theme.Brush(Theme.Line),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Children = { sceneCanvas, colorCard } }
        });

        _stageHost.Content = Page(WrapInCard(stack), rowsHost, Guide("Bu adım ne ölçer?", "G1"));
    }

    private static async Task<Ekspertiz.Application.Interfaces.GraphicsRenderCheck?> CheckRenderedColorsAsync(FrameworkElement card, Color[] colors)
    {
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await bitmap.RenderAsync(card);
        int width = bitmap.PixelWidth, height = bitmap.PixelHeight;
        if (width < colors.Length * 20 || height < 20) return null;
        var buffer = await bitmap.GetPixelsAsync();
        var pixels = new byte[buffer.Length];
        using (var reader = global::Windows.Storage.Streams.DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
        int total = 0, wrong = 0;
        double cell = width / (double)colors.Length;
        for (int c = 0; c < colors.Length; c++)
            for (int y = 4; y < height - 4; y++)
                for (int x = (int)(c * cell) + 5; x < (int)((c + 1) * cell) - 5; x++)
                {
                    int at = (y * width + x) * 4; // BGRA
                    total++;
                    if (Math.Abs(pixels[at] - colors[c].B) > 2 || Math.Abs(pixels[at + 1] - colors[c].G) > 2 ||
                        Math.Abs(pixels[at + 2] - colors[c].R) > 2) wrong++;
                }
        return new(total, wrong);
    }

    // =========================================================================
    // C06 — EKRAN BEŞ RENK KONTROLÜ (E1 / 145 - 205 sn — Faz A'daki E1 akışını kullanır!)
    // =========================================================================
    private void BuildC06DisplayFiveColorStage()
    {
        if (_singleDevice != null) { Close(); return; }
        if (_resumeMode && _coordinator.HasValidCompletedAttempt("E1"))
        {
            BuildC07KeyboardStage();
            return;
        }

        _phaseStepTitleText.Text = "Ekran renkleri";

        var displays = _coordinator.CurrentSession?.Devices
            .Where(d => d.Category == HardwareCategory.Display && d.ConnectionStatus == DeviceConnectionStatus.Connected && d.DisplayInfo is not null)
            .ToList() ?? new List<HardwareDevice>();

        var targetDisplay = displays.FirstOrDefault(d => d.DisplayInfo!.IsPrimary) ?? displays.FirstOrDefault();

        var desc = new TextBlock
        {
            Text = targetDisplay is not null
                ? "Önce ekranı kuru bir bezle silin; toz, ölü piksele benzer. Beş düz renk açılır. Her renkte bir nokta görüp görmediğiniz sorulur.\n" +
                  "Bilgisayar ölü pikseli kendisi algılayamaz: ekrana gönderdiği görüntüyü bilir, panelin ne gösterdiğini bilemez."
                : "Aktif ekran koordinatı bulunamadı; klavye adımına geçebilirsiniz.",
            Foreground = Theme.Brush(Theme.Ink),
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap
        };

        var openFiveColorBtn = CreatePrimaryButton("Renk testini aç", (_, _) =>
        {
            if (targetDisplay is null)
            {
                BuildC07KeyboardStage();
                return;
            }

            var testWin = new DisplayColorTestWindow(
                targetDisplay,
                _coordinator.GetStandardFiveColors(),
                dev => _coordinator.IsDisplayStillConnectedAsync(dev),
                async req =>
                {
                    await _coordinator.RecordDisplayColorTestAsync(req);
                    _onSessionUpdated();
                    if (!_isSummaryStageOpen)
                    {
                        DispatcherQueue.TryEnqueue(BuildC07KeyboardStage);
                    }
                });

            MainWindow.Shell.OpenFullScreen(testWin);
        });

        var skipDisplayBtn = CreateSecondaryButton("Ekranı atla", async (_, _) =>
        {
            if (targetDisplay is not null)
            {
                var allColors = _coordinator.GetStandardFiveColors();
                await _coordinator.RecordDisplayColorTestAsync(new CompleteDisplayColorTestRequest(
                    DeviceId: targetDisplay.DeviceId,
                    StartedAtUtc: DateTimeOffset.UtcNow,
                    EndedAtUtc: DateTimeOffset.UtcNow,
                    ShownColors: Array.Empty<DisplayTestColor>(),
                    SkippedColors: allColors,
                    RawMarks: Array.Empty<RawColorMark>(),
                    GeneralObservationNote: null,
                    ExecutionState: AttemptExecutionState.Completed));
                _onSessionUpdated();
            }
            BuildC07KeyboardStage();
        });

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(openFiveColorBtn);
        row.Children.Add(skipDisplayBtn);

        var stack = new StackPanel { Spacing = 16 };
        stack.Children.Add(CreateCardTitle("Ölü piksel ve leke"));
        stack.Children.Add(desc);
        stack.Children.Add(row);

        _stageHost.Content = Page(WrapInCard(stack), Guide("Bu adım ne ölçer?", "E1"));
    }

    // =========================================================================
    // C07 — KLAVYE BASMA VE BIRAKMA KONTROLÜ (K1 / 205 - 255 sn — METİN SAKLANMAZ!)
    // =========================================================================
    private void BuildC07KeyboardStage()
    {
        if (_resumeMode && _coordinator.HasValidCompletedAttempt("K1"))
        {
            BuildMouseStage();
            return;
        }

        _currentInteractiveStepStartUtc = DateTimeOffset.UtcNow;
        _phaseStepTitleText.Text = "Klavye";
        _keyboardSlots.Clear();

        // Bütün tuşlar denendiyse 14 tuşluk kontrol o sonucun yerine geçmez; adım yine de gösterilir.
        if (_coordinator.HasFullKeyboardResult)
        {
            var done = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    CreateCardTitle("Klavye"), CreateBody("Bu oturumda bütün tuşları zaten denediniz. O sonuç kullanılacak."),
                    Row(CreatePrimaryButton("Fare testine geç", (_, _) => BuildMouseStage()), CreateSecondaryButton("Yeniden dene", (_, _) => OpenFullKeyboardTest()))
                }
            };
            _stageHost.Content = Page(WrapInCard(done), Guide("Bu adım ne ölçer?", "K1"));
            return;
        }

        _keyboardSlots.AddRange(new[]
        {
            new KeySlotState { Group = "Harf", Label = "A", Key = VirtualKey.A },
            new KeySlotState { Group = "Harf", Label = "S", Key = VirtualKey.S },
            new KeySlotState { Group = "Harf", Label = "K", Key = VirtualKey.K },
            new KeySlotState { Group = "Rakam", Label = "1", Key = VirtualKey.Number1, AlternateKey = VirtualKey.NumberPad1 },
            new KeySlotState { Group = "Rakam", Label = "5", Key = VirtualKey.Number5, AlternateKey = VirtualKey.NumberPad5 },
            new KeySlotState { Group = "Rakam", Label = "0", Key = VirtualKey.Number0, AlternateKey = VirtualKey.NumberPad0 },
            new KeySlotState { Group = "Kontrol", Label = "Boşluk (Space)", Key = VirtualKey.Space },
            new KeySlotState { Group = "Kontrol", Label = "Enter", Key = VirtualKey.Enter },
            new KeySlotState { Group = "Kontrol", Label = "Silme (Backspace)", Key = VirtualKey.Back },
            new KeySlotState { Group = "Kontrol", Label = "Shift", Key = VirtualKey.Shift, AlternateKey = VirtualKey.LeftShift },
            new KeySlotState { Group = "Yön", Label = "↑ Yukarı", Key = VirtualKey.Up },
            new KeySlotState { Group = "Yön", Label = "↓ Aşağı", Key = VirtualKey.Down },
            new KeySlotState { Group = "Yön", Label = "← Sol", Key = VirtualKey.Left },
            new KeySlotState { Group = "Yön", Label = "→ Sağ", Key = VirtualKey.Right }
        });

        var privacyBanner = new TextBlock
        {
            Text = "Aşağıdaki tuşlara basıp bırakın. Yazdıklarınız kaydedilmez, atlanan tuş arızalı sayılmaz.",
            Foreground = Theme.Brush(Theme.Ink),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        };

        var tilesWrap = new Grid { RowSpacing = 10, ColumnSpacing = 10 };
        for (var c = 0; c < 4; c++)
        {
            tilesWrap.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (var r = 0; r < 4; r++)
        {
            tilesWrap.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (var idx = 0; idx < _keyboardSlots.Count; idx++)
        {
            var slot = _keyboardSlots[idx];
            var statusLbl = new TextBlock
            {
                Text = "Bekleniyor",
                FontSize = 11.5,
                Foreground = Theme.Brush(Theme.Ink)
            };

            var tile = new Border
            {
                Background = Theme.Brush(Theme.Inner),
                BorderBrush = Theme.Brush(Theme.Line),
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Child = new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"{slot.Group} • {slot.Label}",
                            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                            FontSize = 14,
                            Foreground = Theme.Brush(Theme.Ink)
                        },
                        statusLbl
                    }
                }
            };

            slot.TileBorder = tile;
            slot.StatusLabel = statusLbl;

            Grid.SetRow(tile, idx / 4);
            Grid.SetColumn(tile, idx % 4);
            tilesWrap.Children.Add(tile);
        }

        var retrySuspiciousBtn = CreateSecondaryButton("Eksik tuşları sıfırla", (_, _) =>
        {
            foreach (var s in _keyboardSlots.Where(k => k.DownSeen != k.UpSeen))
            {
                s.DownSeen = false;
                s.UpSeen = false;
                s.SuspiciousRetryRequested = true;
                RefreshKeySlotVisual(s);
            }
            _rootGrid.Focus(FocusState.Programmatic);
        });

        var completeKbBtn = CreatePrimaryButton("Fare testine geç", async (_, _) =>
        {
            await SaveKeyboardResultsAndFinishAsync();
        });

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(completeKbBtn);
        row.Children.Add(retrySuspiciousBtn);
        row.Children.Add(CreateSecondaryButton("Bütün tuşları dene", (_, _) => OpenFullKeyboardTest()));

        var stack = new StackPanel { Spacing = 14 };
        stack.Children.Add(CreateCardTitle("Tuş tepkileri"));
        stack.Children.Add(privacyBanner);
        stack.Children.Add(tilesWrap);
        stack.Children.Add(row);

        _stageHost.Content = Page(WrapInCard(stack), Guide("Bu adım ne ölçer?", "K1"));
        _rootGrid.Focus(FocusState.Programmatic);
    }

    private void OnWindowKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_keyboardSlots.Count == 0 || _isSummaryStageOpen)
        {
            return;
        }

        var matched = FindMatchingKeySlot(e.Key);
        if (matched is not null)
        {
            e.Handled = true;
            matched.DownSeen = true;
            RefreshKeySlotVisual(matched);
        }
    }

    private async void OnWindowKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (_keyboardSlots.Count == 0 || _isSummaryStageOpen)
        {
            return;
        }

        var matched = FindMatchingKeySlot(e.Key);
        if (matched is not null)
        {
            e.Handled = true;
            matched.UpSeen = true;
            RefreshKeySlotVisual(matched);

            // Tüm örnek tuşlar basılıp bırakıldıysa sıradaki adıma geç.
            if (_keyboardSlots.All(k => k.DownSeen && k.UpSeen))
            {
                await SaveKeyboardResultsAndFinishAsync();
            }
        }
    }

    private KeySlotState? FindMatchingKeySlot(VirtualKey pressed)
    {
        if (pressed is VirtualKey.LeftShift or VirtualKey.RightShift)
        {
            pressed = VirtualKey.Shift;
        }

        return _keyboardSlots.FirstOrDefault(s => s.Key == pressed || s.AlternateKey == pressed);
    }

    private static void RefreshKeySlotVisual(KeySlotState slot)
    {
        if (slot.TileBorder is null || slot.StatusLabel is null)
        {
            return;
        }

        if (slot.DownSeen && slot.UpSeen)
        {
            slot.TileBorder.Background = Theme.Brush(Theme.GoodFill);
            slot.TileBorder.BorderBrush = Theme.Brush(Theme.Good);
            slot.StatusLabel.Text = "Çalışıyor";
            slot.StatusLabel.Foreground = Theme.Brush(Theme.Ink);
        }
        else if (slot.DownSeen || slot.UpSeen)
        {
            slot.TileBorder.Background = Theme.Brush(Theme.WarnFill);
            slot.TileBorder.BorderBrush = Theme.Brush(Theme.Warn);
            slot.StatusLabel.Text = "Bırakma algılanmadı, tekrar deneyin";
            slot.StatusLabel.Foreground = Theme.Brush(Theme.Ink);
        }
        else
        {
            slot.TileBorder.Background = Theme.Brush(Theme.Inner);
            slot.StatusLabel.Text = slot.SuspiciousRetryRequested ? "Tekrar basın ve bırakın..." : "Bekleniyor";
        }
    }

    private async Task SaveKeyboardResultsAndFinishAsync()
    {
        var results = _keyboardSlots.Select(s => new KeyboardKeyCheckResult(
            KeyGroup: s.Group,
            KeyLabel: s.Label,
            VirtualKeyCode: (int)s.Key,
            KeyDownVerified: s.DownSeen,
            KeyUpVerified: s.UpSeen,
            WasRetriedAsSuspicious: s.SuspiciousRetryRequested,
            WasSkippedByUser: !s.DownSeen && !s.UpSeen)).ToList();

        _keyboardSlots.Clear();
        await _coordinator.RecordKeyboardQuickCheckK1Async(results, _currentInteractiveStepStartUtc, selectedDevice: _singleDevice);
        _onSessionUpdated();
        if (!_isSummaryStageOpen) BuildMouseStage();
    }

    private void OpenFullKeyboardTest()
    {
        var keyboard = _coordinator.CurrentSession?.Devices.FirstOrDefault(d =>
            d.ConnectionStatus == DeviceConnectionStatus.Connected && ExpectedResultRule.CodesForDevice(d).Contains("K1"));
        if (keyboard is null) return;
        _keyboardSlots.Clear();
        bool saved = false;
        OpenStep(new KeyboardTestPage(_coordinator, () => { saved = true; _onSessionUpdated(); }, keyboard),
            () => { if (saved) BuildMouseStage(); else BuildC07KeyboardStage(); });
    }

    /// <summary>Kendi sayfası olan testi açar; kapanınca hızlı teste dönüp sıradaki adımı gösterir.</summary>
    private void OpenStep(TestPage test, Action next)
    {
        test.Closed += () =>
        {
            if (!_closed && !_isSummaryStageOpen) next();
        };
        MainWindow.Shell.OpenPage(test);
    }

    // =========================================================================
    // FARE (K3): programın geri kalanındaki yönlendirmeli testin aynısı
    // =========================================================================
    private void BuildMouseStage()
    {
        if (_resumeMode && _coordinator.HasValidCompletedAttempt("K3"))
        {
            BuildSpeakerStage();
            return;
        }
        _phaseStepTitleText.Text = "Fare";
        bool saved = false;
        var stack = new StackPanel
        {
            Spacing = 14,
            Children =
            {
                CreateCardTitle("Fare hareketi ve düğmeler"),
                CreateBody("Test ekranı ne yapacağınızı adım adım gösterir. Yaklaşık yarım dakika sürer."),
                Row(CreatePrimaryButton("Fare testini aç", (_, _) =>
                        OpenStep(new MouseTestPage(_coordinator, () => { saved = true; _onSessionUpdated(); }, null),
                            () => { if (saved) BuildSpeakerStage(); })),
                    CreateSecondaryButton("Fareyi atla", (_, _) => BuildSpeakerStage()))
            }
        };
        _stageHost.Content = Page(WrapInCard(stack), Guide("Bu adım ne ölçer?", "K3"));
    }

    // =========================================================================
    // HOPARLÖR (M1): Ses ve kamera sayfasındaki seslerin ve kuralın aynısı
    // =========================================================================
    private void BuildSpeakerStage()
    {
        if (_resumeMode && _coordinator.HasValidCompletedAttempt("M1"))
        {
            _ = FinishAllAndShowSummaryAsync();
            return;
        }
        _phaseStepTitleText.Text = "Hoparlör";
        var speaker = new SpeakerCheck();
        var message = ExpectedResultsPanel.Text("", 13, true, Theme.Warn);
        var stack = new StackPanel
        {
            Spacing = 14,
            Children =
            {
                CreateCardTitle("Hoparlör"), speaker.View, message,
                Row(CreatePrimaryButton("Testi tamamla", async (sender, _) =>
                    {
                        if (speaker.Result is not { } clean)
                        {
                            message.Text = "Sol, sağ ve müzik seslerini dinleyip yanıtlayın. Denemek istemiyorsanız atlayın.";
                            return;
                        }
                        ((Button)sender).IsEnabled = false;
                        SoundPlayer.Stop();
                        try
                        {
                            await _coordinator.RecordAudioAndCameraM1M2Async(new AudioCameraCheckInput(
                                true, clean, false, null, false, null, "Denenmedi", [], speaker.Problems));
                            _onSessionUpdated();
                            if (!_isSummaryStageOpen) await FinishAllAndShowSummaryAsync();
                        }
                        catch (Exception ex)
                        {
                            message.Text = "Sonuç kaydedilemedi. " + ex.Message;
                            ((Button)sender).IsEnabled = true;
                        }
                    }),
                    CreateSecondaryButton("Hoparlörü atla", async (_, _) => { SoundPlayer.Stop(); await FinishAllAndShowSummaryAsync(); }))
            }
        };
        _stageHost.Content = Page(WrapInCard(stack), Guide("Bu adım ne ölçer?", "M1"));
    }

    private static StackPanel Row(params UIElement[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var button in buttons) row.Children.Add(button);
        return row;
    }

    private static FrameworkElement Guide(string title, params string[] codes) =>
        new ContentControl { Content = ExpectedResultsPanel.BuildGuide(title, codes), IsTabStop = false, Margin = new Thickness(4, 8, 4, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch };

    private async Task FinishAllAndShowSummaryAsync()
    {
        if (_singleDevice != null) { Close(); return; }
        _masterClockTimer.Stop();
        var elapsed = _coordinator.GetQuickInspectionElapsedSeconds();
        var summary = await _coordinator.FinalizeOrOpenQuickSummaryAsync(isPartialAt300s: elapsed >= QuickInspectionScoringRule.TimeLimitSeconds);
        _onSessionUpdated();
        BuildC08SummaryStage(summary);
    }

    private async Task StopAndOpenPartialOrCancelledSummaryAsync()
    {
        if (_isSummaryStageOpen || !_masterClockTimer.IsEnabled)
        {
            Close();
            return;
        }

        _masterClockTimer.Stop();
        StopGraphics();
        _automatedStepCts?.Cancel();
        _keyboardSlots.Clear();

        var summary = await _coordinator.FinalizeOrOpenQuickSummaryAsync(isPartialAt300s: false, wasCancelledByUser: true);
        _onSessionUpdated();
        BuildC08SummaryStage(summary);
    }

    // =========================================================================
    // C08 — ÖZET, ÖN PUAN, KAPSAM, RİSKLER, PDF VE DEVAM SEÇENEĞİ (255 - 275 / 300 sn)
    // =========================================================================
    private void BuildC08SummaryStage(QuickInspectionSummary summary)
    {
        _isSummaryStageOpen = true;
        SetStopIcon(true);

        _phaseStepTitleText.Text = summary.BlockedByHazardDeclaration
            ? "Fiziksel tehlike nedeniyle test engellendi"
            : (summary.IsPartialAt300Seconds && summary.QuickChecklistCompletionPercent < 100
                ? "Kısmi sonuç"
                : "Hızlı test sonucu");

        _timerBadgeText.Text = summary.SummaryOpenedAtUtc is { } at ? $"{at.ToLocalTime():dd.MM.yyyy HH:mm}" : "";
        bool complete = summary.QuickChecklistCompletionPercent >= 100;
        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };

        // Eksik adım kalmışsa ve tehlike engeli yoksa "Devam Et" düğmesi göster (Kabul Kriteri 2: Devam edildiğinde tamamlanan testler korunur!)
        if (!summary.BlockedByHazardDeclaration && !complete)
        {
            var resumeBtn = CreatePrimaryButton("Kaldığım yerden devam et", async (_, _) =>
            {
                _isSummaryStageOpen = false;
                SetStopIcon(false);
                _resumeMode = true;

                await _coordinator.StartOrResumeQuickInspectionAsync(
                    visiblePhysicalHazardDeclared: false,
                    hazardNote: null,
                    resumeFromPartial: true);

                _masterClockTimer.Start();
                await RunC02ToC04AutomatedStageAsync(skipCompleted: true);
            });
            actionsRow.Children.Add(resumeBtn);
        }

        actionsRow.Children.Add(Theme.Button("Yeniden test et", complete, (_, _) => BuildC01PreparationStage()));

        var headline = summary.BlockedByHazardDeclaration
            ? $"Test yapılmadı: {summary.HazardDeclarationDetail}"
            : summary.PreliminaryScoreOutOf100 is { } score ? $"Ön puan {score} / 100" : "Puan için yeterli ölçüm yok";

        var stack = new StackPanel { Spacing = 14 };
        stack.Children.Add(ExpectedResultsPanel.Text(headline, 22, true, summary.BlockedByHazardDeclaration ? Theme.Bad : Theme.Ink));
        if (!summary.BlockedByHazardDeclaration)
            stack.Children.Add(CreateBody($"{TestGuide.QuickCodes.Length} kontrolün %{summary.QuickChecklistCompletionPercent} kadarı tamamlandı, {summary.ElapsedTotalSeconds} saniye sürdü."));
        stack.Children.Add(actionsRow);

        var page = new List<UIElement> { WrapInCard(stack) };
        if (!summary.BlockedByHazardDeclaration)
            page.Add(ExpectedResultsPanel.Build(
                ExpectedResultRule.BuildMany(_coordinator.CurrentSession?.Attempts ?? [], TestGuide.QuickCodes, _coordinator.CurrentSession?.MissingParts)));
        page.Add(ReportPanel.Build(_coordinator.BuildQuickSummaryPreviewText(), $"Hızlı test raporu {DateTime.Now:yyyy-MM-dd}", async path =>
        {
            await _coordinator.ExportQuickInspectionPdfAsync(path);
            _onSessionUpdated();
        }));
        page.Add(Guide("Hızlı test ne ölçer?", TestGuide.QuickCodes));
        _stageHost.Content = Page([.. page]);
    }

    private static StackPanel Page(params UIElement[] parts)
    {
        var page = new StackPanel { Spacing = 14, Padding = new Thickness(0, 0, 0, 84) };
        foreach (var part in parts) page.Children.Add(part);
        return page;
    }

    private static Border WrapInCard(UIElement child) => Theme.Card(child);

    private static TextBlock CreateBody(string text) => ExpectedResultsPanel.Text(text, 13, false, Theme.Muted);

    private static TextBlock CreateCardTitle(string text) => ExpectedResultsPanel.Text(text, 16, true);

    private static Button CreatePrimaryButton(string text, RoutedEventHandler onClick) => Theme.Button(text, true, onClick);

    private static Button CreateSecondaryButton(string text, RoutedEventHandler onClick) => Theme.Button(text, false, onClick);
}
