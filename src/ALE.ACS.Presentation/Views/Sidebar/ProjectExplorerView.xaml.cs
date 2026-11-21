using System.Windows.Controls;

namespace ALE.ACS.Presentation.Views.Sidebar;

/// <summary>
/// Code-behind do painel lateral de árvore de projeto.
/// </summary>
/// <remarks>
/// Toda a lógica está em <c>ProjectExplorerViewModel</c>.
/// Este code-behand existe apenas porque o WPF exige um par
/// .xaml + .xaml.cs para UserControls.
/// </remarks>
public partial class ProjectExplorerView : UserControl
{
    public ProjectExplorerView()
    {
        InitializeComponent();
    }
}
