using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ALE.ACS.Presentation.Services.Models;

/// <summary>
/// Comportamento da variavel em relacao aos limites Min/Max.
/// Determina quais zonas sao consideradas "ruins" (geram correcao fuzzy).
/// </summary>
public enum VariableBehavior
{
    /// <summary>Ruim acima do maximo E abaixo do minimo. Ex.: grau alcoolicos, pH, pressao de processo.</summary>
    Ambos,
    /// <summary>Ruim somente acima do maximo. Ex.: temperatura de resfriamento (quer o mais frio possivel).</summary>
    SoAcima,
    /// <summary>Ruim somente abaixo do minimo. Ex.: nivel minimo de tanque (estouro maximo e toleravel).</summary>
    SoAbaixo
}

/// <summary>
/// Sentido da influencia da variavel AUXILIAR sobre a MV principal.
/// Define a DIRECAO do empurrao: acima do ideal abre ou fecha a MV.
///  - Direto:  acima do ideal -> AUMENTA a MV (abre valvula). Convencao padrao.
///  - Reverso: abaixo do ideal -> AUMENTA a MV (abre valvula). Ex.: temperatura de
///             resfriamento baixa -> precisa abrir mais a valvula de processo.
/// Composto com a acao (Direta/Reversa) do MOTOR no ComputeAuxiliaryGainFactor.
/// </summary>
public enum AuxSense
{
    /// <summary>Acima do ideal aumenta a MV; abaixo diminui (convencao padrao).</summary>
    Direto,
    /// <summary>Abaixo do ideal aumenta a MV; acima diminui (sentido invertido).</summary>
    Reverso
}

/// <summary>
/// Variavel de processo editavel na UI do tester. A variavel PRINCIPAL
/// e a controlada (PV); as demais sao auxiliares (peso para o supervisor fuzzy).
/// </summary>
public class FuzzyVariable : INotifyPropertyChanged
{
    private string _name = "Var1";
    private string _unit = "%";
    private double _min, _ideal = 50, _max = 100;
    private double _weight = 1.0;
    private bool _isMain;
    private VariableBehavior _behavior = VariableBehavior.Ambos;
    private AuxSense _sense = AuxSense.Direto;

    public string Name { get => _name; set { _name = value; OnP(); } }
    public string Unit { get => _unit; set { _unit = value; OnP(); } }
    public double Min { get => _min; set { _min = value; OnP(); OnP(nameof(Span)); } }
    public double Ideal { get => _ideal; set { _ideal = value; OnP(); } }
    public double Max { get => _max; set { _max = value; OnP(); OnP(nameof(Span)); } }
    public double Weight { get => _weight; set { _weight = value; OnP(); } }
    public bool IsMain { get => _isMain; set { _isMain = value; OnP(); OnP(nameof(RoleLabel)); } }

    /// <summary>Comportamento: quais zonas fora da faixa geram correcao fuzzy.</summary>
    public VariableBehavior Behavior { get => _behavior; set { _behavior = value; OnP(); OnP(nameof(BehaviorLabel)); } }

    /// <summary>
    /// Sentido da influencia desta variavel auxiliar sobre a MV principal (Direto/Reverso).
    /// So faz sentido para variaveis AUXILIARES; a principal ignora este campo.
    /// Direto: acima do ideal aumenta a MV (abre). Reverso: abaixo do ideal aumenta a MV.
    /// </summary>
    public AuxSense Sense { get => _sense; set { _sense = value; OnP(); OnP(nameof(SenseLabel)); } }

    public double Span => _max - _min;
    public string RoleLabel => _isMain ? "PRINCIPAL (controlada)" : "auxiliar";

    /// <summary>Descricao amigavel do comportamento para exibir na UI.</summary>
    public string BehaviorLabel => _behavior switch
    {
        VariableBehavior.Ambos => "Ruim acima E abaixo",
        VariableBehavior.SoAcima => "Ruim so acima",
        VariableBehavior.SoAbaixo => "Ruim so abaixo",
        _ => "?"
    };

    /// <summary>Descricao amigavel do sentido de influencia para exibir na UI.</summary>
    public string SenseLabel => _sense switch
    {
        AuxSense.Direto => "Acima do ideal: ABRE (aumenta MV)",
        AuxSense.Reverso => "Abaixo do ideal: ABRE (aumenta MV)",
        _ => "?"
    };

    /// <summary>
    /// True se o valor esta em zona "ruim" conforme o Behavior.
    /// Ambos: valor fora de [Min, Max]. SoAcima: valor > Max. SoAbaixo: valor < Min.
    /// </summary>
    public bool IsInBadZone(double value)
    {
        return _behavior switch
        {
            VariableBehavior.Ambos => value < _min || value > _max,
            VariableBehavior.SoAcima => value > _max,
            VariableBehavior.SoAbaixo => value < _min,
            _ => false
        };
    }

    /// <summary>
    /// Calcula a severidade (0 a 1) de desvio em relacao ao Ideal,
    /// respeitando o Behavior. Retorna 0 quando o desvio nao e ruim.
    /// Severidade 1 = valor totalmente fora da zona toleravel.
    /// </summary>
    public double Badness(double value)
    {
        double span = Span;
        if (span <= 1e-9) return 0;
        double halfSpan = span / 2.0;

        return _behavior switch
        {
            VariableBehavior.Ambos => Math.Clamp(Math.Abs(value - _ideal) / halfSpan, 0.0, 1.0),
            VariableBehavior.SoAcima => value > _max ? Math.Clamp((value - _max) / halfSpan, 0.0, 1.0) : 0.0,
            VariableBehavior.SoAbaixo => value < _min ? Math.Clamp((_min - value) / halfSpan, 0.0, 1.0) : 0.0,
            _ => 0.0
        };
    }

    /// <summary>
    /// Severidade COM SINAL do desvio em relacao ao Ideal, respeitando o Behavior e o Sense.
    /// Retorna valor em [-1, +1] onde o SINAL indica a DIRECAO da correcao necessaria
    /// na MV principal (ja na convencao "aumentar MV = positivo"):
    ///  + (positivo) = tende a AUMENTAR a MV (abrir valvula).
    ///  - (negativo) = tende a DIMINUIR a MV (fechar valvula).
    ///  0 = no ideal ou em zona toleravel.
    ///
    /// Por Behavior (sinal bruto, conv. Direto):
    ///  - Ambos:    reta -W..0..+W centrada no Ideal (acima=+, abaixo=-).
    ///  - SoAcima:  so produz sinais &gt;= 0 (acima do Max). Abaixo do Max = 0 (zona boa).
    ///  - SoAbaixo: so produz sinais &lt;= 0 (abaixo do Min). Acima do Min = 0 (zona boa).
    ///
    /// Por Sense (inverte o sinal bruto se Reverso):
    ///  - Direto:  acima do ideal -> + (aumenta MV). Convencao padrao.
    ///  - Reverso: abaixo do ideal -> + (aumenta MV). Ex.: temp de resfriamento baixa
    ///             precisa abrir mais a valvula de processo. Inverte o sinal bruto.
    ///
    /// Diferente de Badness() (que sempre retorna &gt;= 0, gerando o "V" 2-0-2 sem sentido para Ambos),
    /// BadnessSigned carrega a direcao do desvio, permitindo que o supervisor aplique correcoes
    /// com sinal. O Sense permite inverter a direcao POR variavel (sem mexer no Action do motor).
    /// </summary>
    public double BadnessSigned(double value)
    {
        double span = Span;
        if (span <= 1e-9) return 0;
        double halfSpan = span / 2.0;

        double raw = _behavior switch
        {
            VariableBehavior.Ambos => Math.Clamp((value - _ideal) / halfSpan, -1.0, 1.0),
            VariableBehavior.SoAcima => value > _max ? Math.Clamp((value - _max) / halfSpan, 0.0, 1.0) : 0.0,
            VariableBehavior.SoAbaixo => value < _min ? Math.Clamp((_min - value) / halfSpan, -1.0, 0.0) : 0.0,
            _ => 0.0
        };

        // Sense Reverso: inverte o sinal bruto (abaixo do ideal passa a significar "aumentar MV").
        return _sense == AuxSense.Reverso ? -raw : raw;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}
