using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using ALE.ACS.Application.EventBus;
using ALE.ACS.Application.EventBus.Events;
using ALE.ACS.Application.Interfaces;
using ALE.ACS.Domain.Common.Results;
using ALE.ACS.Domain.Variables;

namespace ALE.ACS.Application.Variables;

/// <summary>
/// Implementação padrão de <see cref="IVariableService"/>.
/// </summary>
/// <remarks>
/// Mantém um índice concorrente TestId → ObservableCollection{Variable}.
/// Usa ConcurrentDictionary por segurança mesmo que a UI faça churn
/// rápido de testes durante edição.
/// </remarks>
public sealed class VariableService : IVariableService
{
    private readonly IEventBus _eventBus;
    private readonly ConcurrentDictionary<Guid, ObservableCollection<Variable>> _index = new();

    public VariableService(IEventBus eventBus)
    {
        _eventBus = eventBus;
    }

    /// <inheritdoc />
    public IReadOnlyCollection<Variable> VariablesFor(Guid testId)
    {
        if (_index.TryGetValue(testId, out var collection))
        {
            return collection;
        }

        return Array.Empty<Variable>();
    }

    /// <inheritdoc />
    public Result<Variable> Create(
        Guid testId,
        string name,
        VariableDataType dataType,
        string? address = null,
        string? unit = null)
    {
        if (testId == Guid.Empty)
        {
            return Result<Variable>.Failure(
                "Id do teste é obrigatório para criar uma variável.");
        }

        var result = Variable.Create(name, dataType, address, unit);

        if (!result.IsSuccess || result.Value is null)
        {
            return result;
        }

        var collection = _index.GetOrAdd(testId, _ => new ObservableCollection<Variable>());

        // Guarda de unicidade dentro do teste
        if (collection.Any(v => string.Equals(
            v.Name, result.Value.Name, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<Variable>.Failure(
                $"Já existe uma variável chamada '{result.Value.Name}' neste teste.");
        }

        collection.Add(result.Value);

        _eventBus.Publish(new VariableCreatedEvent(
            result.Value.Id,
            result.Value.Name,
            testId));

        return result;
    }

    /// <inheritdoc />
    public bool Remove(Guid testId, Guid variableId)
    {
        if (!_index.TryGetValue(testId, out var collection))
        {
            return false;
        }

        var variable = collection.FirstOrDefault(v => v.Id == variableId);

        if (variable is null)
        {
            return false;
        }

        collection.Remove(variable);

        _eventBus.Publish(new VariableRemovedEvent(variableId, testId));

        return true;
    }

    /// <inheritdoc />
    public bool SetValue(Guid testId, Guid variableId, string value)
    {
        if (!_index.TryGetValue(testId, out var collection))
        {
            return false;
        }

        var variable = collection.FirstOrDefault(v => v.Id == variableId);

        if (variable is null)
        {
            return false;
        }

        variable.SetValue(value);

        return true;
    }

    /// <inheritdoc />
    public void ClearForTest(Guid testId)
    {
        if (_index.TryRemove(testId, out var collection))
        {
            foreach (var variable in collection)
            {
                _eventBus.Publish(new VariableRemovedEvent(variable.Id, testId));
            }
        }
    }

    /// <inheritdoc />
    public void ClearAll()
    {
        foreach (var pair in _index)
        {
            foreach (var variable in pair.Value)
            {
                _eventBus.Publish(new VariableRemovedEvent(variable.Id, pair.Key));
            }
        }

        _index.Clear();
    }
}
