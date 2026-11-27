using ALE.ACS.Engine.Abstractions;
using ALE.ACS.Engine.Cascade;
using ALE.ACS.Engine.Core;
using ALE.ACS.Engine.Fuzzy;
using ALE.ACS.Engine.ProcessVariables;
using SC = ALE.ACS.Engine.Abstractions.SelectorCriterion;

namespace ALE.ACS.Engine.PidFuzzy;

/// <summary>
/// Spec for PID + Fuzzy combination controller.
/// Legal strategies: GainScheduling, Supervisory, FeedForward, Selector.
/// </summary>
public sealed class PidFuzzySpec : IControllerSpec
{
    public required string Name { get; init; }
    public required FuzzyController FuzzyLayer { get; init; }
    public required PidSpec PidLayer { get; init; }
    public CombinationStrategy Strategy { get; init; } = CombinationStrategy.GainScheduling;
    public SelectorCriterion? SelectorCriterion { get; init; }
    public double? ThresholdValue { get; init; }

    public ControllerKind Kind => ControllerKind.PidFuzzy;
    public ProcessVariable Setpoint => PidLayer.Setpoint;
    public ProcessVariable Manipulated => PidLayer.Manipulated;
    public ProcessVariable Controlled => PidLayer.Controlled;
    public IReadOnlyList<ProcessVariable> Disturbances => PidLayer.Disturbances;
    public TimeSpan ScanTime => PidLayer.ScanTime;

    public IControllerDesign Design()
    {
        var pidDesign = PidLayer.Design();
        var fuzzyValid = FuzzyLayer.Rules.Count > 0;

        var strategyValid = Strategy is CombinationStrategy.GainScheduling
            or CombinationStrategy.Supervisory
            or CombinationStrategy.FeedForward
            or CombinationStrategy.Selector;

        var selectorValid = Strategy != CombinationStrategy.Selector
            || SelectorCriterion.HasValue;

        var thresholdValid = SelectorCriterion != SC.Threshold
            || ThresholdValue.HasValue;

        var valid = strategyValid && selectorValid && thresholdValid
            && fuzzyValid && pidDesign.IsValid;

        var summary = $"PID+Fuzzy ({Strategy}): Fuzzy({FuzzyLayer.EngineType}, {FuzzyLayer.Rules.Count} rules) + "
            + $"PID(Kp={PidLayer.Kp:F3}, Ti={PidLayer.Ti:F1}s, Td={PidLayer.Td:F1}s)";

        if (!strategyValid) summary += " [INVALID STRATEGY]";
        if (!selectorValid) summary += " [MISSING SELECTOR CRITERION]";
        if (!thresholdValid) summary += " [MISSING THRESHOLD VALUE]";

        return new PidFuzzyDesign(valid, summary);
    }
}

public sealed record PidFuzzyDesign(bool IsValid, string Summary) : IControllerDesign
{
    bool IControllerDesign.IsValid => IsValid;
    string IControllerDesign.Summary => Summary;
}