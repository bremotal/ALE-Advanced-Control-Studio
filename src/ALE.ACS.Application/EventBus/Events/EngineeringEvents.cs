namespace ALE.ACS.Application.EventBus.Events;

/// <summary>
/// Evento publicado quando uma empresa é criada.
/// </summary>
public sealed record EnterpriseCreatedEvent(string EnterpriseName);

/// <summary>
/// Evento publicado quando um projeto é catalogado em uma empresa.
/// </summary>
public sealed record ProjectCatalogedEvent(string ProjectName, string ProjectFileName);

/// <summary>
/// Evento publicado quando um teste é criado dentro de um projeto.
/// </summary>
public sealed record TestCreatedEvent(Guid TestId, string TestName, Guid ProjectId);

/// <summary>
/// Evento publicado quando um teste é removido de um projeto.
/// </summary>
public sealed record TestRemovedEvent(Guid TestId, Guid ProjectId);

/// <summary>
/// Evento publicado quando uma variável é criada dentro de um teste.
/// </summary>
public sealed record VariableCreatedEvent(Guid VariableId, string VariableName, Guid TestId);

/// <summary>
/// Evento publicado quando uma variável é removida de um teste.
/// </summary>
public sealed record VariableRemovedEvent(Guid VariableId, Guid TestId);
