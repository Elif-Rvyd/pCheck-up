using Ekspertiz.Application.Interfaces;
using Ekspertiz.Application.Services;
using Ekspertiz.Diagnostics.Deep;
using Ekspertiz.Diagnostics.Display;
using Ekspertiz.Hardware.Windows;
using Ekspertiz.Infrastructure.Persistence;
using Ekspertiz.Reporting.Pdf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace Ekspertiz.Desktop;

public partial class App : Microsoft.UI.Xaml.Application
{
    public IServiceProvider Services { get; }
    private Window? _mainWindow;

    public App()
    {
        InitializeComponent();
        Services = ConfigureServices();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var coordinator = Services.GetRequiredService<InspectionCoordinator>();
        coordinator.RegisterDeepDiagnosticsExecutor(Services.GetRequiredService<IDeepDiagnosticsExecutor>());
        _mainWindow = new MainWindow(coordinator);
        _mainWindow.Activate();
    }

    private static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        services.AddSingleton<ISessionRepository>(_ => new JsonFileSessionRepository());
        services.AddSingleton<IHardwareInventoryProbe, WindowsHardwareInventoryProbe>();
        services.AddSingleton<IDisplayColorTestEngine, DisplayColorTestEngine>();
        services.AddSingleton<IDeepDiagnosticsExecutor, DeepDiagnosticsEngine>();
        services.AddSingleton<IComponentReportGenerator, QuestPdfComponentReportGenerator>();
        services.AddSingleton<InspectionCoordinator>();

        return services.BuildServiceProvider();
    }
}
