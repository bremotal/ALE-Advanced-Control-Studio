namespace ALE.ACS.Engine.Abstractions;

/// <summary>
/// Criterion for the Selector strategy in combination controllers.
/// Only relevant when CombinationStrategy == Selector.
/// </summary>
public enum SelectorCriterion
{
    /// <summary>
    /// Numeric threshold on a PV (e.g., |error| > X uses second motor, else Fuzzy).
    /// </summary>
    Threshold,

    /// <summary>
    /// A fuzzy confidence variable decides the switching/blending.
    /// </summary>
    FuzzyRule,

    /// <summary>
    /// Operator switches manually via tester.
    /// </summary>
    Manual
}