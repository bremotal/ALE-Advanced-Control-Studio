using System.ComponentModel;
using System.Runtime.CompilerServices;
using ALE.ACS.Engine.Combination;

namespace ALE.ACS.Engine.TechnologyObjects;

/// <summary>
/// Configuracao de projeto de um Technology Object. Parametros que NAO mudam
/// durante o scan (so mudam em edicao/tuning offline). Equivale ao que antes
/// estava espalhado entre FuzzyVariable (Min/Max/Ideal/Behavior/Weight) e
/// MotorParams (ganhos PID, horizons MPC, faixa de operacao MV, etc.).
///
/// Mapeamento campo-a-campo (ver Documento de Arquitetura, Tabela 3 e 4):
///   FuzzyVariable.Min/Max/Ideal     -> PvMin/PvMax/PvIdeal
///   FuzzyVariable.Behavior/Weight   -> Behavior/AuxWeight (so auxiliares)
///   MotorParams.SelectedMotor       -> ControladorType (no TO principal)
///   MotorParams.Action              -> Acao
///   MotorParams.OutMin/OutMax       -> LimitesFisicos
///   MotorParams.MvBias/MvOpMin/MvOpMax -> FaixaOpMV
///   MotorParams.Kp/Ti/Td/N          -> PidGains
///   MotorParams.PredictionHorizon/ControlHorizon/ProcessGain/ProcessTau/OutputWeight/InputWeight -> MpcParams
///   MotorParams.Strategy/FuzzyGain/NTerms -> CombinationParams
///   MotorParams.ScanSec/CurveN/ExtendCurve -> ScanSec/CurveN/ExtendCurve
/// </summary>
public class ToConfiguration : INotifyPropertyChanged
{
    // ---- Papel do TO (Principal | Auxiliar) ----
    private TechnologyObjectRole _role = TechnologyObjectRole.Principal;

    /// <summary>Papel do TO: Principal (controlada) ou Auxiliar (peso fuzzy).</summary>
    public TechnologyObjectRole Role
    {
        get => _role;
        set { _role = value; OnP(); OnP(nameof(IsPrincipal)); OnP(nameof(IsAuxiliar)); }
    }

    public bool IsPrincipal => _role == TechnologyObjectRole.Principal;
    public bool IsAuxiliar => _role == TechnologyObjectRole.Auxiliar;

    // ---- Faixa da PV (engineering range) ----
    private double _pvMin, _pvIdeal = 50.0, _pvMax = 100.0;
    private string _pvUnit = "%";

    /// <summary>PV minima (engineering range). Origem: FuzzyVariable.Min.</summary>
    public double PvMin { get => _pvMin; set { _pvMin = value; OnP(); OnP(nameof(PvSpan)); } }

    /// <summary>PV maxima (engineering range). Origem: FuzzyVariable.Max.</summary>
    public double PvMax { get => _pvMax; set { _pvMax = value; OnP(); OnP(nameof(PvSpan)); } }

    /// <summary>PV ideal = SP default. Origem: FuzzyVariable.Ideal.</summary>
    public double PvIdeal { get => _pvIdeal; set { _pvIdeal = value; OnP(); } }

    /// <summary>Unidade de engenharia da PV (ex.: %, C, pH). Origem: FuzzyVariable.Unit.</summary>
    public string PvUnit { get => _pvUnit; set { _pvUnit = value; OnP(); } }

    public double PvSpan => _pvMax - _pvMin;

    // ---- So auxiliares: comportamento + peso ----
    private VariableBehavior _behavior = VariableBehavior.Ambos;
    private double _auxWeight = 1.0;

    /// <summary>Comportamento (so auxiliares): quais zonas geram correcao fuzzy.</summary>
    public VariableBehavior Behavior
    {
        get => _behavior;
        set { _behavior = value; OnP(); OnP(nameof(BehaviorLabel)); }
    }

    /// <summary>Peso fuzzy (so auxiliares). Origem: FuzzyVariable.Weight.</summary>
    public double AuxWeight { get => _auxWeight; set { _auxWeight = value; OnP(); } }

    public string BehaviorLabel => _behavior switch
    {
        VariableBehavior.Ambos => "Ruim acima E abaixo",
        VariableBehavior.SoAcima => "Ruim so acima",
        VariableBehavior.SoAbaixo => "Ruim so abaixo",
        _ => "?"
    };

    // ---- So principal: tipo de controlador + acao ----
    private ControladorType _controladorType = ControladorType.FuzzyMpc;
    private ControlAction _acao = ControlAction.Direta;

    /// <summary>Tipo de controlador instalado (so TO principal). Origem: TesterMotor.</summary>
    public ControladorType ControladorType
    {
        get => _controladorType;
        set { _controladorType = value; OnP(); OnP(nameof(IsCombination)); OnP(nameof(IsMpcFamily)); OnP(nameof(IsPidFamily)); OnP(nameof(IsFuzzyPuro)); }
    }

    /// <summary>Acao do controlador (so TO principal). Origem: MotorParams.Action.</summary>
    public ControlAction Acao { get => _acao; set { _acao = value; OnP(); } }

    public bool IsCombination => _controladorType is ControladorType.FuzzyMpc or ControladorType.PidFuzzy;
    public bool IsMpcFamily => _controladorType is ControladorType.MpcPuro or ControladorType.FuzzyMpc;
    public bool IsPidFamily => _controladorType is ControladorType.PidPuro or ControladorType.PidFuzzy;
    public bool IsFuzzyPuro => _controladorType is ControladorType.FuzzyPuro;

    // ---- Limites fisicos da MV (valvula 0-100%) ----
    private double _outMin = 0.0, _outMax = 100.0;

    /// <summary>MV fisica minima (limite da valvula). Origem: MotorParams.OutMin.</summary>
    public double OutMin { get => _outMin; set { _outMin = value; OnP(); } }

    /// <summary>MV fisica maxima (limite da valvula). Origem: MotorParams.OutMax.</summary>
    public double OutMax { get => _outMax; set { _outMax = value; OnP(); } }

    // ---- Faixa de operacao REAL da MV (dentro dos limites fisicos) ----
    // Em processo real, a valvula nao percorre toda a faixa 0-100% apenas porque
    // o PV varia numa faixa estreita. Define-se uma faixa de operacao pratica
    // (ex.: 15-70%) dentro da qual o motor responde ao erro, com um bias central
    // quando PV=Ideal. Limites fisicos permanecem OutMin/OutMax (0-100%); a faixa
    // de operacao e onde o motor atua no dia a dia. Auxiliares fora da faixa
    // podem empurrar alem dela ate os limites fisicos.
    private double _mvBias = 40.0, _mvOpMin = 15.0, _mvOpMax = 70.0;

    /// <summary>MV (%) quando PV esta no Ideal - ponto central de operacao.</summary>
    public double MvBias { get => _mvBias; set { _mvBias = value; OnP(); } }

    /// <summary>MV (%) minima de operacao pratica.</summary>
    public double MvOpMin { get => _mvOpMin; set { _mvOpMin = value; OnP(); } }

    /// <summary>MV (%) maxima de operacao pratica.</summary>
    public double MvOpMax { get => _mvOpMax; set { _mvOpMax = value; OnP(); } }

    // ---- Ganhos PID (so TO principal com PID/PidFuzzy) ----
    private double _kp = 2.0, _ti = 8.0, _td = 1.5, _pidN = 8.0;

    public double Kp { get => _kp; set { _kp = value; OnP(); } }
    public double Ti { get => _ti; set { _ti = value; OnP(); } }
    public double Td { get => _td; set { _td = value; OnP(); } }
    public double N { get => _pidN; set { _pidN = value; OnP(); } }

    // ---- Parametros MPC (so TO principal com MPC/FuzzyMpc) ----
    private int _predictionHorizon = 20, _controlHorizon = 5;
    private double _outputWeight = 1.0, _inputWeight = 0.1;
    private double _processGain = 1.0, _processTauSec = 10.0;

    public int PredictionHorizon { get => _predictionHorizon; set { _predictionHorizon = value; OnP(); } }
    public int ControlHorizon { get => _controlHorizon; set { _controlHorizon = value; OnP(); } }
    public double OutputWeight { get => _outputWeight; set { _outputWeight = value; OnP(); } }
    public double InputWeight { get => _inputWeight; set { _inputWeight = value; OnP(); } }
    public double ProcessGain { get => _processGain; set { _processGain = value; OnP(); } }
    public double ProcessTau { get => _processTauSec; set { _processTauSec = value; OnP(); } }

    // ---- Parametros de combinacao (so FuzzyMpc/PidFuzzy) ----
    private CombinationStrategy _strategy = CombinationStrategy.Supervisory;
    private double _fuzzyGain = 1.0;
    private int _nTerms = 3;

    public CombinationStrategy Strategy { get => _strategy; set { _strategy = value; OnP(); } }
    public double FuzzyGain { get => _fuzzyGain; set { _fuzzyGain = value; OnP(); } }
    public int NTerms { get => _nTerms; set { _nTerms = value; OnP(); } }

    // ---- Comum: scan + resolucao da curva ----
    private double _scanSec = 1.0;
    private int _curveN = 51;
    private bool _extendCurve = true;

    /// <summary>Periodo de varredura (segundos). Origem: MotorParams.ScanSec.</summary>
    public double ScanSec { get => _scanSec; set { _scanSec = value; OnP(); } }

    /// <summary>Numero de pontos da curva PV->MV. Origem: MotorParams.CurveN.</summary>
    public int CurveN { get => _curveN; set { _curveN = value; OnP(); } }

    /// <summary>Estende a curva 10% alem de Min/Max para mostrar saturacao.</summary>
    public bool ExtendCurve { get => _extendCurve; set { _extendCurve = value; OnP(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}
