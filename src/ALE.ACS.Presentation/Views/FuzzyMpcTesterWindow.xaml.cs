using System.Windows;
using System.Windows.Controls;
using ALE.ACS.Presentation.ViewModels;

namespace ALE.ACS.Presentation.Views;

public partial class FuzzyMpcTesterWindow : Window
{
    public FuzzyMpcTesterWindow()
    {
        InitializeComponent();
        // Cria a VM padrao. Se codigo externo (ex.: App.xaml.cs) atribuir
        // outro DataContext depois do construtor, os handlers abaixo usam
        // sempre a VM atual do DataContext - nunca uma instancia morta.
        DataContext = new FuzzyPlcViewModel();
    }

    /// <summary>
    /// Retorna a ViewModel ativa no DataContext. Se for null ou de outro tipo,
    /// cria uma nova e a atribui - garantindo que sempre exista uma VM valida
    /// ligada a UI, independentemente de quem inicializou a janela.
    /// </summary>
    private FuzzyPlcViewModel VM
    {
        get
        {
            if (DataContext is FuzzyPlcViewModel vm) return vm;
            vm = new FuzzyPlcViewModel();
            DataContext = vm;
            return vm;
        }
    }

    private void BtnAddVar_Click(object sender, RoutedEventArgs e) => VM.AddVariable();
    private void BtnNewVarDraft_Click(object sender, RoutedEventArgs e) => VM.NewVariableDraft();
    private void BtnRemoveVar_Click(object sender, RoutedEventArgs e) => VM.RemoveVariable(VM.SelectedVar);
    private void BtnSetMain_Click(object sender, RoutedEventArgs e) => VM.SetAsMain(VM.SelectedVar);
    private void BtnCalculate_Click(object sender, RoutedEventArgs e) => VM.Calculate();
    private void BtnLoadExample_Click(object sender, RoutedEventArgs e) => VM.LoadExample();
    private void BtnExportCsv_Click(object sender, RoutedEventArgs e) => VM.ExportAllCsv();
    private void BtnSaveProject_Click(object sender, RoutedEventArgs e) => VM.SaveProject();
    private void BtnLoadProject_Click(object sender, RoutedEventArgs e) => VM.LoadProject();

    private void Motor_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // ComboBox ainda nao atualizou o binding quando dispara; disparamos apos render.
        Dispatcher.BeginInvoke(new System.Action(() => VM.OnMotorChanged()));
    }
}
