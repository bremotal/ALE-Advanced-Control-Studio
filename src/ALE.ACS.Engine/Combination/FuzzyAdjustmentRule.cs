namespace ALE.ACS.Engine.Combination;

/// <summary>
/// Regra fuzzy estilo Sugeno de ordem zero: SE entrada IS termo ENTAO saida = constante.
/// A saida e o valor de ajuste (ex.: -0.5, 0.0, +0.5) que sera escalado pelo FuzzyGain.
/// </summary>
public sealed class FuzzyAdjustmentRule
{
    /// <summary>Nome do termo antecedente (deve casar com FuzzyAdjustmentTerm.Name).</summary>
    public string Antecedent { get; init; } = string.Empty;

    /// <summary>Constante de saida Sugeno (valor de ajuste cru).</summary>
    public double Output { get; init; }
}
