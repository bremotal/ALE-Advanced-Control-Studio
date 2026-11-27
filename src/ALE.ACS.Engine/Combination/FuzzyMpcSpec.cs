using ALE.ACS.Engine.Abstractions;
using ALE.ACS.Engine.Mpc;
using ALE.ACS.Engine.ProcessVariables;

namespace ALE.ACS.Engine.Combination;

/// <summary>
/// Especificacao de um controlador Fuzzy+MPC. O MPC e o motor base; a camada
/// fuzzy ajusta o MPC conforme a CombinationStrategy selecionada.
/// </summary>
public sealed class FuzzyMpcSpec : IControllerSpec
{
    /// <summary>Motor MPC interno (base).</summary>
    public required MpcSpec InnerMpc { get; init; }

    /// <summary>Estrategia de combinacao. Default: Supervisory.</summary>
    public CombinationStrategy Strategy { get; init; } = CombinationStrategy.Supervisory;

    /// <summary>Termos linguisticos da camada fuzzy (MFs triangulares do erro).</summary>
    public IReadOnlyList<FuzzyAdjustmentTerm> FuzzyTerms { get; init; } = [];

    /// <summary>Regras Sugeno da camada fuzzy (termo -> constante de ajuste).</summary>
    public IReadOnlyList<FuzzyAdjustmentRule> FuzzyRules { get; init; } = [];

    /// <summary>Ganho aplicado ao ajuste fuzzy (escala a influencia do fuzzy).</summary>
    public double FuzzyGain { get; init; } = 1.0;

    // --- IControllerSpec: delega ao MPC interno ---
    public ControllerKind Kind => ControllerKind.Mpc;
    public string Name => InnerMpc.Name + "+Fuzzy";
    public ProcessVariable Setpoint => InnerMpc.Setpoint;
    public ProcessVariable Manipulated => InnerMpc.Manipulated;
    public ProcessVariable Controlled => InnerMpc.Controlled;
    public IReadOnlyList<ProcessVariable> Disturbances => InnerMpc.Disturbances;
    public TimeSpan ScanTime => InnerMpc.ScanTime;

    public IControllerDesign Design()
    {
        var mpcDesign = InnerMpc.Design();
        var summary = $"{Name} [{Strategy}] fuzzy={FuzzyRules.Count}regras | {mpcDesign.Summary}";
        return new FuzzyMpcDesign(mpcDesign.IsValid, Strategy, FuzzyRules.Count, summary);
    }
}

/// <summary>Design pre-computado do Fuzzy+MPC.</summary>
public sealed record FuzzyMpcDesign(
    bool IsValid,
    CombinationStrategy Strategy,
    int RuleCount,
    string Summary) : IControllerDesign
{
    bool IControllerDesign.IsValid => IsValid;
    string IControllerDesign.Summary => Summary;
}
