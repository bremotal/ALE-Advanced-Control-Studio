using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using ALE.ACS.Engine.Combination;
using ALE.ACS.Engine.TechnologyObjects;
using ALE.ACS.Presentation.Services;
using ALE.ACS.Presentation.Services.Models;
using ALE.ACS.Presentation.Services.ProjectMigration;
using Microsoft.Win32;
// Alias para resolver ambiguidade de enums duplicados (TechnologyObjects vs Models legado)
using ControlAction = ALE.ACS.Engine.TechnologyObjects.ControlAction;
using VariableBehavior = ALE.ACS.Engine.TechnologyObjects.VariableBehavior;

namespace ALE.ACS.Presentation.ViewModels;

/// <summary>
/// ViewModel da Fase 1 (modelo TIA Portal-like).
///
/// Diferencas em relacao ao FuzzyPlcViewModel v1:
///   - Project passa a ser AcsProject (com Station + TechnologyObjects[])
///     em vez de FuzzyProject (Variables[] + Motor global).
///   - A lista de TOs substitui a lista de variaveis (cada TO carrega sua
///     Configuration, Tags, Linearizer e Diagnostics).
///   - Salvar/Carregar usa AcsProjectSerializer (auto-deteccao v1/v2).
///   - Calculate delega para LinearizerEngineV2 (pipeline identico, le de TOs).
///
/// A UI mantem a mesma aparencia da Fase 1 anterior (abas Variaveis/Resultados/
/// Linearizadores), so que a aba "Variaveis" agora mostra a arvore de TOs.
/// </summary>
public class FuzzyPlcViewModelV2 : INotifyPropertyChanged
{
    private AcsProject _project = new();
    private CalcResult? _result;
    private string _status = "Pronto. Carregue um projeto (.json v1 ou v2) ou crie TOs.";
    private TechnologyObject? _selectedTo;
    private Linearizer? _selectedLin;
    private string _lastMessage = "";

    public AcsProject Project
    {
        get => _project;
        set
        {
            _project = value;
            OnP();
            OnP(nameof(HasTos));
            OnP(nameof(HasMain));
            OnP(nameof(MotorName));
        }
    }

    public CalcResult? Result
    {
        get => _result;
        set { _result = value; OnP(); OnP(nameof(HasResult)); LoadResultData(); }
    }

    public string Status { get => _status; set { _status = value; OnP(); } }

    public TechnologyObject? SelectedTo
    {
        get => _selectedTo;
        set
        {
            _selectedTo = value;
            OnP();
            OnP(nameof(HasSel));
        }
    }

    public string LastMessage { get => _lastMessage; set { _lastMessage = value; OnP(); } }

    public bool HasTos => Project.Station.TechnologyObjects.Count > 0;
    public bool HasMain => Project.Station.MainTechnologyObject != null;
    public bool HasResult => _result != null;
    public bool HasSel => _selectedTo != null;

    public ObservableCollection<Linearizer> Linearizers { get; } = new();
    public ObservableCollection<LinearizerRow> LinRows { get; } = new();
    public ObservableCollection<MpcPoint> MainCurve { get; } = new();
    public ObservableCollection<string> Messages { get; } = new();

    // ================================================================
    //  Fase 3: Watch Table + Diagnosticos
    // ================================================================

    /// <summary>Linhas da Watch Table (uma por tag nominal de cada TO).</summary>
    public ObservableCollection<WatchTableRow> WatchTableRows { get; } = new();

    /// <summary>Cards de diagnostico (um por TO).</summary>
    public ObservableCollection<DiagnosticCard> DiagnosticCards { get; } = new();

    /// <summary>Todos os alarmes ativos (agregados de todos os TOs).</summary>
    public ObservableCollection<AlarmeDisplay> AllAlarmes { get; } = new();

    /// <summary>True se ha alarmes ativos (para o badge na aba).</summary>
    public bool HasAnyAlarmes => AllAlarmes.Count > 0;

    /// <summary>True se a Watch Table tem linhas (para habilitar o botao Forçar).</summary>
    public bool HasWatchRows => WatchTableRows.Count > 0;

    // Combos (mantem os mesmos valores da UI anterior)
    public ControladorType[] Controladores => new[]
    {
        ControladorType.MpcPuro, ControladorType.FuzzyPuro, ControladorType.PidPuro,
        ControladorType.FuzzyMpc, ControladorType.PidFuzzy
    };

    public CombinationStrategy[] Strategies => new[]
    {
        CombinationStrategy.Adaptive, CombinationStrategy.Supervisory,
        CombinationStrategy.Hybridized, CombinationStrategy.FeedForward,
        CombinationStrategy.GainScheduling, CombinationStrategy.Selector
    };

    public ControlAction[] Actions => new[] { ControlAction.Direta, ControlAction.Reversa };

    public VariableBehavior[] Behaviors => new[] { VariableBehavior.Ambos, VariableBehavior.SoAcima, VariableBehavior.SoAbaixo };

    public TechnologyObjectRole[] Roles => new[] { TechnologyObjectRole.Principal, TechnologyObjectRole.Auxiliar };

    public string MotorName => Project.Station.MainTechnologyObject?.Configuration.ControladorType.ToString() ?? "-";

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

    /// <summary>Cria um rascunho de TO novo (nao adiciona a lista). Edita e depois confirma.</summary>
    public void NewToDraft()
    {
        int n = Project.Station.TechnologyObjects.Count + 1;
        var isFirst = Project.Station.TechnologyObjects.Count == 0;
        var to = new TechnologyObject { Name = "TO_" + n };
        to.Configuration.Role = isFirst ? TechnologyObjectRole.Principal : TechnologyObjectRole.Auxiliar;
        to.Configuration.PvMin = 0;
        to.Configuration.PvMax = 100;
        to.Configuration.PvIdeal = 50;
        SelectedTo = to;
        Status = "Rascunho de TO criado. Edite os campos e clique em 'Adicionar a estacao'.";
    }

    /// <summary>Confirma o rascunho atual na estacao.</summary>
    public void AddToToList()
    {
        if (SelectedTo == null) return;
        // Se marcou como Principal, desmarca outros Principais (so pode haver um)
        if (SelectedTo.Configuration.Role == TechnologyObjectRole.Principal)
        {
            foreach (var to in Project.Station.TechnologyObjects)
                if (to.Configuration.Role == TechnologyObjectRole.Principal)
                    to.Configuration.Role = TechnologyObjectRole.Auxiliar;
        }
        Project.Station.TechnologyObjects.Add(SelectedTo);
        OnP(nameof(HasTos)); OnP(nameof(HasMain)); OnP(nameof(MotorName));
        Status = $"TO '{SelectedTo.Name}' adicionado. Total: {Project.Station.TechnologyObjects.Count}.";
        SelectedTo = null;
        RefreshWatchTable();
    }

    /// <summary>Remove o TO selecionado da estacao.</summary>
    public void RemoveSelectedTo()
    {
        if (SelectedTo == null) return;
        Project.Station.TechnologyObjects.Remove(SelectedTo);
        OnP(nameof(HasTos)); OnP(nameof(HasMain)); OnP(nameof(MotorName));
        Status = $"TO '{SelectedTo.Name}' removido.";
        SelectedTo = null;
        RefreshWatchTable();
    }

    /// <summary>Executa o calculo (LinearizerEngineV2).</summary>
    public void Calculate()
    {
        try
        {
            Result = LinearizerEngineV2.Calculate(Project);
            Status = Result?.Status ?? "-";
            LastMessage = Result?.Messages.FirstOrDefault() ?? "";
            // Fase 3: atualiza Watch Table (tags populadas pelo engine) e Diagnósticos
            RefreshWatchTable();
            RefreshDiagnostics();
        }
        catch (Exception ex)
        {
            Status = "ERRO: " + ex.Message;
            MessageBox.Show(ex.Message, "Erro", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public void SaveProject()
    {
        var dlg = new SaveFileDialog
        {
            Filter = "Projeto ALE.ACS|*.json",
            Title = "Salvar projeto (.json v2)",
            FileName = Project.ProjectName + ".json"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            AcsProjectSerializer.Save(Project, dlg.FileName);
            Status = "Projeto salvo em: " + dlg.FileName;
            MessageBox.Show("Projeto salvo em:\n" + dlg.FileName + "\n\nFormato: v2 (TIA Portal-like)",
                "Salvo", MessageBoxButton.OK, MessageBoxImage.Information);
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
            Title = "Abrir projeto (.json v1 ou v2)"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            Project = AcsProjectSerializer.Load(dlg.FileName);
            Result = null; Linearizers.Clear(); MainCurve.Clear(); Messages.Clear(); SelectedTo = null;
            Status = "Projeto carregado: " + dlg.FileName + " (" + Project.Station.TechnologyObjects.Count + " TOs)";
            RefreshWatchTable();
            RefreshDiagnostics();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Erro ao abrir:\n" + ex.Message, "Erro",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Cria o exemplo DIC6530 (caso real discutido nas iteracoes anteriores).</summary>
    public void LoadDicExample()
    {
        var p = new AcsProject { ProjectName = "Exemplo DIC6530" };
        p.Station.Name = "ControllerInstance";
        p.Station.SetpointGlobal = 92.70;

        // TO principal
        var main = new TechnologyObject { Name = "TO_DIC6530" };
        var mc = main.Configuration;
        mc.Role = TechnologyObjectRole.Principal;
        mc.ControladorType = ControladorType.FuzzyMpc;
        mc.Acao = ControlAction.Direta;
        mc.PvMin = 92.30; mc.PvMax = 93.10; mc.PvIdeal = 92.70; mc.PvUnit = "%GL";
        mc.OutMin = 0.0; mc.OutMax = 100.0;
        mc.MvBias = 40.0; mc.MvOpMin = 15.0; mc.MvOpMax = 70.0;
        mc.Strategy = CombinationStrategy.Supervisory;
        mc.FuzzyGain = 1.0;
        p.Station.TechnologyObjects.Add(main);

        // Auxiliares
        var b4 = new TechnologyObject { Name = "TO_TIC_B4" };
        b4.Configuration.Role = TechnologyObjectRole.Auxiliar;
        b4.Configuration.Behavior = VariableBehavior.SoAbaixo;
        b4.Configuration.PvMin = 90; b4.Configuration.PvMax = 110; b4.Configuration.PvIdeal = 102; b4.Configuration.PvUnit = "C";
        b4.Configuration.AuxWeight = 2.0;
        p.Station.TechnologyObjects.Add(b4);

        var b8 = new TechnologyObject { Name = "TO_TIIC_B8" };
        b8.Configuration.Role = TechnologyObjectRole.Auxiliar;
        b8.Configuration.Behavior = VariableBehavior.SoAbaixo;
        b8.Configuration.PvMin = 88; b8.Configuration.PvMax = 108; b8.Configuration.PvIdeal = 100; b8.Configuration.PvUnit = "C";
        b8.Configuration.AuxWeight = 2.0;
        p.Station.TechnologyObjects.Add(b8);

        Project = p;
        Status = "Exemplo DIC6530 carregado (1 principal + 2 auxiliares). Clique em Calcular.";
        RefreshWatchTable();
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

    // ================================================================
    //  Fase 3: Watch Table + Diagnosticos (refresh)
    // ================================================================

    /// <summary>
    /// Reconstrói a Watch Table a partir dos TOs do projeto. Chamado apos
    /// Load, NewTo, AddTo, RemoveTo e Calculate. Cada TO contribui com 3
    /// linhas (PV, SP, MV) - exceto auxiliares, que so tem PV relevante.
    /// </summary>
    public void RefreshWatchTable()
    {
        WatchTableRows.Clear();
        foreach (var to in Project.Station.TechnologyObjects)
        {
            var c = to.Configuration;
            bool isPrincipal = c.Role == TechnologyObjectRole.Principal;

            // PV - sempre presente
            WatchTableRows.Add(new WatchTableRow
            {
                ToName = to.Name,
                TagName = to.Tags.Pv.Name,
                Kind = "PV",
                Unit = c.PvUnit,
                Value = to.Tags.Pv.Value,
                Quality = to.Tags.Pv.Quality,
                Source = to.Tags.Pv
            });

            if (isPrincipal)
            {
                // SP - so principal
                WatchTableRows.Add(new WatchTableRow
                {
                    ToName = to.Name,
                    TagName = to.Tags.Sp.Name,
                    Kind = "SP",
                    Unit = c.PvUnit,
                    Value = to.Tags.Sp.Value,
                    Quality = to.Tags.Sp.Quality,
                    Source = to.Tags.Sp
                });
                // MV - so leitura (calculada)
                WatchTableRows.Add(new WatchTableRow
                {
                    ToName = to.Name,
                    TagName = to.Tags.Mv.Name,
                    Kind = "MV",
                    Unit = "%",
                    Value = to.Tags.Mv.Value,
                    Quality = to.Tags.Mv.Quality,
                    Source = to.Tags.Mv
                });
            }
        }
        OnP(nameof(HasWatchRows));
    }

    /// <summary>
    /// Reconstrói os cards de diagnostico e a lista de alarmes a partir dos
    /// Diagnostics de cada TO. Chamado apos Calculate (os Diagnostics sao
    /// preenchidos pelo LinearizerEngineV2.UpdateMainDiagnostics + os auxiliares
    /// tem zona calculada aqui).
    /// </summary>
    public void RefreshDiagnostics()
    {
        DiagnosticCards.Clear();
        AllAlarmes.Clear();

        foreach (var to in Project.Station.TechnologyObjects)
        {
            var c = to.Configuration;
            var d = to.Diagnostics;

            // Para auxiliares, calcula zona/erro no valor estimado (PV da Watch Table)
            if (c.Role == TechnologyObjectRole.Auxiliar)
            {
                double pv = to.Tags.Pv.Value;
                d.Zone = to.ZoneOf(pv);
                d.Erro = c.PvIdeal - pv;
            }

            var card = new DiagnosticCard
            {
                ToName = to.Name,
                Role = c.Role.ToString(),
                Behavior = c.Behavior.ToString(),
                ZoneLabel = d.ZoneLabel,
                Erro = d.Erro,
                SeveridadeAux = d.SeveridadeAux,
                Detail = d.Detail,
                AlarmeCount = d.Alarmes.Count
            };
            DiagnosticCards.Add(card);

            // Agrega alarmes deste TO na lista global
            foreach (var a in d.Alarmes)
            {
                AllAlarmes.Add(new AlarmeDisplay
                {
                    ToName = to.Name,
                    Code = a.Code,
                    Severity = a.Severity,
                    Message = a.Message
                });
            }
        }

        OnP(nameof(HasAnyAlarmes));
    }

    /// <summary>
    /// Aplica os valores editados na Watch Table de volta nos ToTags e
    /// recalcula. Para o TO principal, o SP forçado substitui o SetpointGlobal
    /// desta execucao. Chamado pelo botao "Forçar e Recalcular".
    /// </summary>
    public void ApplyForcedValuesAndCalculate()
    {
        // O setter de WatchTableRow.Value ja escreveu nos ToTags.Source.
        // Aqui so precisamos propagar o SP do principal para SetpointGlobal
        // (se foi editado) e recalcular.
        var main = Project.Station.MainTechnologyObject;
        if (main is not null && main.Tags.Sp.Value > 0)
        {
            Project.Station.SetpointGlobal = main.Tags.Sp.Value;
            Status = $"SP forçado = {main.Tags.Sp.Value:F3}. Recalculando...";
        }
        Calculate();
        RefreshWatchTable();
        RefreshDiagnostics();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}

/// <summary>
/// Linha de alarme exibida na aba Diagnósticos (Fase 3). Wrapper de ToAlarm
/// com o nome do TO de origem para contexto.
/// </summary>
public class AlarmeDisplay
{
    public string ToName { get; init; } = "";
    public string Code { get; init; } = "";
    public string Severity { get; init; } = "WARN";
    public string Message { get; init; } = "";
}
