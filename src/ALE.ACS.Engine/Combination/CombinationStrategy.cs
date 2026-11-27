namespace ALE.ACS.Engine.Combination;

/// <summary>
/// Estrategias de combinacao entre dois controladores (ex.: Fuzzy+MPC, PID+Fuzzy).
/// Cada estrategia define como a camada fuzzy ajusta o motor base (MPC ou PID).
/// </summary>
public enum CombinationStrategy
{
    /// <summary>
    /// Fuzzy ajusta parametros internos do motor em runtime.
    /// FuzzyMpc: ajusta erro visto pelo MPC (agressividade).
    /// PidFuzzy: ajusta Kp/Ti/Td (gain scheduling dinamico).
    /// </summary>
    Adaptive,

    /// <summary>
    /// Fuzzy atua como supervisor: computa fator de correcao aplicado a saida do motor.
    /// MV_final = MV_motor * (1 + ajuste_fuzzy).
    /// </summary>
    Supervisory,

    /// <summary>
    /// Fuzzy ajusta o setpoint alimentado ao motor (shift do alvo).
    /// SP_eff = SP + ajuste_fuzzy.
    /// </summary>
    Hybridized,

    /// <summary>
    /// Fuzzy computa termo de feedforward somado a saida do motor.
    /// MV_final = MV_motor + ff_fuzzy.
    /// (Usado tipicamente com PID+Fuzzy.)
    /// </summary>
    FeedForward,

    /// <summary>
    /// Fuzzy faz gain scheduling: seleciona conjunto de ganhos conforme regiao de operacao.
    /// (Usado tipicamente com PID+Fuzzy; equivalente a Adaptive no contexto PID.)
    /// </summary>
    GainScheduling,

    /// <summary>
    /// Fuzzy atua como seletor: escolhe entre motor e acao fallback (bang-bang / hold).
    /// </summary>
    Selector
}
