using System.Windows;
using System.Windows.Controls;
using ALE.ACS.Engine.TechnologyObjects;
using ALE.ACS.Presentation.ViewModels;

namespace ALE.ACS.Presentation.Views;

/// <summary>
/// Code-behind da janela Fase 1 (Technology Objects).
/// Os botoes delegam para o ViewModel; a TreeView sincroniza o SelectedTo.
/// </summary>
public partial class FuzzyMpcTesterWindowV2 : Window
{
    private FuzzyPlcViewModelV2 Vm => (FuzzyPlcViewModelV2)DataContext;

    public FuzzyMpcTesterWindowV2()
    {
        InitializeComponent();
    }

    private void LoadDic_Click(object sender, RoutedEventArgs e) => Vm.LoadDicExample();
    private void Load_Click(object sender, RoutedEventArgs e) => Vm.LoadProject();
    private void Save_Click(object sender, RoutedEventArgs e) => Vm.SaveProject();
    private void Calc_Click(object sender, RoutedEventArgs e) => Vm.Calculate();

    private void NewTo_Click(object sender, RoutedEventArgs e) => Vm.NewToDraft();
    private void AddTo_Click(object sender, RoutedEventArgs e) => Vm.AddToToList();
    private void RemoveTo_Click(object sender, RoutedEventArgs e) => Vm.RemoveSelectedTo();

    /// <summary>Sincroniza o TO selecionado na TreeView com o ViewModel.</summary>
    private void TreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is TechnologyObject to)
            Vm.SelectedTo = to;
    }

    // ================================================================
    //  Fase 3: Watch Table + Diagnosticos
    // ================================================================

    /// <summary>Atualiza a Watch Table a partir das tags atuais dos TOs.</summary>
    private void RefreshWatch_Click(object sender, RoutedEventArgs e) => Vm.RefreshWatchTable();

    /// <summary>Aplica os valores editados na Watch Table e recalcula.</summary>
    private void ForceValues_Click(object sender, RoutedEventArgs e) => Vm.ApplyForcedValuesAndCalculate();
}
