using System.Collections.ObjectModel;
using ALE.ACS.Application.EventBus;
using ALE.ACS.Application.EventBus.Events;
using ALE.ACS.Application.Interfaces;
using ALE.ACS.Domain.Common.Results;
using ALE.ACS.Domain.Tests;

namespace ALE.ACS.Application.Tests;

/// <summary>
/// Implementação padrão de <see cref="ITestService"/>.
/// </summary>
public sealed class TestService : ITestService
{
    private readonly IEventBus _eventBus;
    private readonly ObservableCollection<Test> _tests = [];

    public TestService(IEventBus eventBus)
    {
        _eventBus = eventBus;
    }

    /// <inheritdoc />
    public IReadOnlyCollection<Test> Tests => _tests;

    /// <inheritdoc />
    public Result<Test> Create(string name, Guid projectId)
    {
        var result = Test.Create(name, projectId);

        if (!result.IsSuccess || result.Value is null)
        {
            return result;
        }

        _tests.Add(result.Value);

        _eventBus.Publish(new TestCreatedEvent(
            result.Value.Id,
            result.Value.Name,
            projectId));

        return result;
    }

    /// <inheritdoc />
    public bool Remove(Guid testId)
    {
        var test = _tests.FirstOrDefault(t => t.Id == testId);

        if (test is null)
        {
            return false;
        }

        _tests.Remove(test);

        _eventBus.Publish(new TestRemovedEvent(testId, test.ProjectId));

        return true;
    }

    /// <inheritdoc />
    public Test? Find(string name)
        => _tests.FirstOrDefault(t => string.Equals(
            t.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    public void ClearForProject()
    {
        var removedIds = _tests.Select(t => (t.Id, t.ProjectId)).ToList();
        _tests.Clear();

        foreach (var (id, projectId) in removedIds)
        {
            _eventBus.Publish(new TestRemovedEvent(id, projectId));
        }
    }

    /// <inheritdoc />
    public void Load(IEnumerable<Test> tests)
    {
        _tests.Clear();

        foreach (var test in tests)
        {
            _tests.Add(test);
        }
    }
}
