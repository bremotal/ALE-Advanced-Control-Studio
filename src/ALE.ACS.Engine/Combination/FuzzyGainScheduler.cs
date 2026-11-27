namespace ALE.ACS.Engine.Combination;

/// <summary>
/// Avaliador fuzzy Sugeno auto-contido para a camada de ajuste das combinacoes.
/// NAO depende do FuzzyController nem do MamdaniInferenceEngine (que e stub no repo).
/// Computa: saida = SOMA(mu_i * output_i) / SOMA(mu_i) - media ponderada Sugeno.
/// </summary>
/// <remarks>
/// Usado por FuzzyMpcController e PidFuzzyController para computar o ajuste fuzzy
/// a partir do erro (SP - PV). Retorna 0.0 se nenhuma regra dispara.
/// </remarks>
public sealed class FuzzyGainScheduler
{
    private readonly FuzzyAdjustmentTerm[] _terms;
    private readonly FuzzyAdjustmentRule[] _rules;

    public FuzzyGainScheduler(
        IReadOnlyList<FuzzyAdjustmentTerm> terms,
        IReadOnlyList<FuzzyAdjustmentRule> rules)
    {
        _terms = (terms ?? []).ToArray();
        _rules = (rules ?? []).ToArray();
    }

    /// <summary>Avalia o escalonador para a entrada crisp fornecida.</summary>
    public double Evaluate(double input)
    {
        double weightedSum = 0.0;
        double sum = 0.0;

        foreach (var rule in _rules)
        {
            var term = Array.Find(_terms, t => string.Equals(t.Name, rule.Antecedent, StringComparison.OrdinalIgnoreCase));
            if (term is null) continue;

            double mu = Triangular(input, term.A, term.B, term.C);
            if (mu <= 0.0) continue;

            weightedSum += mu * rule.Output;
            sum += mu;
        }

        return sum > 1e-9 ? weightedSum / sum : 0.0;
    }

    /// <summary>Funcao de pertinencia triangular: 0 fora de [a,c], 1 em b, linear entre.</summary>
    private static double Triangular(double x, double a, double b, double c)
    {
        if (Math.Abs(a - c) < 1e-12)
            return Math.Abs(x - b) < 1e-9 ? 1.0 : 0.0;
        if (x <= a || x >= c) return 0.0;
        if (Math.Abs(x - b) < 1e-9) return 1.0;
        return x < b ? (x - a) / (b - a) : (c - x) / (c - b);
    }
}
