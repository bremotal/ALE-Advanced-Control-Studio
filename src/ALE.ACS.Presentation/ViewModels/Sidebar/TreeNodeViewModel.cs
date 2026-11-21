using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ALE.ACS.Presentation.ViewModels.Sidebar;

/// <summary>
/// ViewModel de um nó da árvore do Project Explorer.
/// </summary>
/// <remarks>
/// Suporta hierarquia arbitrária (filhos recursivos) e mapeia
/// tipos de itens (Enterprise/Project/Test/Variable/Controller/Model)
/// para ícone + cor, definidos via propriedades observáveis para
/// que o XAML faça binding direto (sem DataTriggers verbosos).
///
/// O campo <see cref="Tag"/> carrega o Id (Guid) do aggregate/entity
/// correspondente, para que comandos de "remover" ou "editar"
/// possam resolver o objeto na camada de Application.
/// </remarks>
public partial class TreeNodeViewModel : ObservableObject
{
    [ObservableProperty]
    private string name = string.Empty;

    [ObservableProperty]
    private string icon = "📄";

    [ObservableProperty]
    private SolidColorBrush iconBrush = Brushes.White;

    [ObservableProperty]
    private bool isExpanded;

    [ObservableProperty]
    private bool isSelected;

    /// <summary>
    /// Tipo do item (string curta: "Enterprise", "Project", "Test",
    /// "Variable", "Controller", "Model", "Folder"). O XAML pode usar
    /// isso para escolher comportamento de double-click.
    /// </summary>
    [ObservableProperty]
    private string itemType = "Folder";

    /// <summary>
    /// Id do objeto de domínio associado (Enterprise.Id, Project.Id,
    /// Test.Id, Variable.Id, etc.). Vazio para pastas virtuais.
    /// </summary>
    [ObservableProperty]
    private string tag = string.Empty;

    /// <summary>
    /// Caminho completo hierárquico (ex.: "Enterprise1/ProjectA/Test1/TT_101").
    /// Útil para tooltips e para debugging.
    /// </summary>
    [ObservableProperty]
    private string fullPath = string.Empty;

    /// <summary>
    /// Filhos do nó (lista observável para que adicionar/remover
    /// reflita imediatamente na árvore).
    /// </summary>
    public ObservableCollection<TreeNodeViewModel> Children { get; } = [];

    /// <summary>
    /// Pai deste nó (null para raízes). Mantido para permitir
    /// "remover este nó" sem varrer a árvore.
    /// </summary>
    public TreeNodeViewModel? Parent { get; private set; }

    /// <summary>
    /// Cria um novo nó folha/pasta.
    /// </summary>
    public TreeNodeViewModel(string name, string itemType = "Folder", string tag = "")
    {
        Name = name;
        ItemType = itemType;
        Tag = tag;
        ApplyIcon();
    }

    /// <summary>
    /// Adiciona um filho e marca o pai como expandido.
    /// </summary>
    public TreeNodeViewModel AddChild(TreeNodeViewModel child)
    {
        child.Parent = this;
        child.FullPath = string.IsNullOrEmpty(FullPath)
            ? child.Name
            : $"{FullPath}/{child.Name}";

        Children.Add(child);
        IsExpanded = true;
        return child;
    }

    /// <summary>
    /// Remove um filho da árvore.
    /// </summary>
    public bool RemoveChild(TreeNodeViewModel child)
    {
        return Children.Remove(child);
    }

    /// <summary>
    /// Remove todos os filhos.
    /// </summary>
    public void ClearChildren()
    {
        Children.Clear();
    }

    /// <summary>
    /// Reaplica ícone+cor baseado em <see cref="ItemType"/>.
    /// Centraliza o mapeamento visual em um único lugar.
    /// </summary>
    private void ApplyIcon()
    {
        // Ícones usam caracteres Unicode simples — sem dependência
        // de fontes externas como Segoe MDL2 Assets (que pode não
        // estar disponível em Windows não-10+).
        (Icon, IconBrush) = ItemType switch
        {
            "Enterprise" => ("🏢", Brushes.Orange),
            "Project" => ("📁", Brushes.CornflowerBlue),
            "Test" => ("🧪", Brushes.MediumSeaGreen),
            "Variable" => ("🔢", Brushes.MediumPurple),
            "Controller" => ("⚙", Brushes.LightSkyBlue),
            "Model" => ("📊", Brushes.Khaki),
            "Folder" => ("📁", Brushes.Gainsboro),
            _ => ("📄", Brushes.Gainsboro)
        };
    }
}
