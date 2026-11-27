namespace ALE.ACS.Engine.Abstractions;

/// <summary>
/// Strategy for combination controllers (Fuzzy+MPC, PID+Fuzzy).
/// Each combination Spec validates which strategies are legal.
/// </summary>
public enum CombinationStrategy
{
    /// <summary>
    /// Fuzzy adjusts MPC weights/horizons online. (Fuzzy+MPC only)
    /// </summary>
    Adaptive,

    /// <summary>
    /// Fuzzy tunes PID gains (Kp/Ti/Td) online. (PID+Fuzzy only)
    /// </summary>
    GainScheduling,

    /// <summary>
    /// Fuzzy generates setpoint for the second motor (cascade outer loop).
    /// (Both Fuzzy+MPC and PID+Fuzzy)
    /// </summary>
    Supervisory,

    /// <summary>
    /// Fuzzy output feeds MPC as warm-start or MV band. (Fuzzy+MPC only)
    /// </summary>
    Hybridized,

    /// <summary>
    /// Fuzzy computes feed-forward compensation added to PID output. (PID+Fuzzy only)
    /// </summary>
    FeedForward,

    /// <summary>
    /// Fuzzy switches between the two commands. Criterion defined by SelectorCriterion.
    /// (Both)
    /// </summary>
    Selector
}