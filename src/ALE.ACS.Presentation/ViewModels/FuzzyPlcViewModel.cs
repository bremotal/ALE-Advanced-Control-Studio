using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using ALE.ACS.Engine.Combination;
using ALE.ACS.Presentation.Services;
using ALE.ACS.Presentation.Services.Models;
using Microsoft.Win32;

namespace ALE.ACS.Presentation.ViewModels;

public class FuzzyPlcViewModel : INotifyPropertyChanged
{
    private FuzzyProject _project = new();
    private CalcResult? _result;
    private string _status = "Pronto. Carregue o exemplo ou adicione variaveis.";
    private FuzzyVariable? _selectedVar;
    private Linearizer? _selectedLin;
    private string _lastMessage = "";

    public FuzzyProject Project { get => _project; set { _project = value; OnP(); OnP(nameof(HasVars)); OnP(nameof(MotorName)); } }
    public CalcResult? Result { get => _result; set { _result = value; OnP(); OnP(nameof(HasResult)); LoadResultData(); } }
    public string Status { get => _status; set { _status = value; OnP(); } }
    public FuzzyVariable? SelectedVar { get => _selectedVar; set { _selectedVar = value; OnP(); OnP(nameof(HasSel)); } }
    public string LastMessage { get => _lastMessage; set { _lastMessage = value; OnP(); } }

    public bool HasVars => Project.Variables.Count > 0;
    public bool HasResult => _result != null;
    public bool HasSel => _selectedVar != null;
    public bool IsCombination => Project.SelectedMotor is TesterMotor.FuzzyMpc or TesterMotor.PidFuzzy;
    public bool IsMpcFamily => Project.SelectedMotor is TesterMotor.MpcPuro or TesterMotor.FuzzyMpc;
    public bool IsPidFamily => Project.SelectedMotor is TesterMotor.PidPuro or TesterMotor.PidFuzzy;
    public bool IsFuzzyPuro => Project.SelectedMotor is TesterMotor.FuzzyPuro;
    public string MotorName => Project.SelectedMotor.ToString();

    public ObservableCollection<Linearizer> Linearizers { get; } = new();
    public ObservableCollection<LinearizerRow> LinRows { get; } = new();
    public ObservableCollection<MpcPoint> MainCurve { get; } = new();
    public ObservableCollection<string> Messages { get; } = new();

    public TesterMotor[] Motors => new[]
    {
        TesterMotor.MpcPuro, TesterMotor.FuzzyPuro, TesterMotor.PidPuro,
        TesterMotor.FuzzyMpc, TesterMotor.PidFuzzy
    };

    public CombinationStrategy[] Strategies => new[]
    {
        CombinationStrategy.Adaptive, CombinationStrategy.Supervisory,
        CombinationStrategy.Hybridized, CombinationStrategy.FeedForward,
        CombinationStrategy.GainScheduling, CombinationStrategy.Selector
    };

    /// <summary>Acoes de controlador disponiveis no ComboBox.</summary>
    public ControlAction[] Actions => new[] { ControlAction.Direta, ControlAction.Reversa };

    public Linearizer? SelectedLin
    {
        get => _selectedLin;
        set
        {
            _selectedLin = value; OnP();
            LinRows.Clear();
            if (value != null)
                for (int i = 0; i < value.Count; i++)
                    LinRows.Add(new LinearizerRow { Pt = i + 1, Input = value.InputPts[i], Output = value.OutputPts[i] });
        }
    }

    public void OnMotorChanged()
    {
        OnP(nameof(IsCombination)); OnP(nameof(IsMpcFamily));
        OnP(nameof(IsPidFamily)); OnP(nameof(IsFuzzyPuro)); OnP(nameof(MotorName));
    }

    public void AddVariable()
    {
        int n = Project.Variables.Count + 1;
        var v = new FuzzyVariable
        {
            Name = "Var" + n, Unit = "%", Min = 0, Max = 100, Ideal = 50,
            Weight = 1.0, IsMain = Project.Variables.Count == 0
        };
        Project.Variables.Add(v); SelectedVar = v;
        OnP(nameof(HasVars)); Status = "Variavel '" + v.Name + "' adicionada.";
    }

    public void RemoveVariable(FuzzyVariable? v)
    {
        if (v == null) return;
        if (MessageBox.Show("Remover '" + v.Name + "'?", "Confirmar",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        Project.Variables.Remove(v);
        if (SelectedVar == v) SelectedVar = null;
        OnP(nameof(HasVars)); Status = "Variavel removida.";
    }

    public void SetAsMain(FuzzyVariable? v)
    {
        if (v == null) return;
        foreach (var x in Project.Variables) x.IsMain = false;
        v.IsMain = true;
        Status = "'" + v.Name + "' definida como variavel PRINCIPAL.";
    }

    public void Calculate()
    {
        if (!Project.Variables.Any())
        {
            MessageBox.Show("Configure ao menos uma variavel!", "Aviso",
                MessageBoxButton.OK, MessageBoxImage.Warning); return;
        }
        if (Project.MainVariable is null)
        {
            MessageBox.Show("Marque uma variavel como PRINCIPAL!", "Aviso",
                MessageBoxButton.OK, MessageBoxImage.Warning); return;
        }
        var res = LinearizerEngine.Calculate(Project);
        Result = res;
        Status = "Calculado! " + res.MainCurve.Count + " pts | " + res.Linearizers.Count + " tabela(s) | " + res.Status;
    }

    public void LoadExample()
    {
        Project = FuzzyProject.CreatePhExample();
        Result = null; Linearizers.Clear(); MainCurve.Clear(); Messages.Clear(); SelectedVar = null;
        OnMotorChanged();
        Status = "Exemplo pH carregado (3 variaveis).";
    }

    public void ExportAllCsv()
    {
        if (_result == null) { Calculate(); }
        if (_result == null) return;
        var dlg = new SaveFileDialog
        {
            Filter = "CSV|*.csv", FileName = "curva_motor.csv",
            Title = "Salvar curva principal (linearizadores vao para subpasta csv/)"
        };
        if (dlg.ShowDialog() != true) return;
        string dir = Path.GetDirectoryName(dlg.FileName) ?? Environment.CurrentDirectory;
        LinearizerEngine.ExportMpcCsv(_result, dlg.FileName);
        string csvDir = Path.Combine(dir, "csv");
        LinearizerEngine.ExportLinearizersCsv(_result, csvDir);
        Status = "Exportado: " + dlg.FileName + " + " + csvDir;
        MessageBox.Show("CSVs exportados:\nCurva: " + dlg.FileName + "\nLinearizadores: " + csvDir,
            "Exportado", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void LoadResultData()
    {
        if (_result == null) return;
        Linearizers.Clear();
        foreach (var l in _result.Linearizers) Linearizers.Add(l);
        if (Linearizers.Any()) SelectedLin = Linearizers[0];
        MainCurve.Clear();
        foreach (var p in _result.MainCurve) MainCurve.Add(p);
        Messages.Clear();
        foreach (var m in _result.Messages) Messages.Add(m);
        LastMessage = _result.Messages.FirstOrDefault() ?? "";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}
