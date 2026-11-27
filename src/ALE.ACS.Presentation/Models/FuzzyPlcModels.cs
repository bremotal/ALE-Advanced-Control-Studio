using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ALE.ACS.Presentation.Models;

public enum ActionType { Direta, Reversa }
public enum FuzzyBehavior { Otimo, Direto, Inverso }
public enum LinearizerType { Principal, TempoResposta, Setpoint, MpcCurve, SpCorrecao }

public class TimeResponseConfig : INotifyPropertyChanged
{
    private bool _en=false; private double _val=60; private double _int=0.8;
    public bool Enabled { get=>_en; set{_en=value; OnP();} }
    public double Value { get=>_val; set{_val=value; OnP(); OnP(nameof(Category));} }
    public double Intensity { get=>_int; set{_int=Math.Max(0.1,Math.Min(1.0,value)); OnP();} }
    public string Category => Value<=60?"Rapido":Value<=180?"Medio":"Lento";
    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n=null) => PropertyChanged?.Invoke(this, new(n));
}

public class FuzzyVariable : INotifyPropertyChanged
{
    private string _name=""; private string _unit="";
    private double _min=0,_max=100,_ideal=50,_weight=1.0;
    private FuzzyBehavior _beh=FuzzyBehavior.Otimo;
    private int _nPts=10; private bool _isMain=false;
    private double _deadband=5.0, _hyst=2.0;

    public string Name { get=>_name; set{_name=value; OnP();} }
    public string Unit { get=>_unit; set{_unit=value; OnP();} }
    public double Min { get=>_min; set{_min=value; OnP();} }
    public double Max { get=>_max; set{_max=value; OnP();} }
    public double Ideal { get=>_ideal; set{_ideal=value; OnP();} }
    public FuzzyBehavior Behavior { get=>_beh; set{_beh=value; OnP();} }
    public int NPoints { get=>_nPts; set{_nPts=Math.Max(1,Math.Min(200,value)); OnP();} }
    public bool IsMain { get=>_isMain; set{_isMain=value; OnP(); OnP(nameof(RoleLabel));} }
    public double Weight { get=>_weight; set{_weight=Math.Max(0,Math.Min(10,value)); OnP();} }
    public double Deadband { get=>_deadband; set{_deadband=Math.Max(0,Math.Min(20,value)); OnP();} }
    public double Hysteresis { get=>_hyst; set{_hyst=Math.Max(0,Math.Min(10,value)); OnP();} }
    public TimeResponseConfig TimeResponse { get;set; } = new();
    public string RoleLabel => IsMain ? "PRINCIPAL" : "Auxiliar";
    public string BehaviorLabel => Behavior switch {
        FuzzyBehavior.Otimo => "Otimo", FuzzyBehavior.Direto => "Direto", FuzzyBehavior.Inverso => "Inverso", _=>"" };
    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n=null) => PropertyChanged?.Invoke(this, new(n));
}

public class SetpointFuzzyConfig : INotifyPropertyChanged
{
    private bool _en=false; private int _nPts=10;
    public bool Enabled { get=>_en; set{_en=value; OnP();} }
    public int NPoints { get=>_nPts; set{_nPts=Math.Max(1,Math.Min(200,value)); OnP();} }
    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n=null) => PropertyChanged?.Invoke(this, new(n));
}

public class MpcConfig : INotifyPropertyChanged
{
    private double _pvMin=0,_pvMax=14,_sp=7,_cMin=0,_cMax=100,_cMid=50;
    private int _nPts=20; private double _alpha=3.0,_tau=1.0,_k=0.5;
    private ActionType _action=ActionType.Direta;
    private double _maxAmp=1.10, _cmdDb=2.0, _cmdHyst=1.0;

    public double PvMin { get=>_pvMin; set{_pvMin=value; OnP();} }
    public double PvMax { get=>_pvMax; set{_pvMax=value; OnP();} }
    public double Sp { get=>_sp; set{_sp=value; OnP();} }
    public double CmdMin { get=>_cMin; set{_cMin=value; OnP();} }
    public double CmdMax { get=>_cMax; set{_cMax=value; OnP();} }
    public double CmdMid { get=>_cMid; set{_cMid=value; OnP();} }
    public int NPoints { get=>_nPts; set{_nPts=Math.Max(1,Math.Min(500,value)); OnP();} }
    public double Alpha { get=>_alpha; set{_alpha=value; OnP();} }
    public double Tau { get=>_tau; set{_tau=value; OnP();} }
    public double K { get=>_k; set{_k=value; OnP();} }
    public ActionType Action { get=>_action; set{_action=value; OnP();} }
    public double MaxAmplification { get=>_maxAmp; set{_maxAmp=Math.Max(1.0,Math.Min(1.30,value)); OnP();} }
    public double CmdDeadband { get=>_cmdDb; set{_cmdDb=Math.Max(0,Math.Min(20,value)); OnP();} }
    public double CmdHysteresis { get=>_cmdHyst; set{_cmdHyst=Math.Max(0,Math.Min(10,value)); OnP();} }
    public double SpEffective => Sp;
    public double CmdMidEffective => CmdMid;
    public bool IsReverse => _action == ActionType.Reversa;
    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n=null) => PropertyChanged?.Invoke(this, new(n));
}

public class FuzzyProject : INotifyPropertyChanged
{
    private string _name="Novo Projeto", _desc="";
    public string Name { get=>_name; set{_name=value; OnP();} }
    public string Description { get=>_desc; set{_desc=value; OnP();} }
    public ObservableCollection<FuzzyVariable> Variables { get; set; } = new();
    public SetpointFuzzyConfig SetpointFuzzy { get; set; } = new();
    public MpcConfig Mpc { get; set; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n=null) => PropertyChanged?.Invoke(this, new(n));

    public static FuzzyProject CreatePhExample()
    {
        var p = new FuzzyProject { Name = "Controle de pH - Exemplo" };
        p.Variables.Add(new FuzzyVariable { Name="pH", Unit="pH", Min=0, Max=14, Ideal=7.0, Behavior=FuzzyBehavior.Otimo, NPoints=11, IsMain=true, Weight=1.0 });
        p.Variables.Add(new FuzzyVariable { Name="Temp", Unit="C", Min=15, Max=80, Ideal=45, Behavior=FuzzyBehavior.Inverso, NPoints=10, Weight=0.8, TimeResponse=new(){Enabled=true,Value=300,Intensity=0.8} });
        p.Variables.Add(new FuzzyVariable { Name="Nivel", Unit="%", Min=0, Max=100, Ideal=50, Behavior=FuzzyBehavior.Direto, NPoints=10, Weight=0.6, TimeResponse=new(){Enabled=true,Value=30,Intensity=0.7} });
        p.Mpc = new() { PvMin=0, PvMax=14, Sp=7, CmdMin=0, CmdMax=100, CmdMid=50, NPoints=20, Alpha=3.0, Tau=1.0, K=0.5 };
        p.SetpointFuzzy = new() { Enabled=true, NPoints=10 };
        return p;
    }
}

public class Linearizer
{
    public string Name { get; set; } = "";
    public LinearizerType Type { get; set; }
    public List<double> InputPts { get; set; } = new();
    public List<double> OutputPts { get; set; } = new();
    public string Unit { get; set; } = "";
    public string Notes { get; set; } = "";
    public bool IsMainVar { get; set; } = false;
    public string TypeLabel => Type switch {
        LinearizerType.Principal => IsMainVar ? "PRINCIPAL" : "AUXILIAR",
        LinearizerType.TempoResposta => "TEMPO_RESPOSTA",
        LinearizerType.Setpoint => "SETPOINT",
        LinearizerType.MpcCurve => "CURVA_MPC",
        LinearizerType.SpCorrecao => "SP_CORRECAO", _=>"" };
    public int Count => InputPts.Count;
}

public class LinearizerRow { public int Pt { get; set; } public double Input { get; set; } public double Output { get; set; } }
public class AuxVarState { public string Name { get; set; } = ""; public double Value { get; set; } public double Mu { get; set; } public double Weight { get; set; } public double WxMu { get; set; } }
public class MpcPoint { public int Index { get; set; } public double Pv { get; set; } public double Z { get; set; } public double Cmd { get; set; } public string Zone { get; set; } = ""; }

public class CalcResult
{
    public double Severity { get; set; }
    public double TauEf { get; set; }
    public double AlphaEf { get; set; }
    public double A { get; set; }
    public List<MpcPoint> MpcCurve { get; set; } = new();
    public List<AuxVarState> AuxStates { get; set; } = new();
    public List<Linearizer> Linearizers { get; set; } = new();
}