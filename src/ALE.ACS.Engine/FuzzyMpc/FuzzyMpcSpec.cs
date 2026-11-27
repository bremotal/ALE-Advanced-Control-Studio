using ALE.ACS.Engine.Abstractions;
using ALE.ACS.Engine.Core;
using ALE.ACS.Engine.Fuzzy;
using ALE.ACS.Engine.Mpc;
using ALE.ACS.Engine.ProcessVariables;
using SC = ALE.ACS.Engine.Abstractions.SelectorCriterion;

namespace ALE.ACS.Engine.FuzzyMpc;

/// <summary>
/// Spec for Fuzzy + MPC combination controller.
/// Legal strategies: Adaptive, Supervisory, Hybridized, Selector.
/// </summary>
public sealed class FuzzyMpcSpec : IControllerSpec
{
    public required string Name { get; init; }
    public required FuzzyController FuzzyLayer { get; init; }
    public required MpcSpec MpcLayer { get; init; }
    public CombinationStrategy Strategy { get; init; } = CombinationStrategy.Supervisory;
    public SelectorCriterion? SelectorCriterion { get; init; }
    public double? ThresholdValue { get; init; }

    public ControllerKind Kind => ControllerKind.FuzzyMpc;
    public ProcessVariable Setpoint => MpcLayer.Setpoint;
    public ProcessVariable Manipulated => MpcLayer.Manipulated;
    public ProcessVariable Controlled => MpcLayer.Controlled;
    public IReadOnlyList<ProcessVariable> Disturbances => MpcLayer.Disturbances;
    public TimeSpan ScanTime => MpcLayer.ScanTime;

    public IControllerDesign Design()
    {
        var mpcDesign = MpcLayer.Design();
        var fuzzyValid = FuzzyLayer.Rules.Count > 0;

        var strategyValid = Strategy is CombinationStrategy.Adaptive
            or CombinationStrategy.Supervisory
            or CombinationStrategy.Hybridized
            or CombinationStrategy.Selector;

        var selectorValid = Strategy != CombinationStrategy.Selector
            || SelectorCriterion.HasValue;

        var thresholdValid = SelectorCriterion != SC.Threshold
            || ThresholdValue.HasValue;

        var valid = strategyValid && selectorValid && thresholdValid
            && fuzzyValid && mpcDesign.IsValid;

        var summary = $"Fuzzy+MPC ({Strategy}): Fuzzy({FuzzyLayer.EngineType}, {FuzzyLayer.Rules.Count} rules) + "
            + $"MPC(Hp={MpcLayer.PredictionHorizon}, Hu={MpcLayer.ControlHorizon})";

        if (!strategyValid) summary += " [INVALID STRATEGY]";
        if (!selectorValid) summary += " [MISSING SELECTOR CRITERION]";
        if (!thresholdValid) summary += " [MISSING THRESHOLD VALUE]";

        return new FuzzyMpcDesign(valid, summary);
    }
}

public sealed record FuzzyMpcDesign(bool IsValid, string Summary) : IControllerDesign
{
    bool IControllerDesign.IsValid => IsValid;
    string IControllerDesign.Summary => Summary;
}