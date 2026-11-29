using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ALE.ACS.Engine.TechnologyObjects;

/// <summary>
/// Technology Object (TO) - contêiner central da arquitetura TIA Portal-like.
/// Agrega as quatro secoes obrigatorias (Configuration, Tags, Linearizer,
/// Diagnostics) e opcionalmente um Instance DB (estado persistente entre scans,
/// usado a partir da Fase 2).
///
/// Um TO representa UM loop de controle dentro da estacao. No caso tipico do
/// ALE.ACS: TO_DIC6530 (principal, grau alcoolico) + TO_TIC_B4 e TO_TIIC_B8
/// (auxiliares, temperaturas). Cada TO e autossuficiente: sua configuracao,
/// suas tags, seu linearizador e seus diagnosticos vivem aqui, sem estado
/// global compartilhado.
/// </summary>
public class TechnologyObject : INotifyPropertyChanged
{
    private string _name = "TO_1";

    /// <summary>Nome do TO (ex.: "TO_DIC6530"). Deve ser unico dentro da estacao.</summary>
    public string Name
    {
        get => _name;
        set
        {
            _name = value;
            OnP();
            // Re-inicializa os nomes das tags quando o TO e renomeado
            Tags.Initialize(_name);
        }
    }

    /// <summary>Configuracao de projeto (parametros que nao mudam no scan).</summary>
    public ToConfiguration Configuration { get; } = new();

    /// <summary>Tags nominais (PV, SP, MV) - enderecamento nominal.</summary>
    public ToTags Tags { get; } = new();

    /// <summary>Linearizador (curva PV->MV gerada; preenchido apos Calculate).</summary>
    public ToLinearizer Linearizer { get; } = new();

    /// <summary>Estado runtime e alarmes (preenchido apos Calculate).</summary>
    public ToDiagnostics Diagnostics { get; } = new();

    public TechnologyObject()
    {
        Tags.Initialize(_name);
    }

    // ================================================================
    //  Helpers de zona/severidade - migrados de FuzzyVariable
    //  (a logica numerica precisa deles; agora moram no TO, nao numa
    //   variavel solta). Os calculos sao IDENTICOS aos de antes.
    // ================================================================

    /// <summary>
    /// True se o valor esta em zona "ruim" conforme o Behavior.
    /// Ambos: valor fora de [PvMin, PvMax]. SoAcima: valor > PvMax. SoAbaixo: valor < PvMin.
    /// </summary>
    public bool IsInBadZone(double value)
    {
        return Configuration.Behavior switch
        {
            VariableBehavior.Ambos => value < Configuration.PvMin || value > Configuration.PvMax,
            VariableBehavior.SoAcima => value > Configuration.PvMax,
            VariableBehavior.SoAbaixo => value < Configuration.PvMin,
            _ => false
        };
    }

    /// <summary>
    /// Calcula a severidade (0 a 1) de desvio em relacao ao PvIdeal,
    /// respeitando o Behavior. Retorna 0 quando o desvio nao e ruim.
    /// Severidade 1 = valor totalmente fora da zona toleravel.
    /// Logica identica a FuzzyVariable.Badness.
    /// </summary>
    public double Badness(double value)
    {
        double span = Configuration.PvSpan;
        if (span <= 1e-9) return 0;
        double halfSpan = span / 2.0;
        double ideal = Configuration.PvIdeal;

        return Configuration.Behavior switch
        {
            VariableBehavior.Ambos => Math.Clamp(Math.Abs(value - ideal) / halfSpan, 0.0, 1.0),
            VariableBehavior.SoAcima => value > Configuration.PvMax
                ? Math.Clamp((value - Configuration.PvMax) / halfSpan, 0.0, 1.0) : 0.0,
            VariableBehavior.SoAbaixo => value < Configuration.PvMin
                ? Math.Clamp((Configuration.PvMin - value) / halfSpan, 0.0, 1.0) : 0.0,
            _ => 0.0
        };
    }

    /// <summary>
    /// Classifica o valor numa zona (ToZone), respeitando o Behavior.
    /// Logica identica a LinearizerEngine.ZoneOf (versao antiga).
    /// </summary>
    public ToZone ZoneOf(double value)
    {
        bool badBelow = Configuration.Behavior is VariableBehavior.Ambos or VariableBehavior.SoAbaixo;
        bool badAbove = Configuration.Behavior is VariableBehavior.Ambos or VariableBehavior.SoAcima;

        if (value < Configuration.PvMin && badBelow) return ToZone.AbaixoMin;
        if (value > Configuration.PvMax && badAbove) return ToZone.AcimaMax;

        double ideal = Configuration.PvIdeal;
        double span = Configuration.PvSpan;
        double tol = 0.05 * span;
        if (Math.Abs(value - ideal) < tol) return ToZone.Ideal;
        return value < ideal ? ToZone.Baixo : ToZone.Alto;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}

/// <summary>
/// Linearizador de um Technology Object. Curva PV->MV gerada pelo motor
/// (para TO principal) ou curva Valor->Peso fuzzy (para TO auxiliar).
/// Pre-criado vazio; preenchido pelo LinearizerEngine apos Calculate.
/// </summary>
public class ToLinearizer : INotifyPropertyChanged
{
    private string _name = "";
    private string _typeLabel = "";
    private string _notes = "";

    public string Name { get => _name; set { _name = value; OnP(); } }
    public string TypeLabel { get => _typeLabel; set { _typeLabel = value; OnP(); } }
    public string Notes { get => _notes; set { _notes = value; OnP(); } }
    public double[] InputPts { get; set; } = Array.Empty<double>();
    public double[] OutputPts { get; set; } = Array.Empty<double>();
    public int Count => InputPts.Length;

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}
