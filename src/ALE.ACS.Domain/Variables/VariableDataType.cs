namespace ALE.ACS.Domain.Variables;

/// <summary>
/// Tipos de dado suportados por uma <see cref="Variable"/>.
/// </summary>
/// <remarks>
/// Cobertura deliberadamente enxuta para a primeira iteração do
/// redesign TIA Portal. Tipos adicionais podem ser adicionados
/// sem quebrar persistência JSON (enum serializa por nome).
/// </remarks>
public enum VariableDataType
{
    /// <summary>
    /// Variável booleana (digital): true/false, 0/1.
    /// </summary>
    Bool = 0,

    /// <summary>
    /// Inteiro com sinal de 16 bits.
    /// </summary>
    Int = 1,

    /// <summary>
    /// Ponto flutuante de precisão simples (IEEE 754).
    /// </summary>
    Real = 2,

    /// <summary>
    /// String de tamanho variável.
    /// </summary>
    String = 3,

    /// <summary>
    /// Cronômetro (timer) — tipo especial para lógica ladder/SCL.
    /// </summary>
    Timer = 4,

    /// <summary>
    /// Contador — tipo especial para lógica ladder/SCL.
    /// </summary>
    Counter = 5
}
