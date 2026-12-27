using Ekspertiz.AI;
using Ekspertiz.Domain.Rules;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Ekspertiz.Desktop.Windows;

/// <summary>
/// Asistanın konuştuğu iki yer: sonuçların yanındaki "Ne yapılmalı?" baloncuğu ve sağ alttaki sohbet.
/// Sunucu adresi yoksa cevaplar test sonuçlarından hazırlanır ve bu açıkça yazılır.
/// </summary>
internal static class AssistantPanel
{
    /// <summary>Adres, Directory.Build.props içindeki AssistantUrl değeridir.</summary>
    public static IAssistant Assistant { get; } = CloudAssistant.Create(BuildSetting.Read("AssistantUrl"));

    /// <summary>Oturumdaki bütün sonuçlar; bir sayfada olmayan konu sorulursa bunlara bakılır.</summary>
    public static Func<IReadOnlyList<ExpectedResultRow>> SessionRows { get; set; } = () => [];

    private static string Note => Assistant.IsConnected
        ? "Sorunuz ve test sonuçlarınız internetten yapay zekaya gönderilir. Yapay zeka yanılabilir; önemli kararlarda teknisyene danışın."
        : "Yapay zeka henüz bağlı değil. Cevaplar test sonuçlarınızdan hazırlanır, internete bir şey gönderilmez.";

    /// <param name="nextSteps">Varsa sorunlardan sonra sıralanan adımlar.</param>
    public static UIElement Build(IReadOnlyList<ExpectedResultRow> rows, IReadOnlyList<string>? nextSteps = null)
    {
        var flagged = rows.Where(ExpectedResultsPanel.IsFlagged).OrderByDescending(r => r.Status).ToList();
        var says = new StackPanel { Spacing = 12, Children = { ExpectedResultsPanel.Heading("Ne yapılmalı?"), ExpectedResultsPanel.Text(LocalAssistant.Introduce(rows), 14, false) } };
        foreach (var row in flagged)
        {
            var item = new StackPanel { Spacing = 2, Children = { ExpectedResultsPanel.Mark(row.Status, $"{row.Label}: {row.Measured}") } };
            if (!string.IsNullOrWhiteSpace(row.Problem)) item.Children.Add(ExpectedResultsPanel.Text(row.Problem, 13, false));
            if (!string.IsNullOrWhiteSpace(row.Advice)) item.Children.Add(ExpectedResultsPanel.Text("Ne yapmalı: " + row.Advice, 13, false));
            says.Children.Add(item);
        }
        if (nextSteps is { Count: > 0 })
        {
            var steps = new StackPanel { Spacing = 2, Children = { ExpectedResultsPanel.Text("Sıradaki adımlar", 13, true) } };
            foreach (var step in nextSteps) steps.Children.Add(ExpectedResultsPanel.Text("•  " + step, 13, false));
            says.Children.Add(steps);
        }

        var figure = AssistantFigure.Logo(100);
        figure.VerticalAlignment = VerticalAlignment.Top;
        figure.Margin = new Thickness(4, 6, 0, 0);
        var bubble = Bubble(says);
        // Yazışma dar tutulur; geniş ekranda sağ alttaki simgenin altına girmez.
        var talk = new Grid { ColumnDefinitions = { new ColumnDefinition { MaxWidth = 780 } }, Children = { Conversation(() => rows) } };
        var right = new StackPanel { Spacing = 12, Children = { bubble, talk } };
        Grid.SetColumn(right, 1);
        var panel = new Grid
        {
            ColumnSpacing = 6, Margin = new Thickness(0, 6, 0, 6),
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() },
            Children = { figure, right }
        };
        AutomationProperties.SetName(panel, "Ne yapılmalı, asistan");
        // Baloncuk, sayfa açıldıktan hemen sonra belirir; konuşmaya başlamış gibi durur.
        panel.Loaded += Greet;
        void Greet(object sender, RoutedEventArgs e) { panel.Loaded -= Greet; Theme.Appear(bubble, 10); }
        return panel;
    }

    /// <summary>Kuyruğu soldaki logoya bakan konuşma baloncuğu.</summary>
    private static Grid Bubble(UIElement content)
    {
        var body = Theme.Card(content);
        body.BorderBrush = Theme.Brush(Theme.Accent);
        body.CornerRadius = new CornerRadius(16);
        body.Margin = new Thickness(13, 0, 0, 0);
        var tail = new Canvas { Width = 15, Height = 26, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 34, 0, 0) };
        tail.Children.Add(AssistantFigure.Draw("M14.5,1 L1,12 L14.5,24 Z", global::Windows.UI.Color.FromArgb(0xD0, 255, 255, 255)));
        tail.Children.Add(AssistantFigure.Draw("M13.5,1 L1,12 L13.5,24", null, Theme.Accent, 1));
        return new Grid { Children = { body, tail } };
    }

    /// <summary>Hazır sorular, yazı kutusu ve verilen cevaplar.</summary>
    private static StackPanel Conversation(Func<IReadOnlyList<ExpectedResultRow>> pageRows, StackPanel? log = null, Action? added = null)
    {
        var messages = log ?? new StackPanel { Spacing = 10, Margin = new Thickness(13, 0, 0, 0) };
        AutomationProperties.SetLiveSetting(messages, AutomationLiveSetting.Polite);
        var input = new TextBox { PlaceholderText = "Sorunuzu yazın", MaxLength = 300, CornerRadius = Theme.ButtonRadius, Padding = new Thickness(16, 8, 12, 8) };
        AutomationProperties.SetName(input, "Asistana sorunuz");
        var send = Theme.Button("Sor", true);
        send.IsEnabled = false;
        bool waiting = false;
        var parts = new StackPanel { Spacing = 10 };
        input.TextChanged += (_, _) => send.IsEnabled = !waiting && !string.IsNullOrWhiteSpace(input.Text);

        async Task AskAsync(string question)
        {
            if (waiting || string.IsNullOrWhiteSpace(question)) return;
            waiting = true;
            send.IsEnabled = false;
            input.Text = "";
            messages.Children.Add(Said(question.Trim(), mine: true));
            var thinking = Said("Düşünüyorum…", mine: false);
            if (Assistant.IsConnected) messages.Children.Add(thinking);
            added?.Invoke();
            string answer;
            try { answer = await Assistant.AnswerAsync(question, Merge(pageRows(), SessionRows())); }
            catch (Exception) { answer = "Şu an cevap veremiyorum. Biraz sonra yeniden sorun."; }
            messages.Children.Remove(thinking);
            var reply = Said(answer, mine: false);
            messages.Children.Add(reply);
            Theme.Appear(reply, 8, 300);
            waiting = false;
            send.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
            if (added is not null) { added(); return; }
            // Yeni cevabın boyutu hesaplanmadan kaydırma çalışmaz; cevap ve yazı kutusu birlikte görünür.
            parts.UpdateLayout();
            parts.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 1, VerticalOffset = -24 });
        }

        send.Click += async (_, _) => await AskAsync(input.Text);
        input.KeyDown += async (_, e) =>
        {
            if (e.Key != global::Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            await AskAsync(input.Text);
        };

        var compose = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } }, Children = { input, send } };
        input.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(send, 1);
        if (log is null)
        {
            parts.Children.Add(messages);
            var ready = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var question in LocalAssistant.Suggest(pageRows()))
                ready.Children.Add(Theme.Button(question, false, async (_, _) => await AskAsync(question)));
            var ask = new StackPanel { Spacing = 10, Margin = new Thickness(13, 0, 0, 0), Children = { ready, compose, ExpectedResultsPanel.Text(Note, 12, false, Theme.Muted) } };
            parts.Children.Add(ask);
        }
        else
        {
            parts.Children.Add(ExpectedResultsPanel.Text(Note, 12, false, Theme.Muted));
            parts.Children.Add(compose);
        }
        return parts;
    }

    /// <summary>Önce sayfadaki satırlar, sonra bu sayfada ölçülmemiş testlerin oturumdaki satırları.</summary>
    private static List<ExpectedResultRow> Merge(IReadOnlyList<ExpectedResultRow> page, IReadOnlyList<ExpectedResultRow> session)
    {
        var known = page.Where(r => r.Status != ExpectationStatus.Unknown).Select(r => r.TestCode).ToHashSet();
        var rest = session.Where(r => !known.Contains(r.TestCode)).ToList();
        var covered = rest.Select(r => r.TestCode).ToHashSet();
        return [.. page.Where(r => known.Contains(r.TestCode) || !covered.Contains(r.TestCode)), .. rest];
    }

    private static FrameworkElement Said(string text, bool mine)
    {
        var block = ExpectedResultsPanel.Text(text, 13, false);
        block.IsTextSelectionEnabled = true;
        return new Border
        {
            Child = block, Padding = new Thickness(14, 10, 14, 10), MaxWidth = 640,
            Background = Theme.Brush(mine ? Theme.Raised : Theme.Surface),
            BorderBrush = Theme.Brush(mine ? Theme.Raised : Theme.Accent), BorderThickness = new Thickness(1),
            CornerRadius = mine ? new CornerRadius(14, 14, 4, 14) : new CornerRadius(14, 14, 14, 4),
            HorizontalAlignment = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left
        };
    }

    /// <summary>Pencere içeriğinin sağ altına sohbet simgesini koyar.</summary>
    public static Grid WithChat(UIElement content, out Button button)
    {
        var log = new StackPanel { Spacing = 10, Padding = new Thickness(0, 0, 12, 0) };
        var scroll = new ScrollViewer { Content = log };
        var title = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12,
            Children = { AssistantFigure.Logo(40), ExpectedResultsPanel.Heading("pCheck-up asistanı") }
        };
        ((FrameworkElement)title.Children[1]).VerticalAlignment = VerticalAlignment.Center;
        var talk = Conversation(() => [], log, () => { scroll.UpdateLayout(); scroll.ChangeView(null, scroll.ScrollableHeight, null); });
        var chat = new Grid
        {
            Width = 380, Height = 460, RowSpacing = 14, Children = { title, scroll, talk },
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition(), new RowDefinition { Height = GridLength.Auto } }
        };
        Grid.SetRow(scroll, 1);
        Grid.SetRow(talk, 2);
        var flyout = new Flyout { Content = chat, Placement = FlyoutPlacementMode.TopEdgeAlignedRight };
        // Sohbet kartı sayfanın üstünde durur; yazılar karışmasın diye arkası bulanıklaşır.
        var look = new Style(typeof(FlyoutPresenter));
        look.Setters.Add(new Setter(Control.BackgroundProperty, new Microsoft.UI.Xaml.Media.AcrylicBrush { TintColor = Theme.Surface, TintOpacity = .55, TintLuminosityOpacity = .8, FallbackColor = Theme.Surface }));
        look.Setters.Add(new Setter(Control.BorderBrushProperty, Theme.GlassEdge(Theme.Accent)));
        look.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(20)));
        look.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(18)));
        look.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 460d));
        look.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 560d));
        flyout.FlyoutPresenterStyle = look;
        // Sohbet açılınca tıklamadan yazılabilsin.
        flyout.Opened += (_, _) => (((Grid)talk.Children[^1]).Children[0] as TextBox)?.Focus(FocusState.Programmatic);
        flyout.Opening += (_, _) =>
        {
            if (log.Children.Count == 0) log.Children.Add(Said(LocalAssistant.Introduce(SessionRows()) + "\nMerak ettiğiniz sonucu sorabilirsiniz.", mine: false));
        };

        button = new Button
        {
            Width = 60, Height = 60, Padding = new Thickness(0), CornerRadius = new CornerRadius(30), BorderThickness = new Thickness(1),
            Background = Theme.Brush(Theme.Surface), BorderBrush = Theme.Brush(Theme.Accent),
            Content = AssistantFigure.Logo(36),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 14, 12),
            // Boşluk ve Enter testlerde kullanılır; simge odağı almamalı. AllowFocusOnInteraction kapatılmaz: sohbetteki yazı kutusunu da kilitler.
            IsTabStop = false, Flyout = flyout
        };
        AutomationProperties.SetName(button, "Sohbet");
        ToolTipService.SetToolTip(button, "Asistana sor");
        return new Grid { Children = { content, button } };
    }
}
