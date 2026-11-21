using ALE.ACS.Application.EventBus;
using ALE.ACS.Application.EventBus.Events;
using ALE.ACS.Application.Interfaces;
using ALE.ACS.Domain.Common.Results;
using ALE.ACS.Domain.Enterprises;

namespace ALE.ACS.Application.Enterprises;

/// <summary>
/// Implementação padrão de <see cref="IEnterpriseService"/>.
/// </summary>
/// <remarks>
/// Mantém a empresa ativa em memória. Publica eventos via IEventBus
/// para que a UI (ProjectExplorerViewModel) atualize a árvore.
/// </remarks>
public sealed class EnterpriseService : IEnterpriseService
{
    private readonly IEventBus _eventBus;
    private Enterprise? _current;

    public EnterpriseService(IEventBus eventBus)
    {
        _eventBus = eventBus;
    }

    /// <inheritdoc />
    public Enterprise? Current => _current;

    /// <inheritdoc />
    public Result<Enterprise> Create(string name)
    {
        var result = Enterprise.Create(name);

        if (!result.IsSuccess || result.Value is null)
        {
            return result;
        }

        _current = result.Value;

        _eventBus.Publish(new EnterpriseCreatedEvent(result.Value.Name));

        return result;
    }

    /// <inheritdoc />
    public Result<ProjectEntry> CatalogProject(string projectName, string projectFileName)
    {
        if (_current is null)
        {
            return Result<ProjectEntry>.Failure(
                "Nenhuma empresa ativa. Crie ou abra uma empresa primeiro.");
        }

        var result = _current.AddProject(projectName, projectFileName);

        if (!result.IsSuccess || result.Value is null)
        {
            return result;
        }

        _eventBus.Publish(new ProjectCatalogedEvent(projectName, projectFileName));

        return result;
    }

    /// <inheritdoc />
    public bool RemoveProject(string projectName)
    {
        if (_current is null)
        {
            return false;
        }

        return _current.RemoveProject(projectName);
    }

    /// <inheritdoc />
    public void Close()
    {
        _current = null;
    }
}
