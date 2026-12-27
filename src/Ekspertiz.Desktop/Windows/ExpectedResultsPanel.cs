using System.Globalization;
using Ekspertiz.Domain.Models;
using Ekspertiz.Domain.Rules;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Tüm sayfalarda aynı görünen test sonuçları: durum çubuğu, normal sınıra göre grafik, yapay zeka alanı ve test açıklamaları.</summary>
internal static class ExpectedResultsPanel
{
    public static UIElement Build(IEnumerable<DiagnosticAttempt>? attempts, params string[] codes) =>
        Build(ExpectedResultRule.BuildMany(attempts ?? [], codes));

    public static UIElement Build(IReadOnlyList<ExpectedResultRow> rows) => new StackPanel
    {
        Spacing = 14, Children = { BuildResults(rows), AssistantPanel.Build(rows) }
    };

    public static UIElement BuildResults(IReadOnlyList<ExpectedResultRow> rows)
    {
        var stack = new StackPanel { Spacing = 10, Children = { Centered(Heading("Test sonuçları")) } };
        if (rows.All(r => r.Status == ExpectationStatus.Unknown && r.Problem is null) && !rows.Any(r => r.Absent))
        {
            stack.Children.Add(Theme.Card(Centered(Text("Henüz ölçüm yok. Testten sonra sonuçlar burada grafikle gösterilir.", 13, false, Theme.Muted))));
            return stack;
        }
        stack.Children.Add(BuildSummaryStrip(rows));
        stack.Children.Add(BuildChart(rows));
        return stack;
    }

    /// <summary>Testlerin neye baktığını ve nasıl ölçtüğünü anlatan düz metin; sayfanın en altında durur.</summary>
    public static UIElement BuildGuide(string title, IEnumerable<string> codes)
    {
        var stack = new StackPanel { Spacing = 10, Children = { Heading(title) } };
        foreach (var entry in TestGuide.For(codes))
        {
            var line = new Grid { ColumnSpacing = 16 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.Children.Add(Text(entry.Name, 13, true));
            var detail = new StackPanel { Spacing = 1, Children = { Text(entry.What, 13, false), Text(entry.How, 12.5, false, Theme.Muted) } };
            Grid.SetColumn(detail, 1);
            line.Children.Add(detail);
            stack.Children.Add(line);
        }
        return stack;
    }

    public static bool IsFlagged(ExpectedResultRow row) => row.Status is ExpectationStatus.Bad or ExpectationStatus.Warning;

    private static (string Word, string Glyph, Color Accent) Look(ExpectationStatus status) => status switch
    {
        ExpectationStatus.Good => ("Normal", "\uE73E", Theme.Good),
        ExpectationStatus.Warning => ("Dikkat", "\uE7BA", Theme.Warn),
        ExpectationStatus.Bad => ("Sorun", "\uE711", Theme.Bad),
        _ => ("Ölçülmedi", "\uE738", Theme.Muted)
    };

    public static StackPanel Mark(ExpectationStatus status, string text, double size = 13)
    {
        var (_, glyph, accent) = Look(status);
        var word = Text(text, size, true, accent);
        word.VerticalAlignment = VerticalAlignment.Center;
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 7,
            Children = { new FontIcon { Glyph = glyph, FontSize = size - 1, Foreground = Theme.Brush(accent) }, word }
        };
    }

    /// <summary>Kaç kontrolün hangi durumda olduğunu gösteren çubuk ve açıklaması.</summary>
    private static UIElement BuildSummaryStrip(IReadOnlyList<ExpectedResultRow> rows)
    {
        var bar = new Grid { Height = 10, ColumnSpacing = 2, MaxWidth = 560 };
        var legend = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 22, HorizontalAlignment = HorizontalAlignment.Center };
        var spoken = new List<string>();
        // Bu bilgisayarda olmayan parça eksik ölçüm değildir; çubuğa katılmaz.
        foreach (var status in new[] { ExpectationStatus.Bad, ExpectationStatus.Warning, ExpectationStatus.Good, ExpectationStatus.Unknown })
        {
            int count = rows.Count(r => r.Status == status && !r.Absent);
            if (count == 0) continue;
            var (word, _, accent) = Look(status);
            var part = new Border { Background = Theme.Brush(status == ExpectationStatus.Unknown ? Theme.Raised : accent), CornerRadius = new CornerRadius(3) };
            Grid.SetColumn(part, bar.ColumnDefinitions.Count);
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(count, GridUnitType.Star) });
            bar.Children.Add(part);
            legend.Children.Add(Mark(status, $"{count} {word.ToLower(new CultureInfo("tr-TR"))}"));
            spoken.Add($"{count} {word}");
        }
        AutomationProperties.SetName(bar, string.Join(", ", spoken));
        return new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 4), Children = { bar, legend } };
    }

    /// <summary>
    /// Farklı birimleri tek eksende göstermek için her sonuç kendi normal sınırına oranlanır.
    /// Çizgi normal sınırdır; "en az" ölçümlerinde çizgiyi geçmek, "en fazla" ölçümlerinde altında kalmak iyidir.
    /// Sayısı olmayan sonuçlar aynı tabloda metinle durur, hiçbir sonuç gizlenmez.
    /// </summary>
    private static UIElement BuildChart(IReadOnlyList<ExpectedResultRow> rows)
    {
        var measured = rows.Where(HasBar).ToList();
        var stack = new StackPanel { Spacing = 10 };
        if (measured.Count > 0)
        {
            stack.Children.Add(Centered(Text("Normal sınıra göre", 14, true)));
            var notes = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) };
            notes.Children.Add(Text("•  Dikey çizgi normal sınırdır.", 12.5, false, Theme.Muted));
            if (measured.Any(r => !r.LowerIsBetter)) notes.Children.Add(Text("•  Hız, pil ve boş alanda çizgiyi geçmek iyidir.", 12.5, false, Theme.Muted));
            if (measured.Any(r => r.LowerIsBetter)) notes.Children.Add(Text("•  Sıcaklık, yavaşlama ve hatada çizginin solunda kalmak iyidir.", 12.5, false, Theme.Muted));
            stack.Children.Add(notes);
        }
        foreach (var row in measured) stack.Children.Add(Line(row, Bar(row)));

        var others = rows.Where(r => !HasBar(r)).OrderByDescending(r => r.Status).ThenBy(r => r.Absent).ToList();
        if (measured.Count > 0 && others.Count > 0)
            stack.Children.Add(new Border { Height = 1, Background = Theme.Brush(Theme.Line), Margin = new Thickness(0, 4, 0, 4) });
        foreach (var row in others)
            stack.Children.Add(Line(row, Text(Reason(row), 13, false, Theme.Muted)));
        return Theme.Card(stack);
    }

    /// <summary>Sonuç yoksa nedenini, varsa normal değeri yazar.</summary>
    private static string Reason(ExpectedResultRow row) =>
        row.Status != ExpectationStatus.Unknown ? row.Expected
        : row.Problem ?? (row.Absent ? row.Expected
            : row.Measured == ExpectedResultRule.NotMeasured ? TestGuide.HowToMeasure(row.TestCode)
            : row.Measured == "Ölçülemedi" ? "Yukarıdaki nedenle ölçülemedi" : row.Expected);

    private static bool HasBar(ExpectedResultRow row) => row is { Value: not null, Limit: > 0 };

    private static Grid Line(ExpectedResultRow row, FrameworkElement middle)
    {
        var line = new Grid { ColumnSpacing = 16, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        var word = Look(row.Status).Word;
        FrameworkElement value = HasBar(row) && !IsFlagged(row) ? Text(row.Measured, 13, true)
            : Mark(row.Status, row.Measured == ExpectedResultRule.NotMeasured ? "Test edilmedi" : row.Measured);
        var cells = new[] { Text(row.Label, 13, false), middle, value };
        for (int c = 0; c < cells.Length; c++)
        {
            cells[c].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cells[c], c);
            line.Children.Add(cells[c]);
        }
        ToolTipService.SetToolTip(line, $"{row.Label}: {row.Measured}\nNormal: {row.Expected}\n{word}");
        AutomationProperties.SetName(line, $"{row.Label}: {row.Measured}, normal {row.Expected}, {word}");
        return line;
    }

    private static Grid Bar(ExpectedResultRow row)
    {
        const double scale = 2; // eksen: normal sınırın 0–2 katı
        double part = Math.Clamp(row.Value!.Value / row.Limit!.Value / scale, .005, 1);
        var plot = new Grid { Height = 18 };
        plot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(part, GridUnitType.Star) });
        plot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - part, GridUnitType.Star) });
        var track = new Border { Background = Theme.Brush(Theme.Inner), Height = 10, CornerRadius = new CornerRadius(0, 4, 4, 0) };
        Grid.SetColumnSpan(track, 2);
        plot.Children.Add(track);
        plot.Children.Add(new Border { Background = Theme.Brush(Look(row.Status).Accent), Height = 10, CornerRadius = new CornerRadius(0, 4, 4, 0) });
        var limit = new Border { Width = 2, Background = Theme.Brush(Theme.Ink), HorizontalAlignment = HorizontalAlignment.Center };
        Grid.SetColumnSpan(limit, 2);
        plot.Children.Add(limit);
        return plot;
    }

    private static TextBlock Centered(TextBlock block)
    {
        block.HorizontalAlignment = HorizontalAlignment.Center;
        block.TextAlignment = TextAlignment.Center;
        return block;
    }

    public static TextBlock Heading(string text)
    {
        var block = Text(text, 16, true);
        AutomationProperties.SetHeadingLevel(block, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        return block;
    }

    internal static TextBlock Text(string text, double size, bool strong, Color? color = null) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = strong ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        Foreground = Theme.Brush(color ?? Theme.Ink),
        TextWrapping = TextWrapping.Wrap
    };
}
