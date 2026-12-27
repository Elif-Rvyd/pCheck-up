using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Her parçanın yüzü, kolları ve bacakları olan figürü. İfadesi o parçanın test sonucuna göre değişir.</summary>
internal static class DeviceFigure
{
    private enum Mood { Unknown, Good, Warning, Bad }

    /// <summary>Gövdenin yüz, omuz ve kalça yerleri.</summary>
    private sealed record Body(double Left, double Right, double Shoulder, double Bottom, double FaceX, double FaceY, Color Skin, double FaceScale = 1);

    private static readonly Color
        Ink = Theme.Ink, White = Rgb(0xFFFFFF), Gold = Theme.Orange, Red = Rgb(0xD9534A),
        Steel = Rgb(0xC9CED2), Dark = Rgb(0x6B6D72), Drop = Rgb(0x8CC4E0);

    private static Color Rgb(int value) => Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value);

    public static UIElement Build(string shortName, HardwareDevice device, IReadOnlyList<ExpectedResultRow> rows)
    {
        bool disk = device.Category == HardwareCategory.Storage;
        bool spinning = disk && device.CapacityOrSpec?.Contains("HDD", StringComparison.OrdinalIgnoreCase) == true;
        string name = shortName switch { "Grafik" => "Ekran kartı", "Ses" => "Ses ve kamera", "Bağlantı" => "Bağlantılar", _ when disk => spinning ? "Disk" : "SSD", _ => shortName };
        var worst = rows.Where(r => r.Status is ExpectationStatus.Bad or ExpectationStatus.Warning).OrderByDescending(r => r.Status).FirstOrDefault();
        int waiting = rows.Count(r => r.Status == ExpectationStatus.Unknown && !r.Absent);
        var mood = worst?.Status == ExpectationStatus.Bad ? Mood.Bad : worst is not null ? Mood.Warning
            : rows.Any(r => r.Status == ExpectationStatus.Good) ? Mood.Good : Mood.Unknown;

        string title = mood switch
        {
            Mood.Bad => shortName switch
            {
                "Pil" => "Pil yorgun ve bitkin", "İşlemci" => "İşlemci zorlanıyor", "Bellek" => "Bellek iyi değil",
                "Soğutma" => "Soğutma bunalmış", "Wi-Fi" => "Wi-Fi güçsüz düşmüş", "Ekran" => "Ekranın keyfi yok",
                "Bağlantı" => "Bağlantılarda sorun var", _ when disk => $"{name} çok yorgun", _ => $"{name} iyi değil"
            },
            Mood.Warning => $"{name} biraz endişeli",
            Mood.Good => $"{name} gayet iyi",
            _ when rows.Count > 0 && rows.All(r => r.Absent) => $"{name} bu bilgisayarda yok",
            _ => $"{name} test edilmeyi bekliyor"
        };
        string detail = worst is not null ? $"{worst.Label}: {worst.Measured}. Normal değer: {worst.Expected}"
            : mood == Mood.Good ? waiting == 0 ? "Ölçülen bütün değerler normal." : $"Ölçülen değerler normal. {waiting} değerin sonucu henüz yok."
            : waiting > 0 ? "Test yapılınca nasıl olduğunu burada görürsünüz." : "Olmayan parça ölçülmez, arıza sayılmaz.";

        double? health = rows.FirstOrDefault(r => r.TestCode == "B1" && r.Value.HasValue)?.Value;
        var words = new StackPanel
        {
            Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                ExpectedResultsPanel.Text(title, 22, true, mood switch { Mood.Bad => Theme.Bad, Mood.Warning => Theme.Warn, Mood.Good => Theme.Good, _ => Theme.Ink }),
                ExpectedResultsPanel.Text(detail, 14, false, Theme.Muted)
            }
        };
        Grid.SetColumn(words, 1);
        var card = Theme.Card(new Grid
        {
            ColumnSpacing = 22,
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() },
            Children = { Draw(disk ? spinning ? "HDD" : "SSD" : shortName, mood, health), words }
        });
        if (mood is Mood.Bad or Mood.Warning or Mood.Good) card.Background = Theme.Glass(mood switch { Mood.Bad => Theme.BadFill, Mood.Warning => Theme.WarnFill, _ => Theme.GoodFill });
        if (mood == Mood.Bad) card.BorderBrush = Theme.Brush(Theme.Bad);
        return card;
    }

    // ---- Figür: çizim alanı 200 × 176, ayaklar 166'da -------------------------------

    private static FrameworkElement Draw(string part, Mood mood, double? health)
    {
        var board = new Storyboard();
        // Geniş parçaların elleri yanlara taşar; kenarlarda onlara yer bırakılır.
        var art = new Canvas { Width = 236, Height = 176 };
        art.Children.Add(At(new Ellipse { Width = 104, Height = 11, Fill = Theme.Brush(Ink), Opacity = .13 }, 66, 161));

        var figure = new Canvas { Width = 200, Height = 176 };
        var legs = new Canvas();
        var arms = new Canvas();
        var torso = new Canvas();
        var body = Torso(part, torso, mood, health, board);

        // Yorgunken gövde yana yatar ve çöker, bacaklar bükülür. Ayaklar hep yerde kalır.
        double hip = mood == Mood.Bad ? body.Bottom + 7 : body.Bottom;
        double middle = (body.Left + body.Right) / 2;
        foreach (int side in new[] { -1, 1 })
        {
            double x = middle + side * 17, foot = middle + side * (mood == Mood.Bad ? 24 : 19);
            double knee = mood == Mood.Bad ? side * 13 : 0;
            legs.Children.Add(Shape(Text($"M{x},{hip - 6} Q{x + knee},{(hip + 158) / 2} {foot},158"), null, Ink, 6));
            legs.Children.Add(Shape(Text($"M{foot - 8 + side * 3},165 a9,8 0 0 1 18,0 Z"), Theme.Accent, Ink, 2.5));
        }
        foreach (int side in new[] { -1, 1 }) arms.Children.Add(Arm(side, body, mood, board));

        var upper = new Canvas { Width = 200, Height = 176, Children = { arms, torso } };
        Face(upper, body, mood, board);
        var pose = new CompositeTransform { CenterX = middle, CenterY = body.Bottom };
        upper.RenderTransform = pose;
        if (mood == Mood.Bad) { pose.Rotation = -4; pose.TranslateY = 7; }

        figure.Children.Add(legs);
        figure.Children.Add(upper);
        art.Children.Add(At(figure, 18, 0));

        // Mutluyken zıplar gibi esner, yorgunken ağır ağır nefes alır.
        var (scale, seconds) = mood switch { Mood.Good => (1.035, .55), Mood.Bad => (.955, 2.1), _ => (1.015, 1.5) };
        Swing(board, pose, "ScaleY", 1, scale, seconds);
        if (mood == Mood.Good) Swing(board, pose, "Rotation", -1.6, 1.6, 1.1);

        var view = new Viewbox { Width = 236, Height = 176, Child = art };
        AutomationProperties.SetAccessibilityView(view, AccessibilityView.Raw);
        if (Theme.Animated)
        {
            view.Loaded += (_, _) => board.Begin();
            view.Unloaded += (_, _) => board.Stop();
        }
        return view;
    }

    private static Canvas Arm(int side, Body body, Mood mood, Storyboard board)
    {
        double x = side < 0 ? body.Left + 3 : body.Right - 3, y = body.Shoulder;
        var (elbowX, elbowY, handX, handY) = mood switch
        {
            Mood.Good => (20, 2, 25, -31),
            Mood.Warning => (24, 14, 9, 32),
            Mood.Bad => (13, 14, 9, 47),
            _ => (18, 10, 19, 32)
        };
        double hx = x + side * handX, hy = y + handY;
        var arm = new Canvas
        {
            Children =
            {
                Shape(Text($"M{x},{y} Q{x + side * elbowX},{y + elbowY} {hx},{hy}"), null, Ink, 6),
                At(new Ellipse { Width = 17, Height = 17, Fill = Theme.Brush(White), Stroke = Theme.Brush(Ink), StrokeThickness = 2.5 }, hx - 8.5, hy - 8.5),
                // Başparmak
                Shape(Text($"M{hx - side * 6},{hy + (mood == Mood.Good ? 1 : 2)} q{-side * 5},{(mood == Mood.Good ? -2 : 2)} {-side * 5},{(mood == Mood.Good ? -7 : 6)}"), null, Ink, 3)
            }
        };
        var turn = new RotateTransform { CenterX = x, CenterY = y };
        arm.RenderTransform = turn;
        if (mood == Mood.Good) Swing(board, turn, "Angle", side > 0 ? -8 : 5, side > 0 ? 20 : -4, side > 0 ? .32 : .7);
        else if (mood == Mood.Bad) Swing(board, turn, "Angle", -3, 3, 2.1);
        else Swing(board, turn, "Angle", -2, 3, 1.5);
        return arm;
    }

    private static void Face(Canvas canvas, Body body, Mood mood, Storyboard board)
    {
        var face = new Canvas
        {
            Width = 80, Height = 60,
            RenderTransform = new CompositeTransform { ScaleX = body.FaceScale, ScaleY = body.FaceScale, CenterX = 40, CenterY = 30 }
        };
        canvas.Children.Add(At(face, body.FaceX - 40, body.FaceY - 30));
        void Add(UIElement shape) => face.Children.Add(shape);

        Add(At(new Ellipse { Width = 12, Height = 7, Fill = Theme.Brush(Gold), Opacity = mood == Mood.Bad ? .3 : .5 }, 3, 33));
        Add(At(new Ellipse { Width = 12, Height = 7, Fill = Theme.Brush(Gold), Opacity = mood == Mood.Bad ? .3 : .5 }, 65, 33));

        var eyes = new Canvas { Width = 80, Height = 44, RenderTransformOrigin = new Point(.5, .5) };
        var pupils = new Canvas();
        foreach (double x in new[] { 25.0, 55.0 })
        {
            eyes.Children.Add(At(new Ellipse { Width = 20, Height = 22, Fill = Theme.Brush(White), Stroke = Theme.Brush(Ink), StrokeThickness = 2 }, x - 10, 11));
            double down = mood == Mood.Bad ? 5 : 0;
            pupils.Children.Add(At(new Ellipse { Width = 10, Height = 11, Fill = Theme.Brush(Ink) }, x - 5, 17 + down));
            pupils.Children.Add(At(new Ellipse { Width = 4, Height = 4, Fill = Theme.Brush(White) }, x - 3, 18.5 + down));
        }
        eyes.Children.Add(pupils);
        if (mood == Mood.Bad)
            foreach (double x in new[] { 25.0, 55.0 })
            {
                eyes.Children.Add(Shape(Text($"M{x - 10.5},23 A10.5,11.5 0 0 1 {x + 10.5},23 Z"), Mix(body.Skin, Ink, .16), Ink, 2));
                eyes.Children.Add(Shape(Text($"M{x - 8},37 q8,5 16,0"), null, Mix(body.Skin, Ink, .5), 2));
            }
        Add(eyes);

        if (mood is Mood.Bad or Mood.Warning)
        {
            Add(Shape("M14,9 Q21,2 32,1", null, Ink, 3));
            Add(Shape("M66,9 Q59,2 48,1", null, Ink, 3));
            var drop = Shape("M0,0 C4,6 6,8 6,12 A6,6 0 0 1 -6,12 C-6,8 -4,6 0,0 Z", Drop, Ink, 1.8);
            var fall = new TranslateTransform();
            drop.RenderTransform = fall;
            Add(At(drop, 78, -4));
            Repeat(board, fall, "Y", 2.6, (0, 0), (.6, 0), (1.9, 26), (2.6, 26));
            Repeat(board, drop, "Opacity", 2.6, (0, 0), (.4, 1), (1.4, 1), (1.9, 0), (2.6, 0));
        }
        else if (mood == Mood.Good)
        {
            Add(Shape("M17,6 Q24,0 32,4", null, Ink, 3));
            Add(Shape("M63,6 Q56,0 48,4", null, Ink, 3));
        }

        switch (mood)
        {
            case Mood.Good:
                Add(Shape("M27,40 Q40,44 53,40 Q51,57 40,57 Q29,57 27,40 Z", Rgb(0x7A3B3B), Ink, 2.2));
                Add(Shape("M33,53 Q40,47 47,53 Q44,56 40,56 Q36,56 33,53 Z", Red));
                break;
            case Mood.Warning: Add(Shape("M29,49 q5.5,-6 11,0 q5.5,6 11,0", null, Ink, 3)); break;
            case Mood.Bad: Add(Shape("M28,53 Q40,41 52,53", null, Ink, 3.2)); break;
            default:
                Add(Shape("M33,48 Q40,51 47,48", null, Ink, 3));
                // Merakla sağa sola bakar.
                var look = new TranslateTransform();
                pupils.RenderTransform = look;
                Repeat(board, look, "X", 5, (0, 0), (1.2, 0), (1.4, -3.5), (2.5, -3.5), (2.7, 3.5), (3.9, 3.5), (4.1, 0), (5, 0));
                break;
        }

        var blink = new ScaleTransform();
        eyes.RenderTransform = blink;
        double pause = mood == Mood.Bad ? 2.6 : 4.2, slow = mood == Mood.Bad ? .35 : .09;
        Repeat(board, blink, "ScaleY", pause + slow * 3, (0, 1), (pause, 1), (pause + slow, .08), (pause + slow * 2.4, 1), (pause + slow * 3, 1));
    }

    // ---- Gövdeler ---------------------------------------------------------------------

    private static Body Torso(string part, Canvas canvas, Mood mood, double? health, Storyboard board)
    {
        Color Tint(int color) => mood == Mood.Bad ? Mix(Rgb(color), Red, .75) : Rgb(color);
        // Kırmızıyla beyaz karışınca pembe olur; sorunlu parçada açık yerler krem kalır.
        Color Light(Color skin, double share) => mood == Mood.Bad ? Rgb(0xF7E3C4) : Mix(skin, White, share);
        void Box(double x, double y, double w, double h, double radius, Color fill, double line = 3) =>
            canvas.Children.Add(At(new Rectangle { Width = w, Height = h, RadiusX = radius, RadiusY = radius, Fill = Theme.Brush(fill),
                Stroke = line > 0 ? Theme.Brush(Ink) : null, StrokeThickness = line }, x, y));
        void Dot(double x, double y, double r, Color fill, double line = 2) =>
            canvas.Children.Add(At(new Ellipse { Width = r * 2, Height = r * 2, Fill = Theme.Brush(fill), Stroke = Theme.Brush(Ink), StrokeThickness = line }, x - r, y - r));
        void Line(string data, Color color, double thickness = 3) => canvas.Children.Add(Shape(data, null, color, thickness));
        void Label(string text, double y)
        {
            var block = ExpectedResultsPanel.Text(text, 12, true, Ink);
            block.Width = 60; block.TextAlignment = TextAlignment.Center;
            canvas.Children.Add(At(block, 70, y));
        }
        void Fan(double x, double y, double r, Color blades)
        {
            var spin = new RotateTransform();
            var wheel = new Canvas { RenderTransform = spin };
            for (int i = 0; i < 6; i++)
            {
                var blade = Shape(Text($"M0,0 Q{r * .55},{-r * .5} {r * .28},{-r * .92} Q{-r * .25},{-r * .95} 0,0 Z"), blades, Ink, 1.5);
                blade.RenderTransform = new RotateTransform { Angle = i * 60 };
                wheel.Children.Add(blade);
            }
            canvas.Children.Add(At(wheel, x, y));
            Repeat(board, spin, "Angle", mood == Mood.Bad ? 9 : mood == Mood.Good ? 1.8 : 4, (0, 0), (mood == Mood.Bad ? 9 : mood == Mood.Good ? 1.8 : 4, 360));
        }

        switch (part)
        {
            case "Pil":
            {
                Color shell = mood == Mood.Bad ? Rgb(0xF7E3C4) : Rgb(0xFFF7E8);
                Box(84, 18, 32, 16, 5, Steel);
                Box(58, 30, 84, 104, 16, shell);
                double full = mood switch { Mood.Bad => .2, Mood.Unknown => .5, _ => Math.Clamp((health ?? 80) / 100, .3, 1) };
                double height = 92 * full;
                var fill = At(new Rectangle { Width = 72, Height = height, RadiusX = 10, RadiusY = 10,
                    Fill = Theme.Brush(mood switch { Mood.Bad => Red, Mood.Warning => Gold, Mood.Good => Rgb(0x8FC79A), _ => Steel }) }, 64, 128 - height);
                canvas.Children.Add(fill);
                if (mood == Mood.Bad) Repeat(board, fill, "Opacity", 1.8, (0, 1), (.9, .75), (1.8, 1));
                return new(58, 142, 82, 134, 100, 76, shell);
            }
            case "SSD":
            case "HDD":
            {
                Color skin = Tint(part == "SSD" ? 0x9CB8C9 : 0xB9BEC4);
                Box(54, 28, 92, 106, 12, skin);
                if (part == "HDD") Dot(100, 76, 40, Light(skin, .45));
                foreach (var (x, y) in new[] { (64.0, 38.0), (136.0, 38.0), (64.0, 124.0), (136.0, 124.0) }) Dot(x, y, 3.5, Steel, 1.5);
                Box(76, 111, 48, 17, 5, White, 2);
                Label(part, 111);
                return new(54, 146, 84, 134, 100, 74, skin);
            }
            case "İşlemci":
            {
                for (int i = 0; i < 6; i++)
                {
                    double at = 60 + i * 16;
                    Line(Text($"M{at},24 L{at},140"), Gold, 5);
                    double side = 42 + i * 16;
                    if (i is not (2 or 3)) Line(Text($"M42,{side} L158,{side}"), Gold, 5);
                }
                Color skin = Tint(0xA9C7B4);
                Box(50, 32, 100, 100, 9, skin);
                Box(61, 43, 78, 78, 7, Light(skin, .5), 2);
                canvas.Children.Add(Shape("M54,128 l0,-9 l9,9 Z", Gold));
                Label("CPU", 103);
                return new(50, 150, 86, 132, 100, 74, Light(skin, .5));
            }
            case "Bellek":
            {
                Color skin = Tint(0x9CC4A2);
                for (int i = 0; i < 13; i++) if (i != 6) Box(35 + i * 10, 124, 6, 12, 1, Gold, 1);
                Box(26, 50, 148, 78, 7, skin);
                foreach (double x in new[] { 34.0, 148.0 }) { Box(x, 60, 18, 25, 3, Dark, 1.5); Box(x, 92, 18, 25, 3, Dark, 1.5); }
                Label("RAM", 109);
                return new(26, 174, 88, 132, 100, 82, skin);
            }
            case "Grafik":
            {
                Color skin = Tint(0xC3B1D6);
                Box(40, 118, 74, 13, 2, Gold, 1.5);
                Box(22, 46, 156, 76, 10, skin);
                Dot(140, 84, 31, Mix(skin, Ink, .35));
                Fan(140, 84, 27, Light(skin, .5));
                Dot(140, 84, 6, Steel);
                return new(22, 178, 86, 126, 68, 85, skin, .95);
            }
            case "Anakart":
            {
                Color skin = Tint(0x9EC3B4);
                Box(44, 24, 112, 110, 8, skin);
                var wire = Light(skin, .55);
                Line("M54,62 l0,28 l8,8 M148,58 l0,34 l-7,7 M78,34 l22,0 l6,6 M64,124 l10,-8", wire, 2.5);
                Box(52, 32, 20, 20, 3, Dark, 1.5);
                for (int i = 0; i < 3; i++) Box(128 + i * 7, 31, 4, 22, 1, i == 1 ? Gold : White, 1.2);
                Box(82, 119, 58, 8, 2, Theme.Accent, 1.5);
                Dot(56, 121, 5, Gold, 1.5);
                return new(44, 156, 84, 134, 100, 80, skin);
            }
            case "Ekran":
            {
                Box(88, 124, 24, 14, 2, Dark, 2.5);
                Box(22, 28, 156, 100, 9, Dark);
                Color skin = Tint(0xBFDCE8);
                Box(31, 37, 138, 80, 4, skin, 2);
                Line("M42,58 L58,42 M42,72 L52,62", Light(skin, .8), 4);
                Dot(100, 122.5, 1.5, White, 0);
                return new(22, 178, 84, 136, 100, 78, skin, 1.1);
            }
            case "Soğutma":
            {
                Color skin = Tint(0xA9CBDD);
                Box(42, 24, 116, 112, 14, skin);
                Dot(100, 80, 51, Mix(skin, Ink, .4));
                Fan(100, 80, 49, Light(skin, .35));
                Dot(100, 80, 30, Light(skin, .7), 2.5);
                foreach (var (x, y) in new[] { (52.0, 34.0), (148.0, 34.0), (52.0, 126.0), (148.0, 126.0) }) Dot(x, y, 3.5, Steel, 1.5);
                return new(42, 158, 84, 136, 100, 80, Light(skin, .7), .66);
            }
            case "Klavye":
            {
                Color skin = Tint(0xD9CDBE), key = Light(skin, .75);
                Box(16, 48, 168, 86, 10, skin);
                for (int i = 0; i < 9; i++) Box(24 + i * 17.2, 54, 14, 11, 3, i == 4 ? Theme.Accent : key, 1.5);
                foreach (double y in new[] { 69.0, 84.0, 99.0 })
                    foreach (double x in new[] { 24.0, 41.2, 144.4, 161.6 }) Box(x, y, 14, 11, 3, key, 1.5);
                Box(24, 118, 24, 11, 3, key, 1.5); Box(54, 118, 92, 11, 3, key, 1.5); Box(152, 118, 24, 11, 3, key, 1.5);
                return new(16, 184, 90, 134, 100, 92, skin, .86);
            }
            case "Fare":
            {
                Color skin = Tint(0xDCCBA6);
                Line("M100,26 C100,8 122,18 126,6", Ink, 3.5);
                canvas.Children.Add(Shape("M100,24 C130,24 144,46 144,82 C144,116 126,136 100,136 C74,136 56,116 56,82 C56,46 70,24 100,24 Z", skin, Ink, 3));
                Line("M59,62 Q100,72 141,62 M100,25 L100,66", Ink, 2);
                Box(95, 34, 10, 21, 5, Gold, 2);
                return new(58, 142, 88, 134, 100, 98, skin, .92);
            }
            case "Ses":
            {
                Color skin = Tint(0xD8B99A);
                if (mood == Mood.Good)
                {
                    var waves = Shape("M40,46 q-9,10 0,22 M30,38 q-15,19 0,38 M160,46 q9,10 0,22 M170,38 q15,19 0,38", null, Theme.Data, 3.5);
                    canvas.Children.Add(waves);
                    Repeat(board, waves, "Opacity", 1.1, (0, .2), (.5, 1), (1.1, .2));
                }
                Box(52, 18, 96, 118, 12, skin);
                Dot(100, 36, 11, Dark, 2.5);
                Dot(100, 36, 4, Steel, 1.5);
                Dot(100, 90, 41, Mix(skin, Ink, .35), 2.5);
                Dot(100, 90, 36, Light(skin, .55));
                return new(52, 148, 90, 134, 100, 90, Light(skin, .55), .82);
            }
            case "Wi-Fi":
            {
                Color skin = Tint(0xEFE6D6);
                Line("M46,72 L36,26 M154,72 L164,26", Ink, 8);
                Line("M46,72 L36,26 M154,72 L164,26", Dark, 4);
                if (mood != Mood.Bad)
                {
                    var waves = Shape("M88,52 q12,-10 24,0 M78,42 q22,-18 44,0 M68,32 q32,-26 64,0", null, mood == Mood.Warning ? Gold : Theme.Data, 5);
                    canvas.Children.Add(waves);
                    Repeat(board, waves, "Opacity", 1.8, (0, .25), (.7, 1), (1.8, .25));
                }
                else Line("M88,52 q12,-10 24,0", Red, 5);
                Box(26, 62, 148, 72, 16, skin);
                foreach (double x in new[] { 38.0, 50.0 }) Dot(x, 124, 2.5, mood == Mood.Bad ? Red : Rgb(0x8FC79A), 1);
                return new(26, 174, 94, 134, 100, 97, skin, .95);
            }
            default:
            {
                Color skin = Tint(0xA9B9D8);
                Box(76, 10, 48, 36, 4, Steel);
                Box(85, 20, 11, 11, 1, Dark, 1.5);
                Box(104, 20, 11, 11, 1, Dark, 1.5);
                Box(56, 40, 88, 96, 16, skin);
                Line("M88,125 L112,125", Mix(skin, Ink, .4), 4);
                return new(56, 144, 86, 134, 100, 80, skin);
            }
        }
    }

    // ---- Yardımcılar -------------------------------------------------------------------

    private static string Text(FormattableString path) => FormattableString.Invariant(path);

    private static Microsoft.UI.Xaml.Shapes.Path Shape(string data, Color? fill, Color? stroke = null, double thickness = 0) =>
        AssistantFigure.Draw(data, fill, stroke, thickness);

    private static T At<T>(T shape, double left, double top) where T : UIElement
    {
        Canvas.SetLeft(shape, left);
        Canvas.SetTop(shape, top);
        return shape;
    }

    private static Color Mix(Color from, Color to, double share)
    {
        byte Part(byte a, byte b) => (byte)Math.Round(a + (b - a) * share);
        return Color.FromArgb(255, Part(from.R, to.R), Part(from.G, to.G), Part(from.B, to.B));
    }

    /// <summary>İki değer arasında yumuşakça gidip gelir.</summary>
    private static void Swing(Storyboard board, DependencyObject target, string property, double from, double to, double seconds)
    {
        var move = new DoubleAnimation
        {
            From = from, To = to, Duration = TimeSpan.FromSeconds(seconds), AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(move, target);
        Storyboard.SetTargetProperty(move, property);
        board.Children.Add(move);
    }

    private static void Repeat(Storyboard board, DependencyObject target, string property, double seconds, params (double At, double Value)[] steps)
    {
        var frames = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(seconds), RepeatBehavior = RepeatBehavior.Forever };
        foreach (var (at, value) in steps)
            frames.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at)), Value = value });
        Storyboard.SetTarget(frames, target);
        Storyboard.SetTargetProperty(frames, property);
        board.Children.Add(frames);
    }
}
