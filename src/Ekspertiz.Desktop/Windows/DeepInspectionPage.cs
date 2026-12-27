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
using Windows.Graphics;
using Windows.UI;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Donanım sayfalarından açılan testler: soğutma (S1, S2), kasa (F1), ses ve kamera (M1, M2), bağlantılar (P1). Hız ölçümü BenchmarkPage içindedir.</summary>
public sealed class DeepInspectionPage : TestPage
{
    private readonly InspectionCoordinator _coordinator;
    private readonly Action _onSessionUpdated;

    private readonly ContentControl _groupHost;
    private int _pageGeneration;
    private readonly HardwareDevice? _mediaTarget;
    private readonly ScrollViewer _body;

    private int SelectPage()
    {
        _activeLoadCts?.Cancel();
        _body.ChangeView(null, 0, null, true);
        _pageJustOpened = true;
        SoundPlayer.Stop();
        _liveSafetyStatusText.Text = "Sonuçlar parçanın sayfasına ve genel rapora kaydedilir.";
        return ++_pageGeneration;
    }

    private readonly StackPanel _expectedHost = new();
    private readonly StackPanel _guideHost = new() { Margin = new Thickness(4, 8, 4, 0) };
    private bool _pageJustOpened;

    /// <summary>Düğmenin altındaki sonuçları yeniler; ölçüm yeni bittiyse sonuçları görünür yapar.</summary>
    private void ShowExpected(params string[] codes)
    {
        var rows = ExpectedResultRule.BuildMany(_coordinator.CurrentSession?.Attempts ?? [], codes, Missing);
        _expectedHost.Children.Clear();
        _expectedHost.Children.Add(ExpectedResultsPanel.Build(rows));
        _guideHost.Children.Clear();
        _guideHost.Children.Add(ExpectedResultsPanel.BuildGuide("Bu test ne ölçer?", codes));
        if (_pageJustOpened) { _pageJustOpened = false; return; }
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            _expectedHost.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = Theme.Animated, VerticalAlignmentRatio = 0 }));
    }

    private IReadOnlyCollection<string> Missing => _coordinator.CurrentSession?.MissingParts ?? [];

    /// <summary>Bu bilgisayarda olmayan parça için seçim kutusu yerine kısa açıklama.</summary>
    private static void AddAbsent(StackPanel list, string name, string text)
    {
        var state = ExpectedResultsPanel.Text(text, 13, true, Theme.Muted);
        Grid.SetColumn(state, 1);
        list.Children.Add(new Grid
        {
            ColumnSpacing = 12, MinHeight = 32,
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = new GridLength(290) } },
            Children = { ExpectedResultsPanel.Text(name, 13, false), state }
        });
    }

    private readonly TextBlock _liveSafetyStatusText;
    private readonly Button _stopButton;
    private CancellationTokenSource? _runningLoad;

    /// <summary>Çalışan test. Durdurma düğmesi yalnızca bu doluyken görünür.</summary>
    private CancellationTokenSource? _activeLoadCts
    {
        get => _runningLoad;
        set
        {
            _runningLoad = value;
            _stopButton.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public DeepInspectionPage(InspectionCoordinator coordinator, Action onSessionUpdated, int section, HardwareDevice selectedDevice)
    {
        _coordinator = coordinator;
        _mediaTarget = section == 6 ? selectedDevice : null;
        _onSessionUpdated = onSessionUpdated;

        var heading = section switch
        {
            4 => "Kasa kontrolü", 6 => "Ses ve kamera testi", 7 => "Bağlantı testi", _ => "Soğutma testi"
        };
        Title = "pCheck-up  /  " + heading;

        var root = new Grid
        {
            RequestedTheme = ElementTheme.Light,
            Background = Theme.Brush(Theme.Background),
            Padding = new Thickness(16, 16, 16, 0),
            RowSpacing = 12
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // D01: Her zaman görünür Acil Durdurma Başlığı
        _liveSafetyStatusText = new TextBlock
        {
            Text = "İşlemci yükü için sıcaklık sensörü ve onay gerekir. Sensör kaybında test durur.",
            FontSize = 13,
            Foreground = Theme.Brush(Theme.Muted),
            TextWrapping = TextWrapping.Wrap
        };

        var red = Theme.Brush(Theme.Bad);
        var clear = new SolidColorBrush(Colors.Transparent);
        var tint = Theme.Brush(Theme.BadFill);
        var emergencyStopBtn = _stopButton = new Button
        {
            Content = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = 10, Height = 10, RadiusX = 1.5, RadiusY = 1.5, Fill = red },
            Background = clear,
            BorderBrush = red,
            BorderThickness = new Thickness(1.25),
            Width = 32,
            Height = 32,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        // Varsayılan tema üzerine gelince ve basınca rengi griye çevirir.
        foreach (var state in new[] { "PointerOver", "Pressed" })
        {
            emergencyStopBtn.Resources["ButtonBackground" + state] = tint;
            emergencyStopBtn.Resources["ButtonBorderBrush" + state] = red;
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(emergencyStopBtn, "Testi durdur");
        ToolTipService.SetToolTip(emergencyStopBtn, "Testi durdur");
        emergencyStopBtn.Click += (_, _) =>
        {
            if (_activeLoadCts is null) return;
            _activeLoadCts.Cancel();
            _liveSafetyStatusText.Text = "Test durduruldu.";
        };

        var headerGrid = new Grid { ColumnSpacing = 14 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerLeft = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock
                {
                    Text = heading,
                    FontSize = 18,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = Theme.Brush(Theme.Ink)
                },
                _liveSafetyStatusText
            }
        };
        Grid.SetColumn(headerLeft, 0);
        Grid.SetColumn(emergencyStopBtn, 1);
        headerGrid.Children.Add(headerLeft);
        headerGrid.Children.Add(emergencyStopBtn);
        var back = CreateSecondaryButton("Parçaya dön", (_, _) => Close());
        back.VerticalAlignment = VerticalAlignment.Center;
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(back, 2);
        headerGrid.Children.Add(back);

        var headerCard = WrapCard(headerGrid);

        _groupHost = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };

        Grid.SetRow(headerCard, 0);
        var page = new Grid { RowSpacing = 14, Padding = new Thickness(0, 0, 0, 84), Children = { _groupHost, _expectedHost, _guideHost } };
        Grid.SetRow(_expectedHost, 1);
        Grid.SetRow(_guideHost, 2);
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var scroll = _body = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = page };
        Grid.SetRow(scroll, 2);
        root.Children.Add(headerCard);
        root.Children.Add(scroll);

        Content = root;

        Closed += () => { _pageGeneration++; _activeLoadCts?.Cancel(); SoundPlayer.Stop(); };
        switch (section)
        {
            case 4: ShowD04ChassisTab(); break;
            case 6: ShowD06AudioCameraTab(); break;
            case 7: ShowD07PortsTab(); break;
            default:
                ShowD02ComputeThermalTab();
                break;
        }
    }

    public override string? LeaveWarning => _activeLoadCts is null ? null : "Test sürüyor. Çıkarsanız durdurulur; yalnızca biten ölçümler kaydedilir.";

    // =========================================================================
    // D02 — İŞLEMCİ, GRAFİK, VRAM, FAN VE SICAKLIK EĞRİLERİ (İ2, G2, G3, S1, S2)
    // =========================================================================
    private void ShowD02ComputeThermalTab()
    {
        SelectPage();
        string[] codes = ["S2", "S1"];
        ShowExpected(codes);
        var stack = new StackPanel { Spacing = 16 };
        stack.Children.Add(CreateSectionTitle("12 saniyelik ısınma testi"));
        stack.Children.Add(CreateHintText("Fan ve soğutma ancak işlemci ısınınca sınanabilir. Bu yüzden işlemci 12 saniye çalıştırılır; sıcaklık, fan ve yavaşlama izlenir."));
        var meters = new Grid { ColumnSpacing = 10 };
        TextBlock Meter(string label)
        {
            var value = new TextBlock { Text = "—", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = 22,
                Foreground = Theme.Brush(Theme.Ink) };
            var card = WrapInnerBox(new StackPanel { Spacing = 5, Children = { CreateHintText(label), value } });
            Grid.SetColumn(card, meters.ColumnDefinitions.Count);
            meters.ColumnDefinitions.Add(new ColumnDefinition());
            meters.Children.Add(card);
            return value;
        }
        var cpu = Meter("İşlemci sıcaklığı");
        var load = Meter("İşlemci yükü");
        var gpu = Meter("Grafik sıcaklığı");
        var fan = Meter("Fan devri");
        stack.Children.Add(meters);
        if (_coordinator.CurrentSession?.Attempts.LastOrDefault(a => a.TestCode == "S1")?.Outcome != FindingOutcome.Pass)
        {
            stack.Children.Add(AppPermissions.IsElevated
                ? CreateHintText("Bu bilgisayar fan devrini paylaşmıyorsa değer çizgi olarak kalır. Arıza sayılmaz.")
                : Theme.TextWithLink("Fan devrini de görmek isterseniz", "yönetici olarak çalıştırın.",
                    () => { if (_activeLoadCts is null) AppPermissions.RestartElevated(); }));
        }
        var trace = new Microsoft.UI.Xaml.Shapes.Polyline { Points = new PointCollection(), StrokeThickness = 2,
            Stroke = Theme.Brush(Theme.Data) };
        var plot = new Canvas { Height = 56, Children = { trace } };
        var points = new List<(double Seconds, double Temp)>();
        void Draw()
        {
            trace.Points.Clear();
            foreach (var (seconds, temp) in points)
                trace.Points.Add(new global::Windows.Foundation.Point(plot.ActualWidth * Math.Clamp(seconds / 12d, 0, 1),
                    plot.Height * (1 - Math.Clamp(temp / 110d, 0, 1))));
        }
        plot.SizeChanged += (_, _) => Draw();
        stack.Children.Add(WrapInnerBox(new StackPanel { Children = { CreateHintText("İşlemci sıcaklığı, 12 saniye (0–110 °C)"), plot } }));
        var consent = new CheckBox { Content = new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = "Bilgisayar güç kaynağına bağlı ve hava çıkışları açık. 12 saniyelik yükü onaylıyorum." } };
        var progress = new ProgressBar { Maximum = 12 };
        var status = CreateHintText("");
        void ShowReadiness() => status.Text = (global::Windows.System.Power.PowerManager.PowerSupplyStatus == global::Windows.System.Power.PowerSupplyStatus.NotPresent
            ? "Bilgisayar şu an pilde çalışıyor. Önce şarj aletini takın. " : "")
            + (consent.IsChecked == true ? "Hazır. Testi başlatabilirsiniz." : "Başlatmak için yukarıdaki kutuyu işaretleyin.");
        ShowReadiness();
        var run = CreateActionButton("Isınma testini başlat", async (sender, _) =>
        {
            if (_activeLoadCts != null || consent.IsChecked != true) return;
            var button = (Button)sender;
            using var source = new CancellationTokenSource();
            _activeLoadCts = source;
            button.IsEnabled = consent.IsEnabled = false;
            _body.ChangeView(null, 0, null);
            status.Text = "Ön kontroller yapılıyor…";
            _liveSafetyStatusText.Text = "İzleme etkin. İstediğiniz anda durdurabilirsiniz.";
            cpu.Text = load.Text = gpu.Text = fan.Text = "—";
            progress.Value = 0;
            points.Clear();
            Draw();
            var clock = new Stopwatch();
            var feed = new Progress<SynchronizedTelemetrySample>(sample =>
            {
                if (_activeLoadCts != source || source.IsCancellationRequested) return;
                clock.Start();
                double elapsed = clock.Elapsed.TotalSeconds;
                cpu.Text = sample.CpuTemperatureCelsius is double t ? (sample.CpuTemperatureIsApproximate ? $"≈ {t:0} °C" : $"{t:0.0} °C") : "—";
                gpu.Text = sample.GpuTemperatureCelsius is double g ? $"{g:0.0} °C" : "—";
                load.Text = sample.CpuLoadPercent is double l ? $"%{l:0}" : "—";
                fan.Text = sample.FanSpeedRpm is double f ? $"{f:0} RPM" : "—";
                if (sample.CpuTemperatureCelsius is double v) points.Add((elapsed, v));
                Draw();
                progress.Value = Math.Min(12, elapsed);
                status.Text = $"Ölçülüyor   •   {elapsed:0.0} sn   •   {points.Count} sıcaklık örneği"
                    + (sample.CpuTemperatureIsApproximate ? "   •   Yaklaşık sıcaklık" : "");
            });
            try
            {
                await _coordinator.WaitForCoolDownAsync(new Progress<double>(now => { if (!clock.IsRunning) status.Text = $"İşlemcinin soğuması bekleniyor, şu an {now:0} °C…"; }), source.Token);
                var attempts = await _coordinator.RunDeepComputeAndThermalGroupD02Async(12, true, new LoadSafetyPolicy(),
                    liveProgress: feed, cancellationToken: source.Token);
                var result = attempts.First(a => a.TestCode == "İ2");
                status.Text = result.ExecutionState == AttemptExecutionState.Completed ? "Ölçüm tamamlandı." : result.MeasuredValueSummary ?? "Ölçüm tamamlanamadı.";
                _onSessionUpdated();
                ShowExpected(codes);
            }
            catch (OperationCanceledException) { status.Text = "Ölçüm iptal edildi."; }
            catch (Exception ex) { status.Text = $"Ölçüm tamamlanamadı. {ex.Message}"; }
            finally
            {
                _activeLoadCts = null;
                _liveSafetyStatusText.Text = status.Text;
                consent.IsChecked = false;
                consent.IsEnabled = true;
                button.IsEnabled = false;
            }
        });
        run.IsEnabled = false;
        consent.Checked += (_, _) => { run.IsEnabled = _activeLoadCts is null; ShowReadiness(); };
        consent.Unchecked += (_, _) => run.IsEnabled = false;
        stack.Children.Add(consent);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { run } };
        stack.Children.Add(actions);
        stack.Children.Add(progress);
        stack.Children.Add(status);
        _groupHost.Content = WrapCard(stack);
    }

    // =========================================================================
    // D04 — GÜÇ, ADAPTÖR, MENTEŞE, KASA, SOKET, HAVA ÇIKIŞI VE TAMİR İZİ REHBERİ (F1)
    // =========================================================================
    private void ShowD04ChassisTab()
    {
        SelectPage();
        ShowExpected("F1");
        var items = new (string Code, string Title)[]
        {
            ("ADP", "Adaptör, Şarj Kablosu ve Güç Soketi (Ezilme / Temassızlık)"),
            ("BAT_PHYS", "Batarya Kasası / Alt Kapak Düzgünlüğü (Şişkinlik Kontrolü)"),
            ("HINGE", "Ekran Menteşeleri (Boşluk, Sertlik veya Kırık Sesi)"),
            ("CASE", "Kasa Köşeleri, Çatlak ve Darbe İzi"),
            ("VENTS", "Hava Çıkış Izgaraları (Toz Tıkanıklığı)"),
            ("SCREWS", "Alt Kapak Vidaları, Etiket ve Tamir / Açılma İzi"),
            ("BIOS_LOCK", "BIOS Şifresi / Kurumsal Erişim Kilidi Durumu")
        };

        var absentParts = new List<PhysicalChecklistEntry>();
        var selectors = new List<(string Code, string Title, ComboBox Combo)>();
        var listStack = new StackPanel { Spacing = 8 };

        foreach (var item in items)
        {
            if (item.Code == "BAT_PHYS" && Missing.Contains(MissingPart.Battery) || item.Code == "HINGE" && Missing.Contains(MissingPart.Hinge))
            {
                AddAbsent(listStack, item.Title, MissingPart.NotHere);
                absentParts.Add(new(item.Code, item.Title, PhysicalInspectionAnswer.NotApplicable, null));
                continue;
            }
            var combo = new ComboBox { Width = 290, SelectedIndex = 2 };
            combo.Items.Add("Normal");
            combo.Items.Add("Yıpranma veya sorun var");
            combo.Items.Add("Emin değilim");
            combo.Items.Add("Bu cihazda yok");

            selectors.Add((item.Code, item.Title, combo));

            var line = new Grid { ColumnSpacing = 12 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lbl = new TextBlock
            {
                Text = item.Title,
                Foreground = Theme.Brush(Theme.Ink),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13
            };
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(combo, 1);
            line.Children.Add(lbl);
            line.Children.Add(combo);
            listStack.Children.Add(line);
        }

        var resultBox = CreateResultTextBlock();
        var saveBtn = CreateActionButton("Sonucu kaydet", async (_, _) =>
        {
            var entries = selectors.Select(s => new PhysicalChecklistEntry(
                s.Code,
                s.Title,
                s.Combo.SelectedIndex switch
                {
                    0 => PhysicalInspectionAnswer.CleanOrNormal,
                    1 => PhysicalInspectionAnswer.WearOrIssueObserved,
                    3 => PhysicalInspectionAnswer.NotApplicable,
                    _ => PhysicalInspectionAnswer.UncertainKeepOpen
                },
                null)).Concat(absentParts).ToList();

            var att = await _coordinator.RecordPhysicalChassisInspectionF1Async(entries);
            _onSessionUpdated();
            ShowExpected("F1");
            resultBox.Text = att.MeasuredValueSummary ?? "";
        });

        var stack = new StackPanel { Spacing = 16 };
        stack.Children.Add(CreateSectionTitle("Güç ve kasa"));
        stack.Children.Add(CreateHintText("Emin olmadığınız parçaları açık bırakın."));
        stack.Children.Add(listStack);
        stack.Children.Add(saveBtn);
        stack.Children.Add(resultBox);

        _groupHost.Content = WrapCard(stack);
    }

    // =========================================================================
    // D06 — İZİNLİ SES, MİKROFON, KAMERA VE SAHİP BEYANLI BİYOMETRİK (M1 & M2)
    // =========================================================================
    private async void ShowD06AudioCameraTab()
    {
        var generation = SelectPage();
        ShowExpected("M1", "M2");
        _groupHost.Content = CreateHintText("Ses aygıtları aranıyor…");
        IReadOnlyList<string> endpoints;
        try { endpoints = await _coordinator.DiscoverAudioCameraEndpointsAsync(); }
        catch { endpoints = Array.Empty<string>(); }
        if (generation != _pageGeneration) return;

        double? peak = null;
        var resultBox = CreateResultTextBlock();
        var speakers = new SpeakerCheck();
        var camera = new CameraPreview();

        var micStatus = CreateResultTextBlock();
        var level = new ProgressBar { Maximum = 100, Width = 220, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        var mic = CreateSecondaryButton("Mikrofonu ölç", async (sender, _) =>
        {
            if (_activeLoadCts != null || sender is not Button button) return;
            if (!AppPermissions.IsAllowed(AppPermissions.Microphone)) { micStatus.Text = "Mikrofon izni kapalı."; return; }
            using var source = new CancellationTokenSource();
            _activeLoadCts = source;
            SoundPlayer.Stop();
            peak = null;
            button.IsEnabled = false;
            level.Value = 0;
            level.Visibility = Visibility.Visible;
            micStatus.Text = $"Şimdi konuşun, {MicrophoneMeter.Seconds} saniye ölçülüyor…";
            try
            {
                // Konuşma çoğu mikrofonda %5-30 arasında kalır; çubuk görünür olsun diye büyütülür.
                var live = new Progress<double>(now => { if (_activeLoadCts == source) level.Value = Math.Min(100, now * 4); });
                peak = await MicrophoneMeter.MeasureAsync(live, source.Token);
                micStatus.Text = peak switch
                {
                    null => "Mikrofon bu biçimde okunamadı. Başka bir mikrofonla deneyin.",
                    >= ExpectedResultRule.MicrophoneGood => $"Mikrofon çalışıyor. En yüksek düzey %{peak:0.0}",
                    >= ExpectedResultRule.MicrophoneBad => $"Mikrofon açık ama ses az geldi (%{peak:0.0}). Biraz daha yakından konuşup tekrar ölçün.",
                    _ => "Mikrofondan hiç ses gelmedi. Klavyedeki mikrofon kapatma tuşuna bakın."
                };
                if (peak.HasValue)
                {
                    // Kaydet düğmesine basılmasa da ölçüm kaybolmaz.
                    await _coordinator.RecordAudioAndCameraM1M2Async(
                        new AudioCameraCheckInput(false, null, true, peak, false, null, "Denenmedi", endpoints), selectedDevice: _mediaTarget);
                    _onSessionUpdated();
                    _pageJustOpened = true; // Sonuçlar yenilenir ama sayfa aşağı kaymaz.
                    ShowExpected("M1", "M2");
                }
            }
            catch (OperationCanceledException) { micStatus.Text = "Ölçüm durduruldu."; }
            catch { micStatus.Text = "Mikrofon açılamadı. Takılı olduğunu ve iznini kontrol edin."; }
            finally { _activeLoadCts = null; button.IsEnabled = true; level.Visibility = Visibility.Collapsed; }
        });

        var bio = new ComboBox { Header = "Parmak izi veya yüz tanıma", MinWidth = 220 };
        foreach (var option in new[] { "Denenmedi", "Çalışıyor", "Sorun var", "Okuyucu yok" }) bio.Items.Add(option);
        bio.SelectedIndex = 0;

        var save = CreateActionButton("Sonucu kaydet", async (sender, _) =>
        {
            if (_activeLoadCts != null || sender is not Button button) return;
            bool? speaker = speakers.Result, view = camera.Result;
            if (speaker is null && speakers.Answered)
            {
                resultBox.Text = "Hoparlör sonucu için sol, sağ ve müzik seslerini dinleyip yanıtlayın.";
                return;
            }
            if (speaker is null && peak is null && view is null && bio.SelectedIndex == 0)
            {
                resultBox.Text = "Önce en az bir testi yapın.";
                return;
            }
            button.IsEnabled = false;
            try
            {
                SoundPlayer.Stop();
                var input = new AudioCameraCheckInput(speaker.HasValue, speaker, peak.HasValue, peak, view.HasValue, view,
                    bio.SelectedItem?.ToString() ?? "Denenmedi", endpoints, speakers.Problems);
                var attempts = await _coordinator.RecordAudioAndCameraM1M2Async(input, selectedDevice: _mediaTarget);
                _onSessionUpdated();
                ShowExpected("M1", "M2");
                resultBox.Text = "Sonuç kaydedildi.";
            }
            catch (Exception ex) { resultBox.Text = ex.Message; }
            finally { button.IsEnabled = true; }
        });
        var stack = new StackPanel { Spacing = 16 };
        stack.Children.Add(CreateSectionTitle("Hoparlör"));
        stack.Children.Add(speakers.View);
        stack.Children.Add(CreateSectionTitle("Mikrofon"));
        if (Missing.Contains(MissingPart.Microphone)) stack.Children.Add(CreateHintText(MissingPart.NotHere));
        else
        {
            stack.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { mic, level } });
            stack.Children.Add(micStatus);
            stack.Children.Add(AppPermissions.Notice(AppPermissions.Microphone, "mikrofon"));
        }
        stack.Children.Add(CreateSectionTitle("Kamera"));
        stack.Children.Add(Missing.Contains(MissingPart.Camera) ? CreateHintText(MissingPart.NotHere) : camera.View);
        if (Missing.Contains(MissingPart.Fingerprint)) stack.Children.Add(CreateHintText($"{MissingPart.Fingerprint}: {MissingPart.NotHere.ToLowerInvariant()}"));
        else stack.Children.Add(bio);
        stack.Children.Add(resultBox);
        stack.Children.Add(save);
        _groupHost.Content = WrapCard(stack);
    }

    // =========================================================================
    // D07 — USB, KART OKUYUCU, AĞ, BLUETOOTH VE GÖRÜNTÜ ÇIKIŞI PORTLARI (P1-P3)
    // =========================================================================
    private async void ShowD07PortsTab()
    {
        var generation = SelectPage();
        ShowExpected("P1");
        _groupHost.Content = CreateHintText("Bağlantılar taranıyor…");
        IReadOnlyList<PortCheckEntry> discoveredPorts;
        try { discoveredPorts = await _coordinator.DiscoverPortsAsync(); }
        catch (Exception ex)
        {
            if (generation == _pageGeneration) _groupHost.Content = CreateHintText(ex.Message);
            return;
        }
        if (generation != _pageGeneration) return;
        var portRows = new List<(PortCheckEntry Entry, ComboBox Selector)>();
        var listStack = new StackPanel { Spacing = 8 };

        foreach (var p in discoveredPorts)
        {
            // Olmayan giriş denenmemiş sayılmaz; aşağıda ayrıca yazılır.
            if (p.PortId == "PORT-CARD-READER" && Missing.Contains(MissingPart.CardReader)) continue;
            var combo = new ComboBox
            {
                Width = 285,
                SelectedIndex = p.Status switch
                {
                    PortVerificationStatus.VerifiedWorking => 0,
                    PortVerificationStatus.FaultObserved => 1,
                    PortVerificationStatus.MissingCableOrAccessory => 2,
                    _ => 3
                }
            };
            combo.Items.Add("Çalışıyor");
            combo.Items.Add("Sorun veya temassızlık var");
            combo.Items.Add("Kablo veya aksesuar yok");
            combo.Items.Add("Henüz denenmedi");

            portRows.Add((p, combo));

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lbl = new TextBlock
            {
                Text = $"[{p.PortCategory}] {p.PortLabel}",
                Foreground = Theme.Brush(Theme.Ink),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(combo, 1);
            grid.Children.Add(lbl);
            grid.Children.Add(combo);
            listStack.Children.Add(grid);
        }

        foreach (var part in MissingPart.Ports.Where(Missing.Contains)) AddAbsent(listStack, part, MissingPart.Describe(part));

        var resultBox = CreateResultTextBlock();
        var saveBtn = CreateActionButton("Sonucu kaydet", async (_, _) =>
        {
            var updated = portRows.Select(r => r.Entry with
            {
                Status = r.Selector.SelectedIndex switch
                {
                    0 => PortVerificationStatus.VerifiedWorking,
                    1 => PortVerificationStatus.FaultObserved,
                    2 => PortVerificationStatus.MissingCableOrAccessory,
                    _ => PortVerificationStatus.NotTestedYet
                }
            }).ToList();

            var att = await _coordinator.RecordPortsAndConnectivityP1Async(updated);
            _onSessionUpdated();
            ShowExpected("P1");
            resultBox.Text = att.MeasuredValueSummary ?? "";
        });

        var stack = new StackPanel { Spacing = 16 };
        stack.Children.Add(CreateSectionTitle("Bağlantılar"));
        stack.Children.Add(CreateHintText("Eksik kablo veya aksesuar arıza sayılmaz."));
        stack.Children.Add(listStack);
        stack.Children.Add(saveBtn);
        stack.Children.Add(resultBox);

        _groupHost.Content = WrapCard(stack);
    }

    private static Border WrapCard(UIElement child) => Theme.Card(child);

    private static Border WrapInnerBox(UIElement child) => Theme.InnerBox(child);

    private static TextBlock CreateSectionTitle(string text) => ExpectedResultsPanel.Text(text, 16, true);

    private static TextBlock CreateHintText(string text) => ExpectedResultsPanel.Text(text, 13, false, Theme.Muted);

    private static TextBlock CreateResultTextBlock()
    {
        var block = ExpectedResultsPanel.Text("", 13, true);
        block.IsTextSelectionEnabled = true;
        return block;
    }

    private static Button CreateActionButton(string title, RoutedEventHandler onClick) => Theme.Button(title, true, onClick);

    private static Button CreateSecondaryButton(string title, RoutedEventHandler onClick) => Theme.Button(title, false, onClick);
}
