using Ekspertiz.Domain.Models;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace Ekspertiz.Desktop.Windows;

/// <summary>
/// İki monitör bağlıyken veya belirsiz eşleşme durumunda kullanıcının seçtiği ekranın
/// fiziksel olarak hangi monitör olduğunu 2.5 saniye boyunca ilgili ekranın ortasında büyük bir etiketle gösterir.
/// </summary>
public sealed class MonitorIdentifyWindow : Window
{
    public MonitorIdentifyWindow(HardwareDevice displayDevice)
    {
        Title = "Ekran Tanımlama";

        var card = new Border
        {
            Background = Theme.Brush(Theme.Surface),
            BorderBrush = Theme.Brush(Theme.Ink),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(28, 22, 28, 22),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Text = "Seçtiğiniz ekran bu",
                        FontSize = 22,
                        FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                        Foreground = Theme.Brush(Theme.Ink),
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = displayDevice.DisplayTitle,
                        FontSize = 18,
                        Foreground = new SolidColorBrush(Colors.White),
                        HorizontalAlignment = HorizontalAlignment.Center
                    },
                    new TextBlock
                    {
                        Text = displayDevice.CapacityOrSpec ?? "",
                        FontSize = 14,
                        Foreground = Theme.Brush(Theme.Muted),
                        HorizontalAlignment = HorizontalAlignment.Center
                    }
                }
            }
        };

        Content = new Grid
        {
            Background = Theme.Brush(Theme.Background),
            Children = { card }
        };

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var appWindow = AppWindow.GetFromWindowId(windowId);

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
            presenter.SetBorderAndTitleBar(true, false);
        }

        var disp = displayDevice.DisplayInfo;
        if (disp is not null)
        {
            const int boxW = 540;
            const int boxH = 200;
            var posX = disp.BoundsX + ((disp.WidthPx - boxW) / 2);
            var posY = disp.BoundsY + ((disp.HeightPx - boxH) / 2);
            appWindow.MoveAndResize(new RectInt32(posX, posY, boxW, boxH));
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Close();
        };
        timer.Start();
    }
}
