using System.Windows;                                          // para StartupEventArgs
using ALE.ACS.Presentation.ViewModels;                         // para FuzzyPlcViewModel
using ALE.ACS.Application.DependencyInjection;
using ALE.ACS.Export.DependencyInjection;
using ALE.ACS.Infrastructure.DependencyInjection;
using ALE.ACS.Presentation.DependencyInjection;
using ALE.ACS.Presentation.Shell.Themes;
using ALE.ACS.Presentation.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ALE.ACS.Presentation;

public partial class App : System.Windows.Application
{
    private readonly IHost _host;

    public IServiceProvider Services => _host.Services;

    public App()
    {
        _host = Host.CreateDefaultBuilder()
            .ConfigureServices((context, services) =>
            {
                services.AddInfrastructure();
                services.AddApplication();
                services.AddExport();
                services.AddPresentation();
            })
            .Build();
    }

protected override void OnStartup(StartupEventArgs e)
{
    base.OnStartup(e);
    var window = new FuzzyMpcTesterWindow();
    window.DataContext = new FuzzyPlcViewModel();
    window.Show();
}

    protected override async void OnExit(System.Windows.ExitEventArgs e)
    {
        ThemeManager.Shutdown();
        await _host.StopAsync();
        _host.Dispose();
        base.OnExit(e);
    }
}