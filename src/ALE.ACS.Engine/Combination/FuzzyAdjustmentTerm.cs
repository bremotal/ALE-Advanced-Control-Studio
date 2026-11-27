namespace ALE.ACS.Engine.Combination;

/// <summary>
/// Termo linguistico da camada fuzzy de ajuste. Usa funcao de pertinencia
/// triangular (a, b, c) por simplicidade - suficiente para gain scheduling
/// e supervisao. Para MFs mais ricas, usar o FuzzyController completo.
/// </summary>
public sealed class FuzzyAdjustmentTerm
{
    /// <summary>Nome do termo (ex.: "Negativo", "Zero", "Positivo").</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>Vertice esquerdo da triangular (mu = 0).</summary>
    public double A { get; init; }

    /// <summary>Vertice central da triangular (mu = 1).</summary>
    public double B { get; init; }

    /// <summary>Vertice direito da triangular (mu = 0).</summary>
    public double C { get; init; }
}
