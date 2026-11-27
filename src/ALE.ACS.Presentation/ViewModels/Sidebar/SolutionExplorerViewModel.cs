using System.Collections.ObjectModel;
using ALE.ACS.Application.EventBus;
using ALE.ACS.Application.EventBus.Events;
using ALE.ACS.Application.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ALE.ACS.Presentation.ViewModels.Sidebar;

/// <summary>
/// ViewModel da árvore lateral (Solution Explorer) — redesign TIA Portal.
/// </summary>
/// <remarks>
/// NOTA DE NOMENCLATURA: este VM se chama SolutionExplorerViewModel
/// (e não ProjectExplorerViewModel) para **evitar colisão** com o
/// ProjectExplorerViewModel já existente em ALE.ACS.Presentation.ViewModels.Projects,
/// que está registrado no DI em PresentationServiceCollectionExtensions.cs.
///
/// O redesign TIA Portal introduz uma árvore hierárquica mais profunda
/// (Enterprise → Project → Controllers/Models/Tests → Variables) que
/// o VM antigo não suporta. Em vez de modificar o VM existente (com
/// risco de quebrar a UI atualmente funcional), criamos um VM novo
/// que coexiste — a Presentation pode escolher qual exibir via
/// configuração do MainWindow.xaml.
///
/// Hierarquia representada:
/// <code>
///   Enterprise (ativo)
///     ├── Project (ativo)
///     │     ├── Controllers/
///     │     │     ├── Fuzzy Controller 1
///     │     │     └── PID Controller 2
///     │     ├── Models/
///     │     │     └── Model 1
///     │     └── Tests/
///     │           ├── Test_001
///     │           │     ├── TT_101 (Variable)
///     │           │     └── TT_102
///     │           └── Test_002
///     └── Project (catalogado, inativo)
/// </code>
///
/// Assina os eventos do EventBus para que a árvore se atualize
/// automaticamente quando a camada de Application cria/remove
/// entidades (Enterprise, Project, Test, Variable, Controller, Model).
/// </remarks>
public partial class SolutionExplorerViewModel : ObservableObject, IDisposable
{
    private readonly IEnterpriseService _enterpriseService;
    private readonly IProjectService _projectService;
    private readonly ITestService _testService;
    private readonly IVariableService _variableService;
    private readonly IEventBus _eventBus;

    private bool _disposed;

    /// <summary>
    /// Raízes da árvore. Tipicamente 1 entrada (Enterprise ativa),
    /// mas pode ter mais se no futuro suportarmos multi-empresa.
    /// </summary>
    public ObservableCollection<TreeNodeViewModel> RootNodes { get; } = [];

    [ObservableProperty]
    private TreeNodeViewModel? selectedNode;

    public SolutionExplorerViewModel(
        IEnterpriseService enterpriseService,
        IProjectService projectService,
        ITestService testService,
        IVariableService variableService,
        IEventBus eventBus)
    {
        _enterpriseService = enterpriseService;
        _projectService = projectService;
        _testService = testService;
        _variableService = variableService;
        _eventBus = eventBus;

        SubscribeEvents();
        RebuildTree();
    }

    // ============ Assinatura de eventos ============

    private void SubscribeEvents()
    {
        _eventBus.Subscribe<EnterpriseCreatedEvent>(OnEnterpriseCreated);
        _eventBus.Subscribe<ProjectCatalogedEvent>(OnProjectCataloged);
        _eventBus.Subscribe<TestCreatedEvent>(OnTestCreated);
        _eventBus.Subscribe<TestRemovedEvent>(OnTestRemoved);
        _eventBus.Subscribe<VariableCreatedEvent>(OnVariableCreated);
        _eventBus.Subscribe<VariableRemovedEvent>(OnVariableRemoved);
    }

    private void UnsubscribeEvents()
    {
        _eventBus.Unsubscribe<EnterpriseCreatedEvent>(OnEnterpriseCreated);
        _eventBus.Unsubscribe<ProjectCatalogedEvent>(OnProjectCataloged);
        _eventBus.Unsubscribe<TestCreatedEvent>(OnTestCreated);
        _eventBus.Unsubscribe<TestRemovedEvent>(OnTestRemoved);
        _eventBus.Unsubscribe<VariableCreatedEvent>(OnVariableCreated);
        _eventBus.Unsubscribe<VariableRemovedEvent>(OnVariableRemoved);
    }

    // ============ Handlers de eventos ============

    private void OnEnterpriseCreated(EnterpriseCreatedEvent e)
    {
        // Limpa a árvore e adiciona a nova empresa como raiz.
        RootNodes.Clear();
        var node = new TreeNodeViewModel(e.EnterpriseName, "Enterprise", string.Empty)
        {
            IsExpanded = true
        };
        RootNodes.Add(node);
        SelectedNode = node;
    }

    private void OnProjectCataloged(ProjectCatalogedEvent e)
    {
        var enterpriseNode = RootNodes.FirstOrDefault();
        if (enterpriseNode is null)
        {
            return;
        }

        // Evita duplicar se o nó já existe.
        var existing = enterpriseNode.Children.FirstOrDefault(
            c => c.Name == e.ProjectName && c.ItemType == "Project");
        if (existing is not null)
        {
            return;
        }

        var projectNode = new TreeNodeViewModel(e.ProjectName, "Project", e.ProjectName)
        {
            IsExpanded = false
        };
        enterpriseNode.AddChild(projectNode);
    }

    private void OnTestCreated(TestCreatedEvent e)
    {
        var testsFolder = FindTestsFolder();
        if (testsFolder is null)
        {
            return;
        }

        var testNode = new TreeNodeViewModel(e.TestName, "Test", e.TestId.ToString())
        {
            IsExpanded = true
        };
        testsFolder.AddChild(testNode);
    }

    private void OnTestRemoved(TestRemovedEvent e)
    {
        var testsFolder = FindTestsFolder();
        if (testsFolder is null)
        {
            return;
        }

        var testNode = testsFolder.Children.FirstOrDefault(
            c => c.ItemType == "Test" && c.Tag == e.TestId.ToString());
        if (testNode is not null)
        {
            testsFolder.RemoveChild(testNode);
            _variableService.ClearForTest(e.TestId);
        }
    }

    private void OnVariableCreated(VariableCreatedEvent e)
    {
        var testsFolder = FindTestsFolder();
        if (testsFolder is null)
        {
            return;
        }

        var testNode = testsFolder.Children.FirstOrDefault(
            c => c.ItemType == "Test" && c.Tag == e.TestId.ToString());
        if (testNode is null)
        {
            return;
        }

        var varNode = new TreeNodeViewModel(e.VariableName, "Variable", e.VariableId.ToString());
        testNode.AddChild(varNode);
    }

    private void OnVariableRemoved(VariableRemovedEvent e)
    {
        var testsFolder = FindTestsFolder();
        if (testsFolder is null)
        {
            return;
        }

        var testNode = testsFolder.Children.FirstOrDefault(
            c => c.ItemType == "Test" && c.Tag == e.TestId.ToString());
        if (testNode is null)
        {
            return;
        }

        var varNode = testNode.Children.FirstOrDefault(
            c => c.ItemType == "Variable" && c.Tag == e.VariableId.ToString());
        if (varNode is not null)
        {
            testNode.RemoveChild(varNode);
        }
    }

    // ============ Helpers de busca ============

    private TreeNodeViewModel? FindTestsFolder()
    {
        var enterpriseNode = RootNodes.FirstOrDefault();
        if (enterpriseNode is null)
        {
            return null;
        }

        // Procura o projeto "ativo" (primeiro nó Project expandido).
        // Isto é uma heurística — se no futuro tivermos múltiplos
        // projetos ativos, precisamos de um campo ActiveProjectId.
        var projectNode = enterpriseNode.Children.FirstOrDefault(c => c.ItemType == "Project");
        if (projectNode is null)
        {
            return null;
        }

        // Garante que o projeto tem a pasta "Tests".
        var testsFolder = projectNode.Children.FirstOrDefault(
            c => c.ItemType == "Folder" && c.Name == "Tests");

        if (testsFolder is null)
        {
            testsFolder = new TreeNodeViewModel("Tests", "Folder");
            projectNode.AddChild(testsFolder);
        }

        return testsFolder;
    }

    // ============ Rebuild a partir do estado em memória ============

    /// <summary>
    /// Reconstrói a árvore a partir do estado atual dos services.
    /// Usado no construtor e quando o caller quer forçar refresh.
    /// </summary>
    public void RebuildTree()
    {
        RootNodes.Clear();

        var enterprise = _enterpriseService.Current;
        if (enterprise is null)
        {
            return;
        }

        var enterpriseNode = new TreeNodeViewModel(
            enterprise.Name, "Enterprise", enterprise.Id.ToString())
        {
            IsExpanded = true
        };

        // Projeto ativo (via ProjectService, se houver) recebe
        // subpastas Controllers/Models/Tests.
        var activeProject = _projectService.CurrentProject;
        if (activeProject is not null)
        {
            var projectNode = new TreeNodeViewModel(
                activeProject.Name, "Project", activeProject.Name)
            {
                IsExpanded = true
            };

            // Pastas filhas canônicas
            projectNode.AddChild(new TreeNodeViewModel("Controllers", "Folder"));
            projectNode.AddChild(new TreeNodeViewModel("Models", "Folder"));

            var testsFolder = new TreeNodeViewModel("Tests", "Folder");
            foreach (var test in _testService.Tests)
            {
                var testNode = new TreeNodeViewModel(test.Name, "Test", test.Id.ToString());
                foreach (var variable in _variableService.VariablesFor(test.Id))
                {
                    testNode.AddChild(new TreeNodeViewModel(
                        variable.Name, "Variable", variable.Id.ToString()));
                }
                testsFolder.AddChild(testNode);
            }
            projectNode.AddChild(testsFolder);

            enterpriseNode.AddChild(projectNode);
        }

        // Demais projetos catalogados na enterprise (não ativos)
        foreach (var entry in enterprise.Projects)
        {
            if (activeProject is not null
                && string.Equals(entry.Name, activeProject.Name,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue; // já adicionado acima
            }

            enterpriseNode.AddChild(new TreeNodeViewModel(
                entry.Name, "Project", entry.Name) { IsExpanded = false });
        }

        RootNodes.Add(enterpriseNode);
    }

    // ============ Commands de toolbar ============
    //
    // Estes comandos são STUBS nesta iteração: a lógica real de criação
    // (com dialogs de input) fica no MainWindowViewModel, que tem acesso
    // ao DialogService e ao estado de aplicação. A toolbar da árvore
    // delega para lá via uma referência (injetada no futuro) ou via
    // mensagens.
    //
    // Por ora, deixamos os comandos definidos para que o XAML compile,
    // mas eles apenas disparam um log.

    [RelayCommand]
    private void NewEnterprise()
    {
        // Implementado no MainWindowViewModel.NewEnterpriseCommand.
        // Toolbar button delega via messenger em iteração futura.
    }

    [RelayCommand]
    private void NewProject()
    {
        // Implementado no MainWindowViewModel.NewProjectCommand.
    }

    [RelayCommand]
    private void NewTest()
    {
        // Implementado no MainWindowViewModel.NewTestCommand.
    }

    [RelayCommand]
    private void NewVariable()
    {
        // Implementado no MainWindowViewModel.NewVariableCommand.
    }

    // ============ Dispose ============

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        UnsubscribeEvents();
        _disposed = true;
    }
}
