using Ekspertiz.Application.Services;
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
/// Faz E — Bulgulardan Açıklanabilir Bir Karara Penceresi (E01 - E04).
/// - İlk görünümde Kritik Riskler (en üstte!), 100 üzerinden Genel Puan ile Kapsam Yüzdesi yan yana ve Öncelikli 3 İşlem yer alır.
/// - Her donanım grubunun (12 grup) puana etkisini ve ilişkili olaylar zaman çizgisini (olasılık etiketleriyle) gösterir.
/// - Sürümlü Genel Raporu hem PDF hem de kişisel alanları ayıklanmış Paylaşım Veri Dosyası (.json) olarak kaydeder.
/// </summary>
public sealed class OverallDecisionPage : TestPage
{
    private readonly InspectionCoordinator _coordinator;
    private readonly Action _onSessionUpdated;
    private readonly ContentControl _viewHost;
    private readonly ScrollViewer _scroll;
    private CancellationTokenSource? _viewRequest;

    private CancellationToken BeginView(string message)
    {
        CancelView();
        _viewRequest = new CancellationTokenSource();
        _scroll.ChangeView(null, 0, null, true);
        _viewHost.Content = CreateSubText(message);
        return _viewRequest.Token;
    }

    private void CancelView()
    {
        _viewRequest?.Cancel();
        _viewRequest?.Dispose();
        _viewRequest = null;
    }

    public OverallDecisionPage(InspectionCoordinator coordinator, Action onSessionUpdated)
    {
        _coordinator = coordinator;
        _onSessionUpdated = onSessionUpdated;

        Title = "pCheck-up  /  Sonuçlar";

        var root = new Grid
        {
            RequestedTheme = ElementTheme.Light,
            Background = Theme.Brush(Theme.Background),
            Padding = new Thickness(16, 16, 16, 0),
            RowSpacing = 12
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = Theme.Header("Sonuçlar", "Bu oturumda yapılan bütün testlerin birleşik sonucu.");

        _viewHost = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };

        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = _viewHost };
        Closed += () => CancelView();
        Grid.SetRow(_scroll, 1);
        root.Children.Add(header);
        root.Children.Add(_scroll);

        Content = root;

        ShowDecisionAndReportView();
    }

    public async void ShowDecisionAndReportView()
    {
        var token = BeginView("Puan ve ölçümler hazırlanıyor…");
        try
        {
            var (draft, preview, measurements) = await _coordinator.LoadDecisionViewAsync(token);
            if (!token.IsCancellationRequested) RenderReport(draft, preview, measurements);
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                _viewHost.Content = CreateSubText($"Genel sonuç açılamadı. {ex.Message}");
        }
    }

    private void RenderReport(OverallGeneralReportRecord draft, string previewText,
        IReadOnlyDictionary<string, string> measurements)
    {
        var scoreDisplay = draft.OverallScoreOutOf100.HasValue
            ? $"{draft.OverallScoreOutOf100.Value} / 100"
            : "Ölçüm Yok";

        var critical = draft.CriticalFindingsTopList;
        var summaryHeader = new StackPanel { Spacing = 8 };
        summaryHeader.Children.Add(ExpectedResultsPanel.Text(draft.DecisionHeadlineLabel, 17, true,
            draft.HasSafetyStopInSession || draft.HasCriticalAlert ? Theme.Bad : Theme.Ink));
        var metricsRow = new Grid { ColumnSpacing = 18, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() } };
        var coverage = BuildBigMetricBox("Test kapsamı", $"%{draft.OverallCoveragePercent}");
        Grid.SetColumn(coverage, 1);
        metricsRow.Children.Add(BuildBigMetricBox("Genel puan", scoreDisplay));
        metricsRow.Children.Add(coverage);
        summaryHeader.Children.Add(metricsRow);
        summaryHeader.Children.Add(new ProgressBar { Maximum = 100, Value = draft.OverallCoveragePercent });

        // Tabloda satırı olmayan kritik bulgular (ör. fiziksel tehlike) adımların başında kalır.
        var rows = _coordinator.BuildSessionExpectations();
        bool explained = rows.Any(r => r.Status == Ekspertiz.Domain.Rules.ExpectationStatus.Bad);
        var steps = (explained ? [] : critical).Concat(draft.TopThreePriorityActions.Except(critical)).ToList();

        var groupsStack = new StackPanel { Spacing = 8 };
        groupsStack.Children.Add(CreateSectionHeader("Puanın dayandığı ölçümler"));
        groupsStack.Children.Add(CreateSubText("Kontrol sonuçlarını ve eksik adımları görmek için bir grubu açın."));
        var missing = draft.MissingControls.ToLookup(m => m.GroupNameTurkish);
        foreach (var group in draft.GroupBreakdowns)
        {
            var status = !group.IsApplicableToMachine ? "Uygulanamaz"
                : group.EvaluatedWeight == 0 ? "Ölçüm yok"
                : $"{group.EarnedWeight:0.##} / {group.EvaluatedWeight:0.##} puan  •  Kapsam %{100 * group.EvaluatedWeight / group.ApplicableWeight:0.#}";
            var gaps = missing[group.GroupNameTurkish].ToList();
            var title = $"{group.GroupNameTurkish}   ·   {status}" +
                (gaps.Count == 0 ? "" : $"   ·   {gaps.Count} eksik kontrol");
            groupsStack.Children.Add(Details(title, () =>
            {
                var panel = new StackPanel { Spacing = 9 };
                panel.Children.Add(CreateSubText(group.ImpactExplanationTurkish));
                foreach (var id in group.ReferencedAttemptIds)
                    if (measurements.TryGetValue(id, out var measurement))
                        panel.Children.Add(CreateSubText(measurement));
                foreach (var gap in gaps)
                {
                    panel.Children.Add(CreateSectionHeader($"{gap.ControlCode} • {gap.ReasonTurkish}"));
                    panel.Children.Add(CreateSubText(gap.HowToCompleteStepTurkish));
                }
                return panel;
            }));
        }

        byte[]? saved = null;
        var mainStack = new StackPanel { Spacing = 14, Padding = new Thickness(0, 0, 0, 84) };
        mainStack.Children.Add(WrapCard(summaryHeader));
        // Tablo uzun olduğu için ne yapılacağı burada tablodan önce gelir.
        mainStack.Children.Add(AssistantPanel.Build(rows, steps));
        mainStack.Children.Add(ExpectedResultsPanel.BuildResults(rows));
        mainStack.Children.Add(WrapCard(groupsStack));
        mainStack.Children.Add(Details($"Zaman çizgisi ({draft.TimelineEvents.Count})",
            () => Timeline(draft.TimelineEvents)));
        mainStack.Children.Add(ReportPanel.Build(previewText, $"Genel sonuç raporu {DateTime.Now:yyyy-MM-dd}", async path =>
        {
            // Kayıt sürüm numarasını artırır; sayfa açıkken ikinci kez kaydedilirse aynı rapor yeniden yazılır.
            if (saved is null)
            {
                await _coordinator.PublishVersionedGeneralReportAndRedactedDataAsync(path,
                    expectedSessionId: draft.SessionId, expectedVersion: draft.VersionNumber, preview: draft);
                saved = await File.ReadAllBytesAsync(path);
                _onSessionUpdated();
            }
            else await File.WriteAllBytesAsync(path, saved);
        }));

        mainStack.Children.Add(new ContentControl
        {
            IsTabStop = false, Margin = new Thickness(4, 8, 4, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = ExpectedResultsPanel.BuildGuide("Sonuçlar hangi testlere dayanır?", rows.Select(r => r.TestCode))
        });
        _viewHost.Content = mainStack;
    }

    private static Expander Details(string title, Func<UIElement> build)
    {
        var section = new Expander
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Header = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap }
        };
        section.Expanding += (_, _) => section.Content ??= build();
        return section;
    }

    private static UIElement Timeline(IReadOnlyList<CorrelatedTimelineEvent> events)
    {
        if (events.Count == 0) return CreateSubText("Henüz kayıtlı bir olay yok.");
        var list = new StackPanel { Spacing = 8 };
        int index = 0;
        var more = new Button();
        void Append()
        {
            var end = Math.Min(events.Count, index + 20);
            for (; index < end; index++)
            {
                var item = events[index];
                var tag = item.IsProbableCause ? "  •  Olası neden" : "";
                list.Children.Add(CreateSubText(
                    $"{item.TimestampUtc.ToLocalTime():dd.MM.yyyy HH:mm:ss}  •  {item.EventTitleTurkish}{tag}\n{item.ExplanationTurkish}"));
            }
            more.Content = $"Sonraki olayları göster ({events.Count - index} kaldı)";
            more.Visibility = index == events.Count ? Visibility.Collapsed : Visibility.Visible;
        }
        more.Click += (_, _) => Append();
        Append();
        return new StackPanel { Spacing = 12, Children = { list, more } };
    }

    private static StackPanel BuildBigMetricBox(string label, string val) => new()
    {
        Spacing = 2,
        Children =
        {
            new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = Theme.Brush(Theme.Muted)
            },
            new TextBlock
            {
                Text = val,
                FontSize = 22,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Theme.Brush(Theme.Ink)
            }
        }
    };

    private static Border WrapCard(UIElement child) => Theme.Card(child);

    private static TextBlock CreateSectionHeader(string text) => ExpectedResultsPanel.Text(text, 16, true);

    private static TextBlock CreateSubText(string text) => ExpectedResultsPanel.Text(text, 13, false, Theme.Muted);

}
