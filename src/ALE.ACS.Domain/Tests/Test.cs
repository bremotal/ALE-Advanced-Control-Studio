using System.Collections.ObjectModel;
using ALE.ACS.Domain.Common.Base;
using ALE.ACS.Domain.Common.Results;
using ALE.ACS.Domain.Variables;

namespace ALE.ACS.Domain.Tests;

/// <summary>
/// Representa um teste (cenário de validação) dentro de um projeto do
/// ALE Advanced Control Studio.
/// </summary>
/// <remarks>
/// Aggregate root. Contém uma lista de <see cref="Variable"/> (TAG/IO/etc.)
/// que serão usadas nos cenários de simulação e validação do controlador.
/// O Id do projeto pai é armazenado por referência (chave externa) para
/// manter o agregado isolado — o Project não conhece Test.
/// </remarks>
public sealed class Test : AggregateRoot
{
    private readonly ObservableCollection<Variable> _variables = [];

    private Test()
    {
    }

    /// <summary>
    /// Id do projeto ao qual este teste pertence.
    /// </summary>
    public Guid ProjectId { get; private set; }

    /// <summary>
    /// Indica se existem alterações pendentes de gravação.
    /// </summary>
    public bool IsDirty { get; private set; }

    /// <summary>
    /// Variáveis (TAG/IO/SP/MV/PV) pertencentes a este teste.
    /// </summary>
    public IReadOnlyCollection<Variable> Variables => _variables;

    /// <summary>
    /// Cria um novo teste vinculado a um projeto.
    /// </summary>
    /// <param name="name">Nome do teste.</param>
    /// <param name="projectId">Id do projeto pai.</param>
    /// <returns>Resultado da criação.</returns>
    public static Result<Test> Create(string name, Guid projectId)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<Test>.Failure(
                "O nome do teste é obrigatório.");
        }

        if (projectId == Guid.Empty)
        {
            return Result<Test>.Failure(
                "O id do projeto é obrigatório para criar um teste.");
        }

        var test = new Test
        {
            ProjectId = projectId,
            IsDirty = true
        };

        test.Rename(name);

        return Result<Test>.Success(test);
    }

    /// <summary>
    /// Marca o teste como salvo.
    /// </summary>
    public void MarkAsSaved()
    {
        IsDirty = false;
    }

    /// <summary>
    /// Marca o teste como alterado.
    /// </summary>
    public void MarkAsModified()
    {
        IsDirty = true;
    }

    // ===== Variáveis =====

    /// <summary>
    /// Adiciona uma variável ao teste.
    /// </summary>
    /// <param name="name">Nome técnico da variável (ex.: "TT_101").</param>
    /// <param name="dataType">Tipo de dado.</param>
    /// <param name="address">Endereço físico/opcional (ex.: "%IW0").</param>
    /// <param name="unit">Unidade de engenharia (ex.: "°C").</param>
    public Result<Variable> AddVariable(
        string name,
        VariableDataType dataType,
        string? address = null,
        string? unit = null)
    {
        if (_variables.Any(v => string.Equals(
            v.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<Variable>.Failure(
                $"Já existe uma variável chamada '{name}' neste teste.");
        }

        var result = Variable.Create(name, dataType, address, unit);

        if (!result.IsSuccess || result.Value is null)
        {
            return result;
        }

        _variables.Add(result.Value);
        MarkAsModified();

        return result;
    }

    /// <summary>
    /// Remove uma variável do teste pelo id.
    /// </summary>
    public bool RemoveVariable(Guid variableId)
    {
        var variable = _variables.FirstOrDefault(v => v.Id == variableId);

        if (variable is null)
        {
            return false;
        }

        _variables.Remove(variable);
        MarkAsModified();

        return true;
    }

    /// <summary>
    /// Localiza uma variável pelo nome (case-insensitive).
    /// </summary>
    public Variable? FindVariable(string name)
        => _variables.FirstOrDefault(v => string.Equals(
            v.Name, name, StringComparison.OrdinalIgnoreCase));
}
