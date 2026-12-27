using Ekspertiz.Domain.Enums;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Automation;
using Ekspertiz.Application.Services;
using Ekspertiz.Desktop.ViewModels;
using Ekspertiz.Desktop.Windows;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using Windows.Storage.Pickers;

namespace Ekspertiz.Desktop;

public sealed partial class MainWindow : Window
{
    private readonly InspectionCoordinator _coordinator;
    private readonly Button _chat;
    public MainViewModel ViewModel { get; }

    /// <summary>Uygulamanın tek ana penceresi; bütün sayfalar bunun içinde açılır.</summary>
    internal static MainWindow Shell { get; private set; } = null!;

    public MainWindow(InspectionCoordinator coordinator)
    {
        Shell = this;
        _coordinator = coordinator;
        AppPermissions.Folder = coordinator.StorageDirectoryPath;
        ViewModel = new MainViewModel(coordinator, DispatcherQueue);

        InitializeComponent();
        Content = null;
        AssistantPanel.SessionRows = coordinator.BuildSessionExpectations;
        Content = AssistantPanel.WithChat(Root, out _chat);
        Theme.Dress(this);

        HardwareMenu.SizeChanged += (_, _) => QueueMenuUpdate();
        ViewModel.Devices.CollectionChanged += (_, _) => QueueMenuUpdate();
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ViewModel.IsScanning) && !ViewModel.IsScanning) QueueMenuUpdate();
            if (args.PropertyName == nameof(ViewModel.SelectedDevice))
            {
                TestMessage.Text = "";
                // Sayfa gizliyken verilen kaydırma yok sayılır; görünür olduktan sonra başa alınır.
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => DetailScroller.ChangeView(null, 0, null, true));
                PaintMenu();
            }
        };

        ViewModel.DeviceDetailsRefreshed = device =>
        {
            var rows = _coordinator.BuildDeviceExpectations(device);
            ExpectedHost.Content = new StackPanel { Spacing = 16, Children = { DeviceFigure.Build(new DeviceItemViewModel(device).ShortName, device, rows), ExpectedResultsPanel.Build(rows) } };
            FactsHost.Content = BuildFacts(device);
            GuideHost.Content = ExpectedResultsPanel.BuildGuide("Bu testler ne ölçer?", ExpectedResultRule.CodesForDevice(device));
            BatteryRun.Visibility = device.Category == HardwareCategory.PowerAndBattery && device.DeviceId != "DEV-PWR-ACONLY" ? Visibility.Visible : Visibility.Collapsed;
            BoardChecks.Visibility = device.Category == HardwareCategory.Motherboard ? Visibility.Visible : Visibility.Collapsed;
            GraphicsLoad.Visibility = device.Category == HardwareCategory.Graphics ? Visibility.Visible : Visibility.Collapsed;
            // Ölçüm değiştiyse açık rapor eskimiştir; kayıt sırasında ise açık kalır.
            if (!_savingReport) CloseReport();
        };
        ViewModel.LaunchDisplayColorTestRequested = LaunchDisplayColorTestWindowAsync;
        ViewModel.IdentifyMonitorBannerRequested = ShowIdentifyMonitorBannerAsync;
        ViewModel.PickLocalPhotoFileRequested = PickLocalPhotoFileAsync;
        PaintMenu();
        AppWindow.Closing += OnClosing;
        Closed += (_, _) => { if (_pages.Count > 0) ClosePage(_pages[0]); };

        Activated += OnFirstActivated;
        // Büyütmek pencereyi hemen etkinleştirir; ilk etkinleşme taramayı başlattığı için en sonda durmalı.
        Brand.Content = AssistantFigure.Logo(34);
        WindowLayout.Fill(AppWindow);
    }

    /// <summary>RAM ve disk için en çok merak edilen değerler; tamamı "Teknik özellikler" bölümündedir.</summary>
    private static UIElement? BuildFacts(HardwareDevice device)
    {
        string[] keys = device.Category switch
        {
            HardwareCategory.Memory => ["Kapasite", "Tür", "Çalıştığı hız", "Hız"],
            HardwareCategory.Storage => ["Tür", "Kapasite", "Dolu alan", "Boş alan"],
            _ => []
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 32 };
        foreach (var key in keys)
        {
            if (!device.Properties.TryGetValue(key, out var value)) continue;
            if (key == "Hız" && device.Properties.ContainsKey("Çalıştığı hız")) continue;
            row.Children.Add(new StackPanel
            {
                Children = { ExpectedResultsPanel.Text(key, 13, false, Theme.Muted), ExpectedResultsPanel.Text(value, 18, true) }
            });
        }
        return row.Children.Count == 0 ? null : row;
    }

    private void MeasureBatteryRun(object sender, RoutedEventArgs e)
    {
        if (_testing || ViewModel.SelectedDevice is not { } device) return;
        OpenPage(new BatteryTestPage(_coordinator, ViewModel.RefreshFromCoordinatorSession, device.Model));
    }

    private void RunGraphicsLoad(object sender, RoutedEventArgs e)
    {
        if (_testing || ViewModel.SelectedDevice is not { IsConnected: true } device) return;
        OpenPage(new GpuLoadPage(_coordinator, ViewModel.RefreshFromCoordinatorSession, device.Model));
    }

    private void CheckPorts(object sender, RoutedEventArgs e) => OpenBoardCheck(7);

    private void CheckCase(object sender, RoutedEventArgs e) => OpenBoardCheck(4);

    private void OpenBoardCheck(int section)
    {
        if (_testing || ViewModel.SelectedDevice is not { } device) return;
        OpenPage(new DeepInspectionPage(_coordinator, ViewModel.RefreshFromCoordinatorSession, section, device.Model));
    }

    private bool _savingReport;

    private void OpenReport(object sender, RoutedEventArgs e)
    {
        if (_testing || ViewModel.SelectedDevice is not { } device) return;
        var (_, text) = _coordinator.BuildComponentReportPreview(device.Model);
        ReportHost.Content = ReportPanel.Build(text, $"{device.ShortName} raporu {DateTime.Now:yyyy-MM-dd}", async path =>
        {
            _savingReport = true;
            try
            {
                await _coordinator.ExportComponentReportPdfAsync(device.Model, path);
                ViewModel.RefreshFromCoordinatorSession();
            }
            finally { _savingReport = false; }
        });
        ReportHost.Visibility = Visibility.Visible;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            ReportHost.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = Theme.Animated, VerticalAlignmentRatio = 0 }));
    }

    private void CloseReport()
    {
        ReportHost.Content = null;
        ReportHost.Visibility = Visibility.Collapsed;
    }

    /// <summary>Disk testi tek onayla sağlık, okuma ve yazmayı sırayla yapar. Vazgeçilirse null döner.</summary>
    private async Task<bool?> AskWriteTestAsync()
    {
        if (AppPermissions.IsGranted(AppPermissions.DiskWrite)) return true;
        var answer = await AskAsync("Disk testi", "Sağlık, okuma hızı ve yazma hızı sırayla ölçülür. Yazma hızı için diske 256 MB geçici dosya yazılır ve hemen silinir. Dosyalarınıza dokunulmaz.",
            "Onayla ve test et", "Yazmadan test et", "Vazgeç");
        return answer switch { ContentDialogResult.Primary => true, ContentDialogResult.Secondary => false, _ => null };
    }

    private async Task<ContentDialogResult> AskAsync(string title, string text, string primary, string? secondary, string close)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot, DefaultButton = ContentDialogButton.Primary, RequestedTheme = ElementTheme.Light,
            Title = title, Content = ExpectedResultsPanel.Text(text, 14, false),
            PrimaryButtonText = primary, SecondaryButtonText = secondary ?? "", CloseButtonText = close
        };
        // İletişim kutusu düğmelerinin stilini kendisi seçer; oval görünüm açılınca verilir.
        dialog.Opened += (sender, _) => RoundButtons(sender);
        return await dialog.ShowAsync();
    }

    private static void RoundButtons(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Button button) button.CornerRadius = Theme.ButtonRadius;
            else RoundButtons(child);
        }
    }

    private async Task RunInPlaceAsync(string busy, Func<Task<DiagnosticAttempt>> action)
    {
        _testing = true;
        Sidebar.IsHitTestVisible = RunTest.IsEnabled = BatteryRun.IsEnabled = GraphicsLoad.IsEnabled = false;
        TestMessage.Text = busy;
        try
        {
            var result = await action();
            ViewModel.RefreshFromCoordinatorSession();
            TestMessage.Text = result.Outcome switch
            {
                FindingOutcome.Pass => "Kontrol tamamlandı.",
                FindingOutcome.Issue => "Sorun bulundu. \"Ne yapılmalı?\" bölümüne bakın.",
                _ => result.MeasuredValueSummary ?? "Kontrol tamamlandı."
            };
        }
        catch (Exception ex) { TestMessage.Text = ex.Message; }
        finally
        {
            _testing = false;
            Sidebar.IsHitTestVisible = RunTest.IsEnabled = BatteryRun.IsEnabled = GraphicsLoad.IsEnabled = true;
            ToolTipService.SetToolTip(TestMessage, TestMessage.Text);
        }
    }

    private bool _initialized;
    private bool _menuPending;
    private bool _testing;

    private void ToggleComputer(object sender, RoutedEventArgs e)
    {
        ComputerMenu.Visibility = ComputerMenu.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        ComputerChevron.Glyph = ComputerMenu.Visibility == Visibility.Visible ? "\uE70D" : "\uE76C";
    }

    private void ToggleHardware(object sender, RoutedEventArgs e)
    {
        HardwareMenu.Visibility = HardwareMenu.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        HardwareChevron.Glyph = HardwareMenu.Visibility == Visibility.Visible ? "\uE70D" : "\uE76C";
        if (HardwareMenu.Visibility == Visibility.Visible && Sidebar.ActualHeight < 510 &&
            ComputerMenu.Visibility == Visibility.Visible) ToggleComputer(sender, e);
    }

    private void QueueMenuUpdate()
    {
        if (_menuPending) return;
        _menuPending = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _menuPending = false;
            BuildHardwareMenu();
        });
    }

    private void BuildHardwareMenu()
    {
        var grid = HardwareMenu;
        grid.Children.Clear();
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        var devices = ViewModel.Devices;
        if (devices.Count == 0 || grid.ActualHeight < 1) return;

        int columns = devices.Count * 21 > grid.ActualHeight ? 2 : 1;
        int rows = (devices.Count + columns - 1) / columns;
        for (int col = 0; col < columns; col++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int row = 0; row < rows; row++)
            grid.RowDefinitions.Add(new RowDefinition { MaxHeight = 36 });

        var labels = devices.Select(d => d.ShortName).ToList();
        var counts = new Dictionary<string, int>();
        for (int i = 0; i < devices.Count; i++)
        {
            var device = devices[i];
            var label = labels[i];
            counts[label] = counts.GetValueOrDefault(label) + 1;
            if (labels.Count(l => l == label) > 1) label += " " + counts[label];
            bool active = _pageMenuItem is null && ViewModel.SelectedDevice?.DeviceId == device.DeviceId;
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 11 };
            if (columns == 1)
                line.Children.Add(new FontIcon { Glyph = device.Glyph, FontSize = 14 });
            line.Children.Add(new TextBlock { Text = label, FontSize = 13,
                FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal });
            var button = new Button
            {
                Content = line,
                Padding = new Thickness(columns == 1 ? 12 : 6, 0, 4, 0),
                HorizontalContentAlignment = HorizontalAlignment.Left, HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch, MinHeight = 0, MinWidth = 0,
                BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(18),
                Background = new SolidColorBrush(active ? Theme.Accent : Colors.Transparent)
            };
            PaintLine(line, active);
            AutomationProperties.SetName(button, label + " " + device.Title);
            ToolTipService.SetToolTip(button, device.Title);
            button.Click += (_, _) => SelectDevice(device);
            Grid.SetColumn(button, i / rows);
            Grid.SetRow(button, i % rows);
            grid.Children.Add(button);
        }
    }

    private async void TestSelected(object sender, RoutedEventArgs e)
    {
        if (_testing || ViewModel.SelectedDevice is not { } device) return;
        if (!device.IsConnected)
        {
            TestMessage.Text = "Aygıt bağlantısını ve tarama durumunu kontrol edin.";
            return;
        }
        TestMessage.Text = "";
        try
        {
            switch (device.Category)
            {
                case HardwareCategory.Display:
                    await ViewModel.StartDisplayColorTestCommand.ExecuteAsync(null);
                    if (_fullScreen is null) TestMessage.Text = ViewModel.StatusDescription;
                    return;
                case HardwareCategory.Peripheral when device.ShortName == "Klavye":
                    OpenPage(new KeyboardTestPage(_coordinator, ViewModel.RefreshFromCoordinatorSession, device.Model));
                    return;
                case HardwareCategory.Peripheral when device.ShortName == "Fare":
                    OpenPage(new MouseTestPage(_coordinator, ViewModel.RefreshFromCoordinatorSession, device.Model));
                    return;
                case HardwareCategory.Peripheral when device.ShortName == "Wi-Fi":
                    OpenPage(new WifiTestPage(_coordinator, ViewModel.RefreshFromCoordinatorSession, device.Model));
                    return;
                case HardwareCategory.Graphics:
                    OpenPage(new QuickInspectionPage(_coordinator, ViewModel.RefreshFromCoordinatorSession, device.Model));
                    return;
                case HardwareCategory.Peripheral:
                case HardwareCategory.Cooling:
                    var section = device.ShortName switch { "Ses" => 6, "Bağlantı" => 7, _ => 2 };
                    OpenPage(new DeepInspectionPage(_coordinator, ViewModel.RefreshFromCoordinatorSession, section, device.Model));
                    return;
            }

            if (device.Category == HardwareCategory.Processor &&
                await AskAsync("İşlemci testi", "Doğruluk, hız ve sıcaklık birlikte ölçülür. İşlemci 12 saniye tam güçte çalışır, sıcaklık sınırı aşılırsa test durur. Şarj aletini takın ve hava çıkışlarını açık bırakın.",
                    "Testi başlat", null, "Vazgeç") != ContentDialogResult.Primary) return;
            bool? write = false;
            if (device.Category == HardwareCategory.Storage && (write = await AskWriteTestAsync()) is null) return;
            await RunInPlaceAsync("Kontrol ediliyor…", async () =>
            {
                var health = await _coordinator.RunDeviceCheckAsync(device.Model);
                if (health.Outcome == FindingOutcome.Issue) return health;
                if (device.Category == HardwareCategory.Memory)
                {
                    TestMessage.Text = "Bellek hızı ve geniş alan denetleniyor…";
                    return Worse(health, await _coordinator.RunExtendedMemoryR2Async());
                }
                if (device.Category == HardwareCategory.Processor)
                {
                    bool waiting = true;
                    TestMessage.Text = "Sıcaklığa bakılıyor…";
                    await _coordinator.WaitForCoolDownAsync(new Progress<double>(now => { if (waiting) TestMessage.Text = $"İşlemcinin soğuması bekleniyor, şu an {now:0} °C…"; }));
                    waiting = false;
                    TestMessage.Text = "Hız ve sıcaklık ölçülüyor, 12 saniye sürer…";
                    var load = await _coordinator.RunDeepComputeAndThermalGroupD02Async(12, true, new LoadSafetyPolicy());
                    return Worse(health, load.First(a => a.TestCode == "İ2"));
                }
                if (device.Category == HardwareCategory.Motherboard) await RecordVisiblePortsAsync();
                if (device.Category != HardwareCategory.Storage) return health;
                try
                {
                    TestMessage.Text = "Okuma hızı ölçülüyor…";
                    var speed = Worse(health, await _coordinator.RunExtendedDiskD2OrD3Async(device.Model, false, false));
                    if (write != true) return speed;
                    TestMessage.Text = "Yazma hızı ölçülüyor…";
                    return Worse(speed, await _coordinator.RunExtendedDiskD2OrD3Async(device.Model, true, true));
                }
                catch (InvalidOperationException)
                {
                    // Hız yalnızca Windows'un kurulu olduğu diskte ölçülür; sağlık sonucu yine geçerlidir.
                    return health;
                }
            });
        }
        catch (Exception ex) { TestMessage.Text = ex.Message; }
    }

    /// <summary>Windows'un kendiliğinden gördüğü bağlantılar kaydedilir; kullanıcının elle işaretledikleri ezilmez.</summary>
    private async Task RecordVisiblePortsAsync()
    {
        if (ExpectedResultRule.SelectAttempt(_coordinator.CurrentSession?.Attempts ?? [], "P1") is { Outcome: not FindingOutcome.Unmeasurable }) return;
        TestMessage.Text = "Bağlantılara bakılıyor…";
        await _coordinator.RecordPortsAndConnectivityP1Async(await _coordinator.DiscoverPortsAsync());
    }

    /// <summary>Alt çubukta, art arda yapılan ölçümlerin en kötüsü bildirilir.</summary>
    private static DiagnosticAttempt Worse(DiagnosticAttempt first, DiagnosticAttempt second)
    {
        static int Rank(DiagnosticAttempt a) => a.Outcome switch { FindingOutcome.Issue => 2, FindingOutcome.Pass => 0, _ => 1 };
        return Rank(first) > Rank(second) ? first : second;
    }

    // ---- Yan menünün yanında açılan sayfalar ----------------------------------------

    /// <summary>Alttaki sayfa menüden veya parçadan açılandır; üsttekiler onun içinden açılan testlerdir.</summary>
    private readonly List<TestPage> _pages = [];
    private DisplayColorTestWindow? _fullScreen;
    private string? _pageMenuItem;
    private bool _leaving, _exiting;

    internal void OpenPage(TestPage page)
    {
        _pages.Add(page);
        PageArea.Children.Add(page);
        ShowTopPage();
    }

    internal void ClosePage(TestPage page)
    {
        int index = _pages.IndexOf(page);
        if (index < 0) return;
        var closing = _pages.Skip(index).ToList();
        _pages.RemoveRange(index, closing.Count);
        foreach (var item in closing) PageArea.Children.Remove(item);
        ShowTopPage();
        // Önce alttaki kapanır; böylece üstteki kapanınca sıradaki adımı açmaya çalışmaz.
        foreach (var item in closing) item.NotifyClosed();
    }

    private void ShowTopPage()
    {
        var top = _pages.LastOrDefault();
        if (top is null) _pageMenuItem = null;
        foreach (var page in _pages) page.Visibility = page == top ? Visibility.Visible : Visibility.Collapsed;
        HomeArea.Visibility = top is null ? Visibility.Visible : Visibility.Collapsed;
        _chat.Visibility = top is { ShowsChat: false } ? Visibility.Collapsed : Visibility.Visible;
        Title = top?.Title ?? "pCheck-up";
        // Yeni görünen sayfa hemen odak alabilsin.
        PageArea.UpdateLayout();
        PaintMenu();
    }

    /// <summary>Açık sayfaları kapatır. Test sürüyorsa önce sorar; kullanıcı kalmak isterse false döner.</summary>
    private async Task<bool> LeavePagesAsync()
    {
        if (_leaving) return false;
        if (_pages.Count == 0) return true;
        _leaving = true;
        try
        {
            var warning = _pages.Select(p => p.LeaveWarning).FirstOrDefault(w => w is not null);
            if (warning is not null && await AskAsync("Testten çıkılsın mı?", warning, "Teste devam et", "Testten çık", "") != ContentDialogResult.Secondary) return false;
            foreach (var page in _pages.ToList()) await page.PrepareToLeaveAsync();
            if (_pages.Count > 0) ClosePage(_pages[0]);
            return true;
        }
        finally { _leaving = false; }
    }

    private async void OnMenuClick(object sender, RoutedEventArgs e)
    {
        var item = AutomationProperties.GetName((Button)sender);
        if (_testing || item == _pageMenuItem && _pages.Count == 1) return;
        if (!await LeavePagesAsync()) return;
        switch (item)
        {
            case "Genel bakış": ViewModel.ShowOverviewCommand.Execute(null); break;
            case "Yeniden tara": ViewModel.RescanCommand.Execute(null); break;
            case "Yeni oturum": ViewModel.StartFreshSessionCommand.Execute(null); break;
            default: OpenMenuPage(item); break;
        }
        PaintMenu();
    }

    private void OpenMenuPage(string item)
    {
        TestPage page = item switch
        {
            "Hızlı test" => new QuickInspectionPage(_coordinator, ViewModel.RefreshFromCoordinatorSession),
            "Benchmark" => new BenchmarkPage(_coordinator, ViewModel.RefreshFromCoordinatorSession),
            "Sonuçlar" => new OverallDecisionPage(_coordinator, ViewModel.RefreshFromCoordinatorSession),
            _ => new PermissionsPage()
        };
        _pageMenuItem = item;
        OpenPage(page);
    }

    private async void SelectDevice(DeviceItemViewModel device)
    {
        if (_testing || !await LeavePagesAsync()) return;
        ViewModel.SelectDeviceCardCommand.Execute(device);
        PaintMenu();
    }

    /// <summary>Yeşil satırdaki yazı ve simge rahat okunsun diye bir ton koyulaşır.</summary>
    private static void PaintLine(Panel line, bool on)
    {
        var brush = Theme.Brush(on ? Theme.OnAccent : Theme.Ink);
        foreach (var part in line.Children)
        {
            if (part is TextBlock text) text.Foreground = brush;
            else if (part is IconElement icon) icon.Foreground = brush;
        }
    }

    /// <summary>Açık olan sayfayı yan menüde yeşil gösterir.</summary>
    private void PaintMenu()
    {
        var active = _pageMenuItem ?? (ViewModel.SelectedDevice is null ? "Genel bakış" : null);
        foreach (var button in ComputerMenu.Children.OfType<Button>())
        {
            bool on = AutomationProperties.GetName(button) == active;
            button.Background = new SolidColorBrush(on ? Theme.Accent : Colors.Transparent);
            button.FontWeight = on ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            if (button.Content is Panel line) PaintLine(line, on);
        }
        QueueMenuUpdate();
    }

    /// <summary>Ekran renkleri bütün paneli kaplamak zorunda olduğu için tek istisna olarak tam ekran açılır.</summary>
    internal void OpenFullScreen(DisplayColorTestWindow test)
    {
        _fullScreen = test;
        Root.IsHitTestVisible = false;
        test.Closed += (_, _) =>
        {
            _fullScreen = null;
            Root.IsHitTestVisible = true;
            Activate();
        };
        test.ActivateAndFocus();
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting) return;
        if (_fullScreen is not null || _leaving) { args.Cancel = true; return; }
        if (_pages.All(p => p.LeaveWarning is null)) return;
        args.Cancel = true;
        if (!await LeavePagesAsync()) return;
        _exiting = true;
        Close();
    }

    private async void OnFirstActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _ = OfferUpdateAsync();
        await ViewModel.InitializeAsync();

        // İzinler sayfası yalnızca ilk açılışta kendiliğinden görünür.
        try
        {
            var marker = Path.Combine(_coordinator.StorageDirectoryPath, "izinler-gosterildi");
            if (File.Exists(marker)) return;
            Directory.CreateDirectory(_coordinator.StorageDirectoryPath);
            File.WriteAllText(marker, "");
            if (_pages.Count == 0) OpenMenuPage("İzinler");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private async Task OfferUpdateAsync()
    {
        var card = await UpdateCard.BuildAsync(
            () => !_testing && !_leaving && _fullScreen is null && _pages.Count == 0,
            () => { _exiting = true; Close(); });
        if (card is null) return;
        UpdateHost.Content = card;
        UpdateHost.Visibility = Visibility.Visible;
    }

    private void OnHardwareCardClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DeviceItemViewModel vm)
        {
            SelectDevice(vm);
        }
    }

    private Task LaunchDisplayColorTestWindowAsync(HardwareDevice displayDevice)
    {
        var colors = _coordinator.GetStandardFiveColors();
        var testWin = new DisplayColorTestWindow(
            displayDevice,
            colors,
            dev => _coordinator.IsDisplayStillConnectedAsync(dev),
            req => ViewModel.CompleteColorTestFromWindowAsync(req));

        OpenFullScreen(testWin);
        return Task.CompletedTask;
    }

    private Task ShowIdentifyMonitorBannerAsync(HardwareDevice displayDevice)
    {
        var bannerWin = new MonitorIdentifyWindow(displayDevice);
        bannerWin.Activate();
        return Task.CompletedTask;
    }

    private async Task<string?> PickLocalPhotoFileAsync()
    {
        try
        {
            var picker = new FileOpenPicker();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".png");

            var file = await picker.PickSingleFileAsync();
            return file?.Path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Kartlar pencerenin genişliğini boşluk kalmadan paylaşır.</summary>
    private void OnCardsResized(object sender, SizeChangedEventArgs e)
    {
        if (((GridView)sender).ItemsPanelRoot is ItemsWrapGrid panel && e.NewSize.Width > 0)
        {
            // Son sütunun alta düşmemesi için küçük bir pay bırakılır; 5 sütun 12 parçayı dengesiz dizer.
            var width = e.NewSize.Width - 8;
            var columns = Math.Max(1, (int)(width / 235));
            panel.ItemWidth = Math.Floor(width / (columns == 5 ? 4 : columns));
        }
    }
}

internal static class WindowLayout
{
    /// <summary>Pencereyi ekranı dolduracak şekilde açar; küçültülürse makul bir boyuta iner.</summary>
    public static void Fill(AppWindow window)
    {
        Fit(window, 1320, 860);
        (window.Presenter as OverlappedPresenter)?.Maximize();
    }

    public static void Fit(AppWindow window, int width, int height)
    {
        var area = DisplayArea.GetFromWindowId(window.Id, DisplayAreaFallback.Primary).WorkArea;
        width = Math.Min(area.Width, width);
        height = Math.Min(area.Height, height);
        window.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2,
            area.Y + (area.Height - height) / 2, width, height));
    }
}
