using ALE.ACS.Application.Interfaces;
using ALE.ACS.Application.Projects;
using ALE.ACS.Presentation.Services.Dialogs;
using ALE.ACS.Presentation.Services.Documents;
using ALE.ACS.Presentation.Services.Explorer;
using ALE.ACS.Presentation.Services.Session;
using ALE.ACS.Presentation.Shell.Dialogs.Projects;
using ALE.ACS.Presentation.ViewModels;
using ALE.ACS.Presentation.ViewModels.Sidebar;
using ALE.ACS.Presentation.ViewModels.Projects;
using ALE.ACS.Presentation.Views;
using Microsoft.Extensions.DependencyInjection;

namespace ALE.ACS.Presentation.DependencyInjection;

/// <summary>
/// Registra os serviços da camada de apresentação.
/// </summary>
public static class PresentationServiceCollectionExtensions
{
    public static IServiceCollection AddPresentation(this IServiceCollection services)
    {
        // Serviços da Presentation
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IProjectSession, ProjectSession>();
        services.AddSingleton<DocumentService>();
        services.AddSingleton<IDocumentService>(provider => provider.GetRequiredService<DocumentService>());
        services.AddSingleton<IDocumentManager>(provider => provider.GetRequiredService<DocumentService>());
        services.AddSingleton<IProjectExplorerService, ProjectExplorerService>();
        services.AddSingleton<ALE.ACS.Presentation.Services.Projects.IProjectService, ALE.ACS.Presentation.Services.Projects.ProjectService>();

        // Serviços da Application
        services.AddSingleton<ALE.ACS.Application.Interfaces.IProjectService, ALE.ACS.Application.Projects.ProjectService>();

        // ViewModels
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<ProjectExplorerViewModel>();
        services.AddSingleton<WorkspaceViewModel>();
        services.AddTransient<NewProjectViewModel>();

        // Views
        services.AddSingleton<MainWindow>();
        services.AddTransient<NewProjectDialog>();

        // ===== UI-007 - Redesign TIA Portal =====
        services.AddSingleton<SolutionExplorerViewModel>();
        // ===== Fim do patch UI-007 =====

        return services;
    }
}