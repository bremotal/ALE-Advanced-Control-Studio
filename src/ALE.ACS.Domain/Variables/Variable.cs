using ALE.ACS.Domain.Common.Base;
using ALE.ACS.Domain.Common.Results;

namespace ALE.ACS.Domain.Variables;

/// <summary>
/// Representa uma variável de processo (TAG/IO/SP/MV/PV) pertencente
/// a um teste do ALE Advanced Control Studio.
/// </summary>
/// <remarks>
/// Entity (não aggregate root). Seu ciclo de vida está vinculado ao
/// <c>Test</c> que a contém. O <c>Value</c> é armazenado como string
/// para acomodar qualquer <see cref="VariableDataType"/> sem polí-
/// morphism na camada de domínio — a conversão acontece na borda
/// (Application/UI).
/// </remarks>
public sealed class Variable : EntityBase
{
    private Variable()
    {
    }

    /// <summary>
    /// Endereço físico/opcional da variável (ex.: "%IW0", "%QW2").
    /// Pode ser vazio para variáveis internas (sem mapeamento direto a I/O).
    /// </summary>
    public string Address { get; private set; } = string.Empty;

    /// <summary>
    /// Tipo de dado da variável.
    /// </summary>
    public VariableDataType DataType { get; private set; }

    /// <summary>
    /// Unidade de engenharia (ex.: "°C", "bar", "%", "rpm").
    /// Pode ser vazia para variáveis adimensionais.
    /// </summary>
    public string Unit { get; private set; } = string.Empty;

    /// <summary>
    /// Valor atual da variável, serializado como string.
    /// A conversão para o tipo nativo é responsabilidade da borda.
    /// </summary>
    public string Value { get; private set; } = string.Empty;

    /// <summary>
    /// Indica se a variável é somente leitura (modo monitor).
    /// </summary>
    public bool IsReadOnly { get; private set; }

    /// <summary>
    /// Cria uma nova variável.
    /// </summary>
    /// <param name="name">Nome técnico (ex.: "TT_101").</param>
    /// <param name="dataType">Tipo de dado.</param>
    /// <param name="address">Endereço físico opcional.</param>
    /// <param name="unit">Unidade de engenharia opcional.</param>
    /// <returns>Resultado da criação.</returns>
    public static Result<Variable> Create(
        string name,
        VariableDataType dataType,
        string? address = null,
        string? unit = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<Variable>.Failure(
                "O nome da variável é obrigatório.");
        }

        var variable = new Variable
        {
            DataType = dataType,
            Address = address?.Trim() ?? string.Empty,
            Unit = unit?.Trim() ?? string.Empty,
            Value = string.Empty
        };

        variable.Rename(name);

        return Result<Variable>.Success(variable);
    }

    /// <summary>
    /// Define o endereço físico da variável.
    /// </summary>
    public void SetAddress(string? address)
    {
        Address = address?.Trim() ?? string.Empty;
        Touch();
    }

    /// <summary>
    /// Define a unidade de engenharia.
    /// </summary>
    public void SetUnit(string? unit)
    {
        Unit = unit?.Trim() ?? string.Empty;
        Touch();
    }

    /// <summary>
    /// Define o valor atual da variável.
    /// Não há validação de tipo aqui — o chamador é responsável
    /// por serializar corretamente para o <see cref="DataType"/>.
    /// </summary>
    public void SetValue(string? value)
    {
        if (IsReadOnly)
        {
            return;
        }

        Value = value ?? string.Empty;
        Touch();
    }

    /// <summary>
    /// Marca/desmarca a variável como somente leitura.
    /// </summary>
    public void SetReadOnly(bool isReadOnly)
    {
        IsReadOnly = isReadOnly;
        Touch();
    }
}
