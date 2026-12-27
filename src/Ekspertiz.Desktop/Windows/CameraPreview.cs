using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;

namespace Ekspertiz.Desktop.Windows;

/// <summary>
/// Kamera görüntüsünü canlı gösterir. Kareler doğrudan kameradan okunur, kaydedilmez.
/// Hazır oynatıcı bazı kameralarda hata vermeden boş kaldığı için kullanılmaz; ilk kare gelmeden "açıldı" denmez.
/// </summary>
internal sealed class CameraPreview
{
    private const int FirstFrameTimeoutSeconds = 8;

    private readonly SoftwareBitmapSource _bitmap = new();
    private readonly Image _screen;
    private readonly Border _frame;
    private readonly TextBlock _message = ExpectedResultsPanel.Text("", 13, true);
    private readonly Button _toggle, _permission;
    private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();
    private readonly DispatcherQueueTimer _timeout;
    private MediaCapture? _capture;
    private MediaFrameReader? _reader;
    private int _drawing;
    private bool _busy, _closed, _live;

    public RadioButton Clear { get; } = new() { Content = "Görüntü net", GroupName = "kamera", IsEnabled = false };
    public RadioButton Faulty { get; } = new() { Content = "Sorun var", GroupName = "kamera", IsEnabled = false };
    public bool? Result => Clear.IsChecked == true ? true : Faulty.IsChecked == true ? false : null;
    public UIElement View { get; }

    public CameraPreview()
    {
        _screen = new Image { Source = _bitmap, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform };
        AutomationProperties.SetName(_screen, "Kamera görüntüsü");
        _frame = new Border
        {
            Width = 560, Height = 315, CornerRadius = new CornerRadius(10), Background = Theme.Brush(Theme.Ink),
            HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed, Child = _screen
        };
        _toggle = Theme.Button("Kamerayı aç", true, async (_, _) => { if (_capture is null) await OpenAsync(); else Close(); });
        _permission = Theme.Button("Kamera iznini aç", false, (_, _) => AppPermissions.OpenSettings(AppPermissions.Camera));
        _permission.Visibility = Visibility.Collapsed;
        _timeout = _queue.CreateTimer();
        _timeout.Interval = TimeSpan.FromSeconds(FirstFrameTimeoutSeconds);
        _timeout.IsRepeating = false;
        _timeout.Tick += (_, _) =>
        {
            if (_live || _capture is null) return;
            Close();
            _message.Text = "Kamera açıldı ama görüntü göndermedi. Zoom veya tarayıcı gibi kamerayı kullanan uygulamaları kapatıp yeniden deneyin.";
        };
        View = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                ExpectedResultsPanel.Text("Görüntü burada canlı görünür. Kaydedilmez.", 13, false, Theme.Muted),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _toggle, _permission } },
                _message, _frame,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { Clear, Faulty } }
            }
        };
        ((FrameworkElement)View).Unloaded += (_, _) => { _closed = true; Close(); };
    }

    private async Task OpenAsync()
    {
        if (_busy) return;
        if (!AppPermissions.IsAllowed(AppPermissions.Camera)) { AskPermission(); return; }
        _busy = true;
        _toggle.IsEnabled = false;
        _permission.Visibility = Visibility.Collapsed;
        _message.Text = "Kamera açılıyor…";
        MediaCapture? capture = null;
        MediaFrameReader? reader = null;
        try
        {
            capture = new MediaCapture();
            // Cpu: kareler ekran kartında kalmaz, her bilgisayarda okunabilir bit eşlem olarak gelir.
            await capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                StreamingCaptureMode = StreamingCaptureMode.Video, MemoryPreference = MediaCaptureMemoryPreference.Cpu
            });
            var source = capture.FrameSources.Values.Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color)
                .OrderByDescending(s => s.Info.MediaStreamType == MediaStreamType.VideoPreview).FirstOrDefault()
                ?? throw new InvalidOperationException("Kamera renkli görüntü vermiyor.");
            reader = await capture.CreateFrameReaderAsync(source, global::Windows.Media.MediaProperties.MediaEncodingSubtypes.Bgra8);
            reader.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            reader.FrameArrived += OnFrameArrived;
            capture.Failed += (sender, args) => _queue.TryEnqueue(() =>
            {
                if (!ReferenceEquals(sender, _capture)) return;
                Close();
                _message.Text = $"Kamera bağlantısı kesildi. Yeniden deneyin. ({args.Message.Trim()})";
            });
            _live = false;
            _capture = capture;
            _reader = reader;
            var status = await reader.StartAsync();
            if (_closed) { Close(); return; }
            if (status != MediaFrameReaderStartStatus.Success)
            {
                Close();
                _message.Text = status == MediaFrameReaderStartStatus.ExclusiveControlNotAvailable
                    ? "Kamerayı başka bir uygulama kullanıyor. Onu kapatıp yeniden deneyin."
                    : "Kamera görüntü vermeye başlamadı. Yeniden deneyin.";
                return;
            }
            if (!_live) _timeout.Start();
            _toggle.Content = "Kamerayı kapat";
        }
        catch (Exception ex)
        {
            if (_capture is null) { reader?.Dispose(); capture?.Dispose(); }
            else Close();
            if (ex is UnauthorizedAccessException) AskPermission();
            else _message.Text = ex is COMException or InvalidOperationException && (uint)ex.HResult is 0xC00DABE0 or 0x80070490
                ? "Windows bir kamera bulamadı. Klavyedeki kamera tuşunu veya kamera kapağını kontrol edin."
                : $"Kamera açılamadı. Başka bir uygulama kullanıyorsa onu kapatıp yeniden deneyin. ({ex.Message.Trim()})";
        }
        finally { _busy = false; _toggle.IsEnabled = true; }
    }

    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        // Önceki kare hâlâ çiziliyorsa bu kare atlanır; görüntü geriden gelmez.
        if (Interlocked.Exchange(ref _drawing, 1) == 1) return;
        SoftwareBitmap? picture = null;
        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            if (frame?.VideoMediaFrame?.SoftwareBitmap is { } raw)
                using (raw) picture = SoftwareBitmap.Convert(raw, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or COMException) { }
        if (picture is null || !_queue.TryEnqueue(async () => await DrawAsync(sender, picture)))
        {
            picture?.Dispose();
            Interlocked.Exchange(ref _drawing, 0);
        }
    }

    private async Task DrawAsync(MediaFrameReader sender, SoftwareBitmap picture)
    {
        try
        {
            if (!ReferenceEquals(sender, _reader)) return;
            await _bitmap.SetBitmapAsync(picture);
            if (_live || !ReferenceEquals(sender, _reader)) return;
            _live = true;
            _timeout.Stop();
            _frame.Visibility = Visibility.Visible;
            Clear.IsEnabled = Faulty.IsEnabled = true;
            _message.Text = "Kamera çalışıyor. Görüntü siyahsa kamera kapağını açın, sonra aşağıdan sonucu seçin.";
        }
        catch (Exception ex) when (ex is ObjectDisposedException or COMException) { }
        finally { picture.Dispose(); Interlocked.Exchange(ref _drawing, 0); }
    }

    private void AskPermission()
    {
        _message.Text = "Kamera izni kapalı. \"Kamera iznini aç\" düğmesine basın, açılan Windows sayfasında kamera erişimini ve masaüstü uygulamalarının erişimini açın.";
        _permission.Visibility = Visibility.Visible;
    }

    public void Close()
    {
        _timeout.Stop();
        if (_capture is null) return;
        var (reader, capture) = (_reader, _capture);
        _reader = null;
        _capture = null;
        if (reader is not null) { reader.FrameArrived -= OnFrameArrived; reader.Dispose(); }
        capture.Dispose();
        _frame.Visibility = Visibility.Collapsed;
        _toggle.Content = "Kamerayı aç";
        _message.Text = "";
    }
}
