using ALE.ACS.Engine.Abstractions;
using ALE.ACS.Engine.Cascade;
using ALE.ACS.Engine.ProcessVariables;

namespace ALE.ACS.Engine.Combination;

/// <summary>
/// Especificacao de um controlador PID+Fuzzy. O PID e o motor base; a camada
/// fuzzy ajusta o PID conforme a CombinationStrategy selecionada.
/// </summary>
public sealed class PidFuzzySpec : IControllerSpec
{
    /// <summary>Motor PID interno (base).</summary>
    public required PidSpec InnerPid { get; init; }

    /// <summary>Estrategia de combinacao. Default: GainScheduling.</summary>
    public CombinationStrategy Strategy { get; init; } = CombinationStrategy.GainScheduling;

    /// <summary>Termos linguisticos da camada fuzzy (MFs triangulares do erro).</summary>
    public IReadOnlyList<FuzzyAdjustmentTerm> FuzzyTerms { get; init; } = [];

    /// <summary>Regras Sugeno da camada fuzzy (termo -> constante de ajuste).</summary>
    public IReadOnlyList<FuzzyAdjustmentRule> FuzzyRules { get; init; } = [];

    /// <summary>Ganho aplicado ao ajuste fuzzy.</summary>
    public double FuzzyGain { get; init; } = 1.0;

    // --- IControllerSpec: delega ao PID interno ---
    public ControllerKind Kind => ControllerKind.Pid;
    public string Name => InnerPid.Name + "+Fuzzy";
    public ProcessVariable Setpoint => InnerPid.Setpoint;
    public ProcessVariable Manipulated => InnerPid.Manipulated;
    public ProcessVariable Controlled => InnerPid.Controlled;
    public IReadOnlyList<ProcessVariable> Disturbances => InnerPid.Disturbances;
    public TimeSpan ScanTime => InnerPid.ScanTime;

    public IControllerDesign Design()
    {
        var pidDesign = InnerPid.Design();
        var summary = $"{Name} [{Strategy}] fuzzy={FuzzyRules.Count}regras | {pidDesign.Summary}";
        return new PidFuzzyDesign(pidDesign.IsValid, Strategy, FuzzyRules.Count, summary);
    }
}

/// <summary>Design pre-computado do PID+Fuzzy.</summary>
public sealed record PidFuzzyDesign(
    bool IsValid,
    CombinationStrategy Strategy,
    int RuleCount,
    string Summary) : IControllerDesign
{
    bool IControllerDesign.IsValid => IsValid;
    string IControllerDesign.Summary => Summary;
}
