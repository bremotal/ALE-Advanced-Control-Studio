using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using ALE.ACS.Engine.Combination;

namespace ALE.ACS.Engine.TechnologyObjects;

/// <summary>
/// Preset reutilizavel de controlador (Fase 4). E um SNAPSHOT de todos os
/// parametros de configuracao de um controlador que pode ser aplicado a
/// qualquer Technology Object Principal. Resolve o caso real: "tenho 5 motores
/// DIC6530 identicos, nao quero configurar um por um".
///
/// O preset carrega:
///   - Tipo de controlador (MPC/PID/Fuzzy/FuzzyMpc/PidFuzzy) + acao
///   - Faixa fisica da MV (OutMin/OutMax) + faixa de operacao (MvOpMin/MvOpMax) + bias
///   - Trava hard da MV (MvMin/MvMax) - novidade da Fase 4
///   - Ganhos PID (Kp/Ti/Td/N)
///   - Parametros MPC (Hp/Hu/Q/R/gain/tau)
///   - Parametros de combinacao (Strategy/FuzzyGain/NTerms)
///   - Scan + resolucao da curva (ScanSec/CurveN/ExtendCurve)
///
/// NAO carrega: faixa da PV, Behavior, AuxWeight (esses sao da planta, nao do
/// controlador - cada TO tem a sua). O preset so descreve o "motor".
///
/// Serializacao: System.Text.Json (schema simples, sem polymorfismo). O arquivo
/// .preset.json e um array de ControllerPreset.
/// </summary>
public class ControllerPreset
{
    /// <summary>Nome unico do preset (ex.: "DIC6530_FuzzyMpc_Supervisory").</summary>
    public string Name { get; set; } = "";

    /// <summary>Descricao curta do caso de uso (ex.: "MPC + Fuzzy supervisory para coluna DIC6530").</summary>
    public string Description { get; set; } = "";

    /// <summary>Tipo de controlador.</summary>
    public ControladorType ControladorType { get; set; } = ControladorType.FuzzyMpc;

    /// <summary>Acao direta/reversa.</summary>
    public ControlAction Acao { get; set; } = ControlAction.Direta;

    // ---- Faixa fisica da MV (valvula) ----
    public double OutMin { get; set; } = 0.0;
    public double OutMax { get; set; } = 100.0;

    // ---- Faixa de operacao pratica ----
    public double MvBias { get; set; } = 40.0;
    public bool UseMvBias { get; set; } = false;
    public double MvOpMin { get; set; } = 15.0;
    public double MvOpMax { get; set; } = 70.0;

    // ---- Trava hard da MV (Fase 4) ----
    public double MvMin { get; set; } = 0.0;
    public double MvMax { get; set; } = 100.0;

    /// <summary>True se a trava hard esta ativa (MvMin > 0 ou MvMax < 100). Espelha ToConfiguration.HasMvClamp.</summary>
    public bool HasMvClamp => MvMin > 0.0 + 1e-9 || MvMax < 100.0 - 1e-9;

    // ---- Ganhos PID ----
    public double Kp { get; set; } = 2.0;
    public double Ti { get; set; } = 8.0;
    public double Td { get; set; } = 1.5;
    public double N { get; set; } = 8.0;

    // ---- Parametros MPC ----
    public int PredictionHorizon { get; set; } = 20;
    public int ControlHorizon { get; set; } = 5;
    public double OutputWeight { get; set; } = 1.0;
    public double InputWeight { get; set; } = 0.1;
    public double ProcessGain { get; set; } = 1.0;
    public double ProcessTau { get; set; } = 10.0;

    // ---- Parametros de combinacao ----
    public CombinationStrategy Strategy { get; set; } = CombinationStrategy.Supervisory;
    public double FuzzyGain { get; set; } = 1.0;
    public int NTerms { get; set; } = 3;

    // ---- Scan + curva ----
    public double ScanSec { get; set; } = 1.0;
    public int CurveN { get; set; } = 51;
    public bool ExtendCurve { get; set; } = true;

    /// <summary>
    /// Aplica este preset na configuracao de um TO. Copia TODOS os campos do
    /// controlador, preservando os campos da PLANTA (PV, Behavior, AuxWeight,
    /// Role) que nao sao do controlador.
    /// </summary>
    public void ApplyTo(ToConfiguration cfg)
    {
        cfg.ControladorType = ControladorType;
        cfg.Acao = Acao;
        cfg.OutMin = OutMin;
        cfg.OutMax = OutMax;
        cfg.MvBias = MvBias;
        cfg.UseMvBias = UseMvBias;
        cfg.MvOpMin = MvOpMin;
        cfg.MvOpMax = MvOpMax;
        cfg.MvMin = MvMin;
        cfg.MvMax = MvMax;
        cfg.Kp = Kp;
        cfg.Ti = Ti;
        cfg.Td = Td;
        cfg.N = N;
        cfg.PredictionHorizon = PredictionHorizon;
        cfg.ControlHorizon = ControlHorizon;
        cfg.OutputWeight = OutputWeight;
        cfg.InputWeight = InputWeight;
        cfg.ProcessGain = ProcessGain;
        cfg.ProcessTau = ProcessTau;
        cfg.Strategy = Strategy;
        cfg.FuzzyGain = FuzzyGain;
        cfg.NTerms = NTerms;
        cfg.ScanSec = ScanSec;
        cfg.CurveN = CurveN;
        cfg.ExtendCurve = ExtendCurve;
    }

    /// <summary>
    /// Cria um preset a partir da configuracao atual de um TO (snapshot).
    /// Usado para "salvar como preset" os parametros que o usuario acabou de
    /// tunar num TO.
    /// </summary>
    public static ControllerPreset FromTo(ToConfiguration cfg, string name, string description)
    {
        return new ControllerPreset
        {
            Name = name,
            Description = description,
            ControladorType = cfg.ControladorType,
            Acao = cfg.Acao,
            OutMin = cfg.OutMin,
            OutMax = cfg.OutMax,
            MvBias = cfg.MvBias,
            UseMvBias = cfg.UseMvBias,
            MvOpMin = cfg.MvOpMin,
            MvOpMax = cfg.MvOpMax,
            MvMin = cfg.MvMin,
            MvMax = cfg.MvMax,
            Kp = cfg.Kp,
            Ti = cfg.Ti,
            Td = cfg.Td,
            N = cfg.N,
            PredictionHorizon = cfg.PredictionHorizon,
            ControlHorizon = cfg.ControlHorizon,
            OutputWeight = cfg.OutputWeight,
            InputWeight = cfg.InputWeight,
            ProcessGain = cfg.ProcessGain,
            ProcessTau = cfg.ProcessTau,
            Strategy = cfg.Strategy,
            FuzzyGain = cfg.FuzzyGain,
            NTerms = cfg.NTerms,
            ScanSec = cfg.ScanSec,
            CurveN = cfg.CurveN,
            ExtendCurve = cfg.ExtendCurve
        };
    }
}

/// <summary>
/// Biblioteca de controladores (Fase 4). Catalogo de presets reutilizaveis que
/// pode ser aplicado a qualquer Technology Object Principal. Carrega alguns
/// presets de fabrica (DIC6530, PID standard, MPC fast) e permite salvar/carregar
/// o catalogo em arquivo JSON (.preset.json).
///
/// Uso tipico:
///   var lib = ControllerLibrary.Default;       // catalogo de fabrica
///   lib.ApplyTo("DIC6530_FuzzyMpc_Supervisory", to.Configuration);
///   lib.Save("mylibrary.preset.json");         // persiste ajustes
///   lib.Load("shared.preset.json");            // carrega catalogo compartilhado
/// </summary>
public static class ControllerLibrary
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = null
    };

    /// <summary>Presets de fabrica - cobrem os 5 motores do caso DIC6530 + variantes.</summary>
    public static List<ControllerPreset> Defaults => new()
    {
        new ControllerPreset
        {
            Name = "DIC6530_FuzzyMpc_Supervisory",
            Description = "MPC + Fuzzy supervisory para coluna DIC6530 (grau alcoolico). Trava MV 5-95%.",
            ControladorType = ControladorType.FuzzyMpc,
            Acao = ControlAction.Direta,
            OutMin = 0.0, OutMax = 100.0,
            MvBias = 40.0, MvOpMin = 15.0, MvOpMax = 70.0,
            MvMin = 5.0, MvMax = 95.0,  // trava hard: nunca fechar/abrir totalmente
            PredictionHorizon = 20, ControlHorizon = 5,
            OutputWeight = 1.0, InputWeight = 0.1,
            ProcessGain = 1.0, ProcessTau = 10.0,
            Strategy = CombinationStrategy.Supervisory,
            FuzzyGain = 1.0, NTerms = 3,
            ScanSec = 1.0, CurveN = 51, ExtendCurve = true
        },
        new ControllerPreset
        {
            Name = "DIC6530_MPC_Puro",
            Description = "MPC puro para DIC6530. Sem camada fuzzy. Trava MV 5-95%.",
            ControladorType = ControladorType.MpcPuro,
            Acao = ControlAction.Direta,
            OutMin = 0.0, OutMax = 100.0,
            MvBias = 40.0, MvOpMin = 15.0, MvOpMax = 70.0,
            MvMin = 5.0, MvMax = 95.0,
            PredictionHorizon = 20, ControlHorizon = 5,
            OutputWeight = 1.0, InputWeight = 0.1,
            ProcessGain = 1.0, ProcessTau = 10.0,
            ScanSec = 1.0, CurveN = 51, ExtendCurve = true
        },
        new ControllerPreset
        {
            Name = "TIC_PID_Standard",
            Description = "PID standard para loops de temperatura (TIC). Kp=2, Ti=8s, Td=1.5s. Sem trava MV.",
            ControladorType = ControladorType.PidPuro,
            Acao = ControlAction.Direta,
            OutMin = 0.0, OutMax = 100.0,
            MvBias = 50.0, MvOpMin = 20.0, MvOpMax = 80.0,
            MvMin = 0.0, MvMax = 100.0,  // sem trava
            Kp = 2.0, Ti = 8.0, Td = 1.5, N = 8.0,
            ScanSec = 1.0, CurveN = 51, ExtendCurve = true
        },
        new ControllerPreset
        {
            Name = "PID_Fuzzy_GainScheduling",
            Description = "PID + Fuzzy com gain scheduling dinamico. Bom para processos nao-lineares.",
            ControladorType = ControladorType.PidFuzzy,
            Acao = ControlAction.Direta,
            OutMin = 0.0, OutMax = 100.0,
            MvBias = 40.0, MvOpMin = 15.0, MvOpMax = 70.0,
            MvMin = 0.0, MvMax = 100.0,
            Kp = 2.0, Ti = 8.0, Td = 1.5, N = 8.0,
            Strategy = CombinationStrategy.GainScheduling,
            FuzzyGain = 1.0, NTerms = 3,
            ScanSec = 1.0, CurveN = 51, ExtendCurve = true
        },
        new ControllerPreset
        {
            Name = "MPC_FastResponse",
            Description = "MPC de resposta rapida (Hp=10, Hu=3). Para processos com dinamica curta.",
            ControladorType = ControladorType.MpcPuro,
            Acao = ControlAction.Direta,
            OutMin = 0.0, OutMax = 100.0,
            MvBias = 50.0, MvOpMin = 10.0, MvOpMax = 90.0,
            MvMin = 0.0, MvMax = 100.0,
            PredictionHorizon = 10, ControlHorizon = 3,
            OutputWeight = 1.0, InputWeight = 0.05,
            ProcessGain = 1.0, ProcessTau = 5.0,
            ScanSec = 0.5, CurveN = 51, ExtendCurve = true
        },
        new ControllerPreset
        {
            Name = "Fuzzy_Puro_Sugeno",
            Description = "Fuzzy puro Sugeno (3 termos, saida -1/0/+1). Para controle bang-bang suavizado.",
            ControladorType = ControladorType.FuzzyPuro,
            Acao = ControlAction.Direta,
            OutMin = 0.0, OutMax = 100.0,
            MvBias = 50.0, MvOpMin = 20.0, MvOpMax = 80.0,
            MvMin = 0.0, MvMax = 100.0,
            NTerms = 3,
            ScanSec = 1.0, CurveN = 51, ExtendCurve = true
        }
    };

    /// <summary>Busca um preset pelo nome (case-insensitive). Null se nao existir.</summary>
    public static ControllerPreset? Find(IEnumerable<ControllerPreset> presets, string name)
        => presets.FirstOrDefault(p => string.Equals(p.Name, name, System.StringComparison.OrdinalIgnoreCase));

    /// <summary>Aplica um preset pelo nome na configuracao de um TO. Retorna false se nao achar.</summary>
    public static bool ApplyTo(IEnumerable<ControllerPreset> presets, string name, ToConfiguration cfg)
    {
        var p = Find(presets, name);
        if (p is null) return false;
        p.ApplyTo(cfg);
        return true;
    }

    /// <summary>Salva uma lista de presets em arquivo JSON (.preset.json).</summary>
    public static void Save(IEnumerable<ControllerPreset> presets, string path)
    {
        var list = presets.ToList();
        var json = JsonSerializer.Serialize(list, JsonOpts);
        File.WriteAllText(path, json);
    }

    /// <summary>Carrega presets de um arquivo JSON. Substitui a lista atual.</summary>
    public static List<ControllerPreset> Load(string path)
    {
        if (!File.Exists(path)) return new List<ControllerPreset>();
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<List<ControllerPreset>>(json, JsonOpts) ?? new List<ControllerPreset>();
    }
}
