using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Ekspertiz.Desktop.Windows;

/// <summary>Yan menünün sağında açılan sayfa. Ayrı pencere açmaz; menü hep görünür kalır.</summary>
public abstract class TestPage : ContentControl
{
    protected TestPage()
    {
        IsTabStop = false;
        HorizontalAlignment = HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    public string Title { get; protected init; } = "pCheck-up";

    /// <summary>Test sürüyorsa çıkmadan önce sorulacak uyarı; sürmüyorsa null.</summary>
    public virtual string? LeaveWarning => null;

    public virtual bool ShowsChat => true;

    /// <summary>Kullanıcı çıkmayı onaylayınca, sayfa kapanmadan önce çalışır.</summary>
    public virtual Task PrepareToLeaveAsync() => Task.CompletedTask;

    /// <summary>Sayfa menüden veya kendi düğmesiyle kapanınca bir kez çalışır; test ve sesler burada durdurulur.</summary>
    public event Action? Closed;

    protected void Close() => MainWindow.Shell.ClosePage(this);

    internal void NotifyClosed() => Closed?.Invoke();
}
