using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ALE.ACS.Engine.Abstractions;  // v5: CombinationStrategy migrou p/ Abstractions (mesma do FuzzyMpcController)
using ALE.ACS.Engine.Fuzzy.Inference;                 // v5.2: InferenceEngineType (Sugeno/Mamdani)
using ALE.ACS.Engine.Fuzzy.Defuzzification;   // v5.2: DefuzzificationMethod

namespace ALE.ACS.Presentation.Services.Models;

/// <summary>Motor selecionavel no tester.</summary>
public enum TesterMotor
{
    MpcPuro,
    FuzzyPuro,
    PidPuro,
    FuzzyMpc,
    PidFuzzy
}

/// <summary>
/// Forma das funcoes de membresia da camada fuzzy (v5.2, decisao 6.1: as 6
/// formas mais uteis para curva de controle; o engine suporta mais classes,
/// expostas em rodadas futuras sem mudanca de UI).
/// </summary>
public enum MfShape
{
    Triangular,
    Trapezoidal,
    Gaussian,
    Bell,
    /// <summary>Bump suave (par de sigmoides) - nao e particao classica.</summary>
    Sigmoid,
    /// <summary>DOG invertida normalizada (bump) - nao e particao classica.</summary>
    GaussianDerivative
}

/// <summary>
/// Acao do controlador. Determina a direcao da MV em funcao do erro.
/// Direta  (MV sobe quando PV abaixo do SP): aquecimento, vazao de recheio.
/// Reversa (MV sobe quando PV acima do SP): resfriamento, vazao de dreno.
/// </summary>
public enum ControlAction
{
    Direta,
    Reversa
}

/// <summary>
/// Parametros do motor selecionado. Campos nao aplicaveis ao motor atual
/// sao simplesmente ignorados pelo LinearizerEngine.
/// </summary>
public class MotorParams : INotifyPropertyChanged
{
    // --- MPC ---
    private int _hp = 20, _hu = 5;
    private double _q = 1.0, _r = 0.1;
    private double _gain = 1.0, _tauSec = 10.0;

    // --- PID ---
    private double _kp = 2.0, _ti = 8.0, _td = 1.5, _pidN = 8.0;
    private double _outMin = 0.0, _outMax = 100.0;

    // --- Combinacao ---
    private CombinationStrategy _strategy = CombinationStrategy.Supervisory;
    private double _fuzzyGain = 1.0;
    private int _nTerms = 3;

    // --- Comum ---
    private double _scanSec = 1.0;
    private int _curveN = 51;

    public int PredictionHorizon { get => _hp; set { _hp = value; OnP(); } }
    public int ControlHorizon { get => _hu; set { _hu = value; OnP(); } }
    public double OutputWeight { get => _q; set { _q = value; OnP(); } }
    public double InputWeight { get => _r; set { _r = value; OnP(); } }
    public double ProcessGain { get => _gain; set { _gain = value; OnP(); } }
    public double ProcessTau { get => _tauSec; set { _tauSec = value; OnP(); } }

    public double Kp { get => _kp; set { _kp = value; OnP(); } }
    public double Ti { get => _ti; set { _ti = value; OnP(); } }
    public double Td { get => _td; set { _td = value; OnP(); } }
    public double N { get => _pidN; set { _pidN = value; OnP(); } }
    public double OutMin { get => _outMin; set { _outMin = value; OnP(); } }
    public double OutMax { get => _outMax; set { _outMax = value; OnP(); } }

    public CombinationStrategy Strategy { get => _strategy; set { _strategy = value; OnP(); } }
    public double FuzzyGain { get => _fuzzyGain; set { _fuzzyGain = value; OnP(); } }
    public int NTerms { get => _nTerms; set { _nTerms = value; OnP(); } }

    // ---- v5.2: Camada fuzzy configuravel (decisoes 6.1/6.2/6.3) ----
    // FuzzyType: Sugeno (default, mapa afim auditavel; D2: NTerms nao altera o
    //   mapa Sugeno no engine atual) ou Mamdani (consequentes por termo,
    //   derivados do tuning Sugeno; defuzzificador escolhido).
    // MfShape: forma das NTerms funcoes de membresia distribuidas no span do erro.
    // NTerms: 3-9 (clamp no engine e no DTO; decisao 6.2 - manual, sem auto-sugestao).
    // Defuzzifier: usado apenas quando FuzzyType=Mamdani. Motor de combinacao
    //   (FuzzyMpc/PidFuzzy) restrito a Centroid/Bisector (decisao 6.3); MOM/SOM/LOM
    //   apenas no Fuzzy Puro. Bisector/SOM/LOM sem implementacao no engine (D2)
    //   -> coercao para Centroid com [AVISO] no log.
    private InferenceEngineType _fuzzyType = InferenceEngineType.Sugeno;
    private MfShape _mfShape = MfShape.Triangular;
    private DefuzzificationMethod _defuzzifier = DefuzzificationMethod.Centroid;

    public InferenceEngineType FuzzyType { get => _fuzzyType; set { _fuzzyType = value; OnP(); } }
    public MfShape MfShape { get => _mfShape; set { _mfShape = value; OnP(); } }
    public DefuzzificationMethod Defuzzifier { get => _defuzzifier; set { _defuzzifier = value; OnP(); } }

    /// <summary>Acao do controlador: Direta (MV sobe quando PV baixo) ou Reversa (MV sobe quando PV alto).</summary>
    public ControlAction Action { get => _action; set { _action = value; OnP(); } }
    private ControlAction _action = ControlAction.Direta;

    /// <summary>Estende a curva 10% alem de Min/Max para mostrar saturacao.</summary>
    public bool ExtendCurve { get => _extend; set { _extend = value; OnP(); } }
    private bool _extend = true;

    // ---- Faixa de operacao REAL da MV (em %) ----
    // Em processo real, a valvula nao percorre toda a faixa 0-100% apenas porque o
    // PV varia numa faixa estreita. Define-se uma faixa de operacao pratica (ex.: 15-70%)
    // dentro da qual o motor responde ao erro, com um bias central quando PV=Ideal.
    // Limites fisicos permanecem OutMin/OutMax (0-100%); a faixa de operacao e onde
    // o motor atua no dia a dia. Auxiliares fora da faixa podem empurrar alem dela.

    /// <summary>MV (%) quando PV esta no Ideal/Setpoint - ponto central de operacao.</summary>
    public double MvBias { get => _mvBias; set { _mvBias = value; OnP(); } }
    private double _mvBias = 40.0;

    /// <summary>MV (%) minima de operacao pratica (abaixo disso so com auxiliar puxando).</summary>
    public double MvOpMin { get => _mvOpMin; set { _mvOpMin = value; OnP(); } }
    private double _mvOpMin = 15.0;

    /// <summary>MV (%) maxima de operacao pratica (acima disso so com auxiliar puxando).</summary>
    public double MvOpMax { get => _mvOpMax; set { _mvOpMax = value; OnP(); } }
    private double _mvOpMax = 70.0;

    // ---- v5: MV do controller genuino (nao linearizacao geometrica) ----
    // UseMotorMv=true  (default): a curva exibida usa a MV calculada pelo motor real
    //   (MpcController, FuzzyMpcController, FuzzyController). O MapToOperatingRange
    //   geometrico e desativado - a MV do controller ja e o resultado.
    // UseMotorMv=false (legado): aplica MapToOperatingRange que recalcula a MV pela
    //   geometria PV->faixa de operacao, descartando a MV do controller.
    public bool UseMotorMv { get => _useMotorMv; set { _useMotorMv = value; OnP(); } }
    private bool _useMotorMv = true;

    // ---- v5: MvClamp como restricao computacional ----
    // Quando MvClampEnabled=true, MvMin/MvMax sao aplicados como InputMin/InputMax do
    // MpcSpec (restricao DENTRO do QP, nao pós-processamento). Isto faz o MPC otimizar
    // sabendo que nao pode sair de [MvMin, MvMax] - resultado diferente de clamp externo.
    // Quando false, usa OutMin/OutMax como limites do QP (comportamento anterior).
    public bool MvClampEnabled { get => _mvClampEnabled; set { _mvClampEnabled = value; OnP(); } }
    private bool _mvClampEnabled = false;

    /// <summary>Limite inferior da MV para o QP quando MvClampEnabled=true.</summary>
    public double MvMin { get => _mvMin; set { _mvMin = value; OnP(); } }
    private double _mvMin = 15.0;

    /// <summary>Limite superior da MV para o QP quando MvClampEnabled=true.</summary>
    public double MvMax { get => _mvMax; set { _mvMax = value; OnP(); } }
    private double _mvMax = 70.0;

    // ---- v5: tolerancia da zona IDEAL (em % do span) ----
    // Antes era 5% hardcoded no ZoneOf. Agora e configuravel: IdealTolPct=5 significa
    // que a zona IDEAL cobre +/-5% do span em torno do Ideal.
    public double IdealTolPct { get => _idealTolPct; set { _idealTolPct = value; OnP(); } }
    private double _idealTolPct = 5.0;

    // ---- v5.1.4: Limite de ganho das variaveis AUXILIARES (estrategia do motor) ----
    // Campo de estrategia (equivalente ao campo do projeto antigo). Define o teto do
    // FATOR DE GANHO multiplicativo que as auxiliares aplicam sobre a MV:
    //   - AuxGainLimit == 0  -> AUTO: o motor calcula G ideal a partir da relacao entre
    //                            a faixa de operacao (MvOpMin..MvOpMax) e a faixa fisica
    //                            (OutMin..OutMax). Garante que a correcao das auxiliares
    //                            nao ultrapasse a banda de manobra disponivel.
    //   - AuxGainLimit > 1.0  -> MANUAL: o usuario define o teto. Ex.: 1.8 -> G = V-1 = 0.8
    //                            -> fator em [0.2, 1.8] (ate +80% ou -80% sobre a MV).
    //   - AuxGainLimit == 1.0 -> sem influencia (G=0, fator sempre 1.0).
    // O Weight de cada auxiliar continua como PESO RELATIVO (como combinar auxiliares),
    // NAO como magnitude do ganho. A magnitude vem deste campo (ou do auto-calc).
    public double AuxGainLimit { get => _auxGainLimit; set { _auxGainLimit = value; OnP(); } }
    private double _auxGainLimit = 0.0;  // 0 = auto (motor calcula)

    public double ScanSec { get => _scanSec; set { _scanSec = value; OnP(); } }
    public int CurveN { get => _curveN; set { _curveN = value; OnP(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}

/// <summary>Projeto do tester: motor + variaveis + parametros.</summary>
public class FuzzyProject : INotifyPropertyChanged
{
    private TesterMotor _motor = TesterMotor.FuzzyMpc;
    private string _name = "Projeto1";
    private double _setpoint = 50.0;

    public ObservableCollection<FuzzyVariable> Variables { get; } = new();
    public MotorParams Motor { get; } = new();

    /// <summary>Motor selecionado (enum). Nome distinto de MotorParams para evitar colisao.</summary>
    public TesterMotor SelectedMotor { get => _motor; set { _motor = value; OnP(); } }
    public string Name { get => _name; set { _name = value; OnP(); } }
    public double Setpoint { get => _setpoint; set { _setpoint = value; OnP(); } }

    /// <summary>Variavel PRINCIPAL (controlada). Null se nenhuma marcada.</summary>
    public FuzzyVariable? MainVariable
        => Variables.FirstOrDefault(v => v.IsMain);

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));

    /// <summary>Cria exemplo pH: 1 principal + 2 auxiliares.</summary>
    public static FuzzyProject CreatePhExample()
    {
        var p = new FuzzyProject { Name = "Exemplo pH", Setpoint = 7.0 };
        p.Variables.Add(new FuzzyVariable { Name = "pH", Unit = "pH", Min = 0, Max = 14, Ideal = 7, Weight = 1.0, IsMain = true });
        p.Variables.Add(new FuzzyVariable { Name = "Vazao", Unit = "L/h", Min = 0, Max = 200, Ideal = 100, Weight = 0.5 });
        p.Variables.Add(new FuzzyVariable { Name = "Temp", Unit = "C", Min = 10, Max = 60, Ideal = 25, Weight = 0.3 });
        return p;
    }
}

/// <summary>Resultado do Calculate(): tabelas geradas pelos motores.</summary>
public class CalcResult
{
    public string MotorName { get; set; } = "";
    public string StrategyName { get; set; } = "";
    public string? Status { get; set; }
    public List<string> Messages { get; init; } = new();
    public List<Linearizer> Linearizers { get; init; } = new();
    public List<MpcPoint> MainCurve { get; init; } = new();
}

/// <summary>Linha da curva principal (PV -> MV).</summary>
public class MpcPoint
{
    public int Index { get; init; }
    public double Pv { get; init; }
    public double Mv { get; init; }
    public string? Zone { get; init; }
}

/// <summary>Tabela de linearizacao para PLC (Entrada -> Saida).</summary>
public class Linearizer
{
    public string Name { get; init; } = "";
    public string TypeLabel { get; init; } = "";
    public string Notes { get; init; } = "";
    public double[] InputPts { get; init; } = [];
    public double[] OutputPts { get; init; } = [];
    public int Count => InputPts.Length;
}

/// <summary>Linha exibida no grid do linearizador.</summary>
public class LinearizerRow
{
    public int Pt { get; init; }
    public double Input { get; init; }
    public double Output { get; init; }
}
