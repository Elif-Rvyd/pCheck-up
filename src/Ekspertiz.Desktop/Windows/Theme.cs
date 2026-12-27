using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Bütün sayfaların ortak görünümü: krem zemin, yeşil ana düğme, turuncu ikinci düğme, yalnızca durum için renk.</summary>
internal static class Theme
{
    public static readonly Color
        Background = Rgb(0xFBF9ED), Surface = Rgb(0xFFFEF9), Inner = Rgb(0xF4F1E8),
        Raised = Rgb(0xE0DBCD), Line = Rgb(0xE4E1D8), Ink = Rgb(0x5A3E2B), Muted = Rgb(0x735743),
        Accent = Rgb(0x87A96B), Data = Rgb(0x5E7D46),
        White = Rgb(0xFFFFFF), Orange = Rgb(0xE8A93C), OnAccent = Rgb(0x3B2718),
        Good = Rgb(0x24683A), Warn = Rgb(0x8A5400), Bad = Rgb(0xB01C1C),
        GoodFill = Rgb(0xE6F2E8), WarnFill = Rgb(0xFDF1D6), BadFill = Rgb(0xF9EDD8);

    private static Color Rgb(int value) => Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value);

    public static SolidColorBrush Brush(Color color) => new(color);

    /// <summary>Windows'ta animasyonlar kapalıysa hareketli yönergeler sabit gösterilir.</summary>
    public static bool Animated { get; } = new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    /// <summary>Pencere çubuğunu uygulamanın zeminiyle aynı renge getirir.</summary>
    public static void Dress(Window window)
    {
        window.AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "ekspertiz.ico"));
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;
        var bar = window.AppWindow.TitleBar;
        bar.BackgroundColor = bar.InactiveBackgroundColor = bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Background;
        bar.ForegroundColor = bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = Ink;
        bar.InactiveForegroundColor = bar.ButtonInactiveForegroundColor = Muted;
        bar.ButtonHoverBackgroundColor = Raised;
        bar.ButtonPressedBackgroundColor = Inner;
    }

    /// <summary>Düğmeler tam oval görünür; App.xaml içindeki değerle aynıdır.</summary>
    public static CornerRadius ButtonRadius { get; } = new(20);

    public static Button Button(string text, bool primary, RoutedEventHandler? click = null)
    {
        var button = new Button { Content = text, Padding = new Thickness(18, 8, 18, 8), CornerRadius = ButtonRadius };
        if (primary)
        {
            button.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"];
            button.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            button.Padding = new Thickness(24, 9, 24, 9);
        }
        if (click is not null) button.Click += click;
        return button;
    }

    /// <summary>Cam kart: düz krem zeminin üstünde parlak kenarlı, içinden ışık geçen, hafif gölgeli yüzey. App.xaml'daki kart fırçalarıyla aynıdır.</summary>
    public static Border Card(UIElement child) => Lift(new Border
    {
        Background = Glass(), BorderBrush = GlassEdge(Accent), BorderThickness = new Thickness(1.5),
        CornerRadius = new CornerRadius(18), Padding = new Thickness(18), Child = child
    });

    /// <summary>Kartı zeminden biraz yükseltir.</summary>
    public static Border Lift(Border card)
    {
        card.Shadow = new ThemeShadow();
        card.Translation = new System.Numerics.Vector3(0, 0, 14);
        return card;
    }

    /// <summary>Çapraz ışık yansıması: beyaz, açık yeşil, yeniden beyaz, açık altın.</summary>
    public static LinearGradientBrush Glass() => Diagonal((White, 0), (Rgb(0xEDF4E5), .28), (White, .5), (Rgb(0xFDF6E6), .76), (Rgb(0xF8ECD2), 1));

    /// <summary>Aynı yansıma, durum renginin içinde.</summary>
    public static LinearGradientBrush Glass(Color tint) => Diagonal((White, 0), (tint, .3), (Fade(tint, 0x80), .52), (tint, 1));

    public static LinearGradientBrush GlassEdge(Color color) => Diagonal((Line, 0), (White, .12), (Fade(color, 0x59), .5), (Fade(color, 0xA6), 1));

    private static LinearGradientBrush Diagonal(params (Color Color, double Offset)[] stops)
    {
        var brush = new LinearGradientBrush { StartPoint = new global::Windows.Foundation.Point(0, 0), EndPoint = new global::Windows.Foundation.Point(1, 1) };
        foreach (var (color, offset) in stops) brush.GradientStops.Add(new GradientStop { Color = color, Offset = offset });
        return brush;
    }

    private static Color Fade(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    public static Border InnerBox(UIElement child) => new()
    {
        Background = Brush(Fade(White, 0x8C)), BorderBrush = Brush(Fade(Accent, 0x4D)), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Child = child
    };

    /// <summary>Sayfa başlığı, kısa açıklaması ve varsa sağdaki geri dönüş düğmesi.</summary>
    public static Border Header(string title, string subtitle, UIElement? action = null)
    {
        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children = { ExpectedResultsPanel.Text(title, 18, true), ExpectedResultsPanel.Text(subtitle, 13, false, Muted) }
        });
        if (action is null) return Card(grid);
        ((FrameworkElement)action).VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn((FrameworkElement)action, 1);
        grid.Children.Add(action);
        return Card(grid);
    }

    /// <summary>Cümlenin sonunda tıklanabilir metin gösterir.</summary>
    public static TextBlock TextWithLink(string text, string link, Action run)
    {
        var block = ExpectedResultsPanel.Text("", 13, false, Muted);
        block.Inlines.Add(new Run { Text = text + " " });
        var hyperlink = new Hyperlink { Foreground = Brush(Ink), UnderlineStyle = UnderlineStyle.Single };
        hyperlink.Inlines.Add(new Run { Text = link });
        hyperlink.Click += (_, _) => run();
        block.Inlines.Add(hyperlink);
        return block;
    }

    /// <summary>Yeni gelen bölümü hafifçe yukarı kaydırarak belirginleştirir.</summary>
    public static void Appear(UIElement element, double distance = 14, int milliseconds = 450)
    {
        if (!Animated) return;
        var move = new TranslateTransform();
        element.RenderTransform = move;
        var board = new Storyboard();
        Animate(board, element, "Opacity", 0, 1, milliseconds);
        Animate(board, move, "Y", distance, 0, milliseconds);
        board.Begin();
    }

    public static void Animate(Storyboard board, DependencyObject target, string property, double from, double to, int milliseconds)
    {
        var animation = new DoubleAnimation
        {
            From = from, To = to, Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = new ExponentialEase { Exponent = 5, EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        board.Children.Add(animation);
    }
}
