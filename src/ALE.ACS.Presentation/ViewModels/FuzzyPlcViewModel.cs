using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using ALE.ACS.Engine.Abstractions;  // v5: CombinationStrategy migrou p/ Abstractions
using ALE.ACS.Engine.Fuzzy.Inference;                   // v5.2: InferenceEngineType (Sugeno/Mamdani)
using ALE.ACS.Engine.Fuzzy.Defuzzification;   // v5.2: DefuzzificationMethod
using ALE.ACS.Presentation.Services;
using ALE.ACS.Presentation.Services.Models;
using Microsoft.Win32;

namespace ALE.ACS.Presentation.ViewModels;

public class FuzzyPlcViewModel : INotifyPropertyChanged
{
    private FuzzyProject _project = new();
    private CalcResult? _result;
    private string _status = "Pronto. Carregue o exemplo, abra um projeto (.json) ou crie variaveis.";
    private FuzzyVariable? _selectedVar;
    private Linearizer? _selectedLin;
    private string _lastMessage = "";

    public FuzzyProject Project
    {
        get => _project;
        set
        {
            if (_project is not null) _project.Motor.PropertyChanged -= Motor_PropertyChanged;
            _project = value;
            OnP(); OnP(nameof(HasVars)); OnP(nameof(MotorName));
            if (_project is not null) _project.Motor.PropertyChanged += Motor_PropertyChanged;
        }
    }

    // v5.2 (Etapa 3): refresh das propriedades da CAMADA FUZZY quando campos do
    // motor mudam (FuzzyType -> IsMamdani/DefuzzifierOptions).
    private void Motor_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MotorParams.FuzzyType) or nameof(MotorParams.Defuzzifier))
        {
            OnP(nameof(IsMamdani));
            OnP(nameof(DefuzzifierOptions));
        }
    }
    public CalcResult? Result { get => _result; set { _result = value; OnP(); OnP(nameof(HasResult)); LoadResultData(); } }
    public string Status { get => _status; set { _status = value; OnP(); } }
    public FuzzyVariable? SelectedVar
    {
        get => _selectedVar;
        set
        {
            _selectedVar = value;
            OnP();
            OnP(nameof(HasSel));
            OnP(nameof(IsDraft));
            OnP(nameof(IsInList));
        }
    }
    public string LastMessage { get => _lastMessage; set { _lastMessage = value; OnP(); } }

    public bool HasVars => Project.Variables.Count > 0;
    public bool HasResult => _result != null;
    public bool HasSel => _selectedVar != null;

    /// <summary>True se a variavel selecionada e um rascunho (ainda nao esta na lista).</summary>
    public bool IsDraft => _selectedVar != null && !Project.Variables.Contains(_selectedVar);

    /// <summary>True se a variavel selecionada ja esta na lista (modo edicao).</summary>
    public bool IsInList => _selectedVar != null && Project.Variables.Contains(_selectedVar);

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

    // v5.2 (Etapa 0.2, decisao 6.5): as 4 aceitas pelo CalcPidFuzzy (handoff §3.4).
    private static readonly CombinationStrategy[] StrategiesPidFuzzy =
    {
        CombinationStrategy.GainScheduling, CombinationStrategy.Supervisory,
        CombinationStrategy.FeedForward, CombinationStrategy.Selector
    };

    /// <summary>Estrategias filtradas pelo motor selecionado (v5.2): PidFuzzy so
    /// mostra as 4 aceitas pelo engine; os demais mostram as 6.</summary>
    public CombinationStrategy[] StrategiesForMotor =>
        Project.SelectedMotor == TesterMotor.PidFuzzy ? StrategiesPidFuzzy : Strategies;

    // v5.2 (Etapas 1/3): opcoes da CAMADA FUZZY.
    public InferenceEngineType[] FuzzyTypes => new[] { InferenceEngineType.Sugeno, InferenceEngineType.Mamdani };

    public MfShape[] MfShapes => new[]
    {
        MfShape.Triangular, MfShape.Trapezoidal, MfShape.Gaussian,
        MfShape.Bell, MfShape.Sigmoid, MfShape.GaussianDerivative
    };

    /// <summary>Card CAMADA FUZZY visivel so onde existe camada fuzzy (v5.2).</summary>
    public bool IsFuzzyLayerVisible => IsCombination || IsFuzzyPuro;

    public bool IsMamdani => Project.Motor.FuzzyType == InferenceEngineType.Mamdani;

    public bool IsMamdaniCombination => IsMamdani && IsCombination;

    /// <summary>Defuzzificadores por motor (decisao 6.3 + D2): combinacao so
    /// Centroid/Bisector; Fuzzy Puro recebe as 5 (Bisector/SOM/LOM sao coeridos
    /// para Centroid no engine, pois sem implementacao - ver log).</summary>
    public DefuzzificationMethod[] DefuzzifierOptions => IsCombination
        ? new[] { DefuzzificationMethod.Centroid, DefuzzificationMethod.Bisector }
        : new[] { DefuzzificationMethod.Centroid, DefuzzificationMethod.Bisector,
                  DefuzzificationMethod.MeanOfMaximum, DefuzzificationMethod.LeftMaximum,
                  DefuzzificationMethod.RightMaximum };

    /// <summary>Acoes de controlador disponiveis no ComboBox.</summary>
    public ControlAction[] Actions => new[] { ControlAction.Direta, ControlAction.Reversa };

    /// <summary>Comportamentos de variavel disponiveis no ComboBox.</summary>
    public VariableBehavior[] Behaviors => new[] { VariableBehavior.Ambos, VariableBehavior.SoAcima, VariableBehavior.SoAbaixo };

    /// <summary>Sentidos de influencia da auxiliar disponiveis no ComboBox (v5.1.5).</summary>
    public AuxSense[] Senses => new[] { AuxSense.Direto, AuxSense.Reverso };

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
        // v5.2 (Etapa 0.2): PidFuzzy so aceita 4 estrategias - coercao na UI
        // espelhando o engine (handoff §3.4), em vez de o usuario descobrir no log.
        if (Project.SelectedMotor == TesterMotor.PidFuzzy &&
            Array.IndexOf(StrategiesPidFuzzy, Project.Motor.Strategy) < 0)
        {
            Project.Motor.Strategy = CombinationStrategy.GainScheduling;
            Messages.Add("[AVISO] Estrategia nao suportada por PID+Fuzzy; ajustada para GainScheduling.");
        }
        OnP(nameof(IsCombination)); OnP(nameof(IsMpcFamily));
        OnP(nameof(IsPidFamily)); OnP(nameof(IsFuzzyPuro)); OnP(nameof(MotorName));
        // v5.2 (Etapa 3): refresh da CAMADA FUZZY e das estrategias filtradas.
        OnP(nameof(IsFuzzyLayerVisible)); OnP(nameof(IsMamdani));
        OnP(nameof(StrategiesForMotor)); OnP(nameof(DefuzzifierOptions));
    }

    /// <summary>
    /// Cria um RASCUNHO novo (nao adiciona a lista). O usuario edita no formulario
    /// e depois clica em "Adicionar a lista" para confirmar. Isso evita o bug de
    /// "apagar tudo que foi digitado" ao clicar em + Variavel.
    /// </summary>
    public void NewVariableDraft()
    {
        int n = Project.Variables.Count + 1;
        var v = new FuzzyVariable
        {
            Name = "Var" + n, Unit = "%", Min = 0, Max = 100, Ideal = 50,
            Weight = 1.0, IsMain = Project.Variables.Count == 0,
            Behavior = VariableBehavior.Ambos,
            Sense = AuxSense.Direto
        };
        SelectedVar = v;
        Status = "Rascunho criado. Edite os campos e clique em 'Adicionar a lista'.";
    }

    /// <summary>
    /// Confirma o rascunho atual na lista de variaveis. So funciona se SelectedVar
    /// for um draft (nao esta na lista ainda).
    /// </summary>
    public void AddVariable()
    {
        if (_selectedVar == null)
        {
            NewVariableDraft();
            return;
        }

        if (Project.Variables.Contains(_selectedVar))
        {
            // Ja esta na lista - cria novo draft em vez de duplicar
            NewVariableDraft();
            return;
        }

        // Validacao basica
        if (string.IsNullOrWhiteSpace(_selectedVar.Name))
        {
            MessageBox.Show("Informe o nome da variavel antes de adicionar.", "Aviso",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_selectedVar.Min >= _selectedVar.Max)
        {
            MessageBox.Show("Minimo deve ser menor que Maximo.", "Aviso",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Project.Variables.Add(_selectedVar);
        OnP(nameof(HasVars));
        OnP(nameof(IsDraft));
        OnP(nameof(IsInList));
        Status = "Variavel '" + _selectedVar.Name + "' adicionada a lista.";
    }

    public void RemoveVariable(FuzzyVariable? v)
    {
        if (v == null) return;
        if (!Project.Variables.Contains(v)) return;
        if (MessageBox.Show("Remover '" + v.Name + "'?", "Confirmar",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        Project.Variables.Remove(v);
        if (SelectedVar == v) SelectedVar = null;
        OnP(nameof(HasVars)); OnP(nameof(IsDraft)); OnP(nameof(IsInList));
        Status = "Variavel removida.";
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
            Title = "Salvar curva principal (linearizadores vao para subpasta com o mesmo nome base)"
        };
        if (dlg.ShowDialog() != true) return;

        // v5.1.5: nome base derivado do que o usuario digitou (ex.: "curva_motor_XX.csv" -> "curva_motor_XX").
        // Os linearizadores vao para uma SUBPASTA com esse nome base, e cada CSV la dentro ganha
        // o sufixo da variavel (Aux_<nome>.csv, FuzzyMpc_<strategy>.csv, etc.) - nunca sobrescrevem.
        string dir = Path.GetDirectoryName(dlg.FileName) ?? Environment.CurrentDirectory;
        string baseName = Path.GetFileNameWithoutExtension(dlg.FileName);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "curva_motor";

        // Curva principal: salva exatamente onde o usuario escolheu (nome base .csv).
        LinearizerEngine.ExportMpcCsv(_result, dlg.FileName);

        // Linearizadores: subpasta com o nome base; cada arquivo = <base>_<sufixo_variavel>.csv.
        // Se a pasta ja existir (re-export), os arquivos sao sobrescritos propositalmente.
        string csvDir = Path.Combine(dir, baseName);
        LinearizerEngine.ExportLinearizersCsv(_result, csvDir, baseName);

        Status = "Exportado: " + dlg.FileName + " + " + csvDir;
        MessageBox.Show("CSVs exportados:\nCurva principal: " + dlg.FileName +
            "\nLinearizadores (pasta): " + csvDir,
            "Exportado", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    // ================================================================
    //  Salvar / Carregar projeto (.json)
    // ================================================================

    public void SaveProject()
    {
        var dlg = new SaveFileDialog
        {
            Filter = "Projeto ALE.ACS|*.json",
            FileName = (string.IsNullOrWhiteSpace(Project.Name) ? "projeto" : Project.Name) + ".json",
            Title = "Salvar projeto (.json)"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            ProjectSerializer.Save(Project, dlg.FileName);
            Status = "Projeto salvo: " + dlg.FileName;
            MessageBox.Show("Projeto salvo em:\n" + dlg.FileName, "Salvo",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Erro ao salvar:\n" + ex.Message, "Erro",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public void LoadProject()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Projeto ALE.ACS|*.json",
            Title = "Abrir projeto (.json)"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            Project = ProjectSerializer.Load(dlg.FileName);
            Result = null; Linearizers.Clear(); MainCurve.Clear(); Messages.Clear(); SelectedVar = null;
            OnMotorChanged();
            Status = "Projeto carregado: " + dlg.FileName + " (" + Project.Variables.Count + " variaveis)";
        }
        catch (Exception ex)
        {
            MessageBox.Show("Erro ao abrir:\n" + ex.Message, "Erro",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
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

/// <summary>Serializacao de projeto para JSON.</summary>
public static class ProjectSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static void Save(FuzzyProject p, string path)
    {
        var dto = ProjectDto.FromProject(p);
        string json = JsonSerializer.Serialize(dto, Options);
        File.WriteAllText(path, json);
    }

    public static FuzzyProject Load(string path)
    {
        string json = File.ReadAllText(path);
        var dto = JsonSerializer.Deserialize<ProjectDto>(json, Options)
            ?? throw new InvalidDataException("Arquivo de projeto invalido.");
        return dto.ToProject();
    }

    // ---- DTOs para serializacao estavel ----
    private sealed class ProjectDto
    {
        public string Name { get; set; } = "";
        public double Setpoint { get; set; }
        public string SelectedMotor { get; set; } = "";
        public MotorDto Motor { get; set; } = new();
        public List<VarDto> Variables { get; set; } = new();

        public static ProjectDto FromProject(FuzzyProject p) => new()
        {
            Name = p.Name,
            Setpoint = p.Setpoint,
            SelectedMotor = p.SelectedMotor.ToString(),
            Motor = MotorDto.FromMotor(p.Motor),
            Variables = p.Variables.Select(VarDto.FromVar).ToList()
        };

        public FuzzyProject ToProject()
        {
            var p = new FuzzyProject { Name = Name, Setpoint = Setpoint };
            if (Enum.TryParse<TesterMotor>(SelectedMotor, out var m)) p.SelectedMotor = m;
            Motor.ToMotor(p.Motor);
            foreach (var vd in Variables) p.Variables.Add(vd.ToVar());
            return p;
        }
    }

    private sealed class MotorDto
    {
        public int PredictionHorizon { get; set; } = 20;
        public int ControlHorizon { get; set; } = 5;
        public double OutputWeight { get; set; } = 1.0;
        public double InputWeight { get; set; } = 0.1;
        public double ProcessGain { get; set; } = 1.0;
        public double ProcessTau { get; set; } = 10.0;
        public double Kp { get; set; } = 2.0;
        public double Ti { get; set; } = 8.0;
        public double Td { get; set; } = 1.5;
        public double N { get; set; } = 8.0;
        public double OutMin { get; set; } = 0.0;
        public double OutMax { get; set; } = 100.0;
        public double MvBias { get; set; } = 40.0;
        public double MvOpMin { get; set; } = 15.0;
        public double MvOpMax { get; set; } = 70.0;
        public string Strategy { get; set; } = "Supervisory";
        public double FuzzyGain { get; set; } = 1.0;
        public int NTerms { get; set; } = 3;
        public string Action { get; set; } = "Direta";
        public bool ExtendCurve { get; set; } = true;
        public double ScanSec { get; set; } = 1.0;
        public int CurveN { get; set; } = 51;

        // v5: novos campos do MotorParams
        public bool UseMotorMv { get; set; } = true;
        public bool MvClampEnabled { get; set; } = false;
        public double MvMin { get; set; } = 15.0;
        public double MvMax { get; set; } = 70.0;
        public double IdealTolPct { get; set; } = 5.0;
        // v5.1.4: limite de ganho das auxiliares (0=auto, >1.0=manual ex. 1.8=>+-80%)
        public double AuxGainLimit { get; set; } = 0.0;
        // v5.2: camada fuzzy configuravel (strings de enum - resilientes a reordenacao)
        public string FuzzyType { get; set; } = "Sugeno";
        public string MfShape { get; set; } = "Triangular";
        public string Defuzzifier { get; set; } = "Centroid";

        public static MotorDto FromMotor(MotorParams m) => new()
        {
            PredictionHorizon = m.PredictionHorizon, ControlHorizon = m.ControlHorizon,
            OutputWeight = m.OutputWeight, InputWeight = m.InputWeight,
            ProcessGain = m.ProcessGain, ProcessTau = m.ProcessTau,
            Kp = m.Kp, Ti = m.Ti, Td = m.Td, N = m.N,
            OutMin = m.OutMin, OutMax = m.OutMax,
            MvBias = m.MvBias, MvOpMin = m.MvOpMin, MvOpMax = m.MvOpMax,
            Strategy = m.Strategy.ToString(), FuzzyGain = m.FuzzyGain, NTerms = m.NTerms,
            Action = m.Action.ToString(), ExtendCurve = m.ExtendCurve,
            ScanSec = m.ScanSec, CurveN = m.CurveN,
            // v5
            UseMotorMv = m.UseMotorMv, MvClampEnabled = m.MvClampEnabled,
            MvMin = m.MvMin, MvMax = m.MvMax, IdealTolPct = m.IdealTolPct,
            // v5.1.4
            AuxGainLimit = m.AuxGainLimit,
            // v5.2
            FuzzyType = m.FuzzyType.ToString(),
            MfShape = m.MfShape.ToString(),
            Defuzzifier = m.Defuzzifier.ToString()
        };

        public void ToMotor(MotorParams m)
        {
            m.PredictionHorizon = PredictionHorizon; m.ControlHorizon = ControlHorizon;
            m.OutputWeight = OutputWeight; m.InputWeight = InputWeight;
            m.ProcessGain = ProcessGain; m.ProcessTau = ProcessTau;
            m.Kp = Kp; m.Ti = Ti; m.Td = Td; m.N = N;
            m.OutMin = OutMin; m.OutMax = OutMax;
            m.MvBias = MvBias; m.MvOpMin = MvOpMin; m.MvOpMax = MvOpMax;
            if (Enum.TryParse<CombinationStrategy>(Strategy, out var s)) m.Strategy = s;
            m.FuzzyGain = FuzzyGain;
            m.NTerms = Math.Clamp(NTerms <= 0 ? 3 : NTerms, 3, 9);   // v5.2: clamp 3-9 (decisao 6.2)
            if (Enum.TryParse<ControlAction>(Action, out var a)) m.Action = a;
            m.ExtendCurve = ExtendCurve;
            m.ScanSec = ScanSec; m.CurveN = CurveN;
            // v5
            m.UseMotorMv = UseMotorMv; m.MvClampEnabled = MvClampEnabled;
            m.MvMin = MvMin; m.MvMax = MvMax; m.IdealTolPct = IdealTolPct;
            // v5.1.4
            m.AuxGainLimit = AuxGainLimit;
            // v5.2 (§5.5): campo ausente no .json antigo => defaults, sem breaking change
            if (Enum.TryParse<InferenceEngineType>(FuzzyType, out var ft)) m.FuzzyType = ft;
            if (Enum.TryParse<MfShape>(MfShape, out var ms)) m.MfShape = ms;
            if (Enum.TryParse<DefuzzificationMethod>(Defuzzifier, out var dz)) m.Defuzzifier = dz;
        }
    }

    private sealed class VarDto
    {
        public string Name { get; set; } = "";
        public string Unit { get; set; } = "%";
        public double Min { get; set; }
        public double Ideal { get; set; } = 50;
        public double Max { get; set; } = 100;
        public double Weight { get; set; } = 1.0;
        public bool IsMain { get; set; }
        public string Behavior { get; set; } = "Ambos";
        // v5.1.5: sentido da influencia da auxiliar (Direto/Reverso)
        public string Sense { get; set; } = "Direto";

        public static VarDto FromVar(FuzzyVariable v) => new()
        {
            Name = v.Name, Unit = v.Unit, Min = v.Min, Ideal = v.Ideal, Max = v.Max,
            Weight = v.Weight, IsMain = v.IsMain, Behavior = v.Behavior.ToString(),
            Sense = v.Sense.ToString()
        };

        public FuzzyVariable ToVar() => new()
        {
            Name = Name, Unit = Unit, Min = Min, Ideal = Ideal, Max = Max,
            Weight = Weight, IsMain = IsMain,
            Behavior = Enum.TryParse<VariableBehavior>(Behavior, out var b) ? b : VariableBehavior.Ambos,
            Sense = Enum.TryParse<AuxSense>(Sense, out var s) ? s : AuxSense.Direto
        };
    }
}
