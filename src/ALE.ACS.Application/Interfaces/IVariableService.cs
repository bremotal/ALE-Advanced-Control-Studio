using ALE.ACS.Domain.Common.Results;
using ALE.ACS.Domain.Variables;

namespace ALE.ACS.Application.Interfaces;

/// <summary>
/// Serviço de aplicação responsável pelas variáveis (TAG/IO) dos testes.
/// </summary>
/// <remarks>
/// Mantém um índice em memória: TestId → lista de variáveis.
/// O caller é responsável por persistir junto com o teste/projeto.
/// </remarks>
public interface IVariableService
{
    /// <summary>
    /// Enumera as variáveis de um teste.
    /// </summary>
    IReadOnlyCollection<Variable> VariablesFor(Guid testId);

    /// <summary>
    /// Cria uma variável em um teste.
    /// </summary>
    /// <param name="testId">Id do teste pai.</param>
    /// <param name="name">Nome técnico.</param>
    /// <param name="dataType">Tipo de dado.</param>
    /// <param name="address">Endereço opcional.</param>
    /// <param name="unit">Unidade opcional.</param>
    /// <returns>Resultado da criação.</returns>
    Result<Variable> Create(
        Guid testId,
        string name,
        VariableDataType dataType,
        string? address = null,
        string? unit = null);

    /// <summary>
    /// Remove uma variável de um teste.
    /// </summary>
    bool Remove(Guid testId, Guid variableId);

    /// <summary>
    /// Atualiza o valor de uma variável.
    /// </summary>
    bool SetValue(Guid testId, Guid variableId, string value);

    /// <summary>
    /// Limpa as variáveis de um teste (usado ao remover o teste).
    /// </summary>
    void ClearForTest(Guid testId);

    /// <summary>
    /// Limpa todas as variáveis (usado ao fechar projeto).
    /// </summary>
    void ClearAll();
}
