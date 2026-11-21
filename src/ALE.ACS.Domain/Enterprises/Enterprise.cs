using System.Collections.ObjectModel;
using ALE.ACS.Domain.Common.Base;
using ALE.ACS.Domain.Common.Results;

namespace ALE.ACS.Domain.Enterprises;

/// <summary>
/// Representa uma empresa (workspace) do ALE Advanced Control Studio.
/// </summary>
/// <remarks>
/// Aggregate root de topo. Funciona como o contêiner lógico que agrupa
/// projetos de engenharia, no estilo "TIA Portal Project Tree".
/// Os projetos são referenciados por (Name, FileName) — Project já existe
/// como aggregate root autônomo com persistência própria, e Enterprise
/// apenas cataloga quais projetos pertencem a esta empresa.
/// </remarks>
public sealed class Enterprise : AggregateRoot
{
    private readonly ObservableCollection<ProjectEntry> _projects = [];

    private Enterprise()
    {
    }

    /// <summary>
    /// Caminho do arquivo da empresa (.aleacs-enterprise).
    /// </summary>
    public string? FileName { get; private set; }

    /// <summary>
    /// Indica se existem alterações pendentes de gravação.
    /// </summary>
    public bool IsDirty { get; private set; }

    /// <summary>
    /// Projetos catalogados nesta empresa.
    /// </summary>
    public IReadOnlyCollection<ProjectEntry> Projects => _projects;

    /// <summary>
    /// Cria uma nova empresa.
    /// </summary>
    /// <param name="name">Nome da empresa.</param>
    /// <returns>Resultado da criação.</returns>
    public static Result<Enterprise> Create(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result<Enterprise>.Failure(
                "O nome da empresa é obrigatório.");
        }

        var enterprise = new Enterprise
        {
            IsDirty = true
        };

        enterprise.Rename(name);

        return Result<Enterprise>.Success(enterprise);
    }

    /// <summary>
    /// Define o caminho do arquivo da empresa.
    /// </summary>
    /// <param name="fileName">Caminho do arquivo.</param>
    public void SetFileName(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        FileName = fileName;
    }

    /// <summary>
    /// Marca a empresa como salva.
    /// </summary>
    public void MarkAsSaved()
    {
        IsDirty = false;
    }

    /// <summary>
    /// Marca a empresa como alterada.
    /// </summary>
    public void MarkAsModified()
    {
        IsDirty = true;
    }

    // ===== Projetos =====

    /// <summary>
    /// Cataloga um projeto na empresa.
    /// </summary>
    /// <param name="projectName">Nome do projeto.</param>
    /// <param name="projectFileName">Caminho do arquivo do projeto.</param>
    public Result<ProjectEntry> AddProject(string projectName, string projectFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectName);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectFileName);

        if (_projects.Any(p => string.Equals(
            p.Name, projectName, StringComparison.OrdinalIgnoreCase)))
        {
            return Result<ProjectEntry>.Failure(
                $"Já existe um projeto catalogado como '{projectName}' nesta empresa.");
        }

        var entry = new ProjectEntry(Guid.NewGuid(), projectName, projectFileName, DateTime.UtcNow);

        _projects.Add(entry);
        MarkAsModified();

        return Result<ProjectEntry>.Success(entry);
    }

    /// <summary>
    /// Remove um projeto do catálogo da empresa pelo nome.
    /// </summary>
    public bool RemoveProject(string projectName)
    {
        var entry = _projects.FirstOrDefault(p => string.Equals(
            p.Name, projectName, StringComparison.OrdinalIgnoreCase));

        if (entry is null)
        {
            return false;
        }

        _projects.Remove(entry);
        MarkAsModified();

        return true;
    }

    /// <summary>
    /// Localiza um projeto catalogado pelo nome (case-insensitive).
    /// </summary>
    public ProjectEntry? FindProject(string projectName)
        => _projects.FirstOrDefault(p => string.Equals(
            p.Name, projectName, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Referência a um projeto catalogado em uma empresa.
/// </summary>
/// <remarks>
/// Record imutável. Não é uma entidade — é apenas um value object
/// que aponta para um aggregate Project persistido em outro arquivo.
/// </remarks>
public sealed record ProjectEntry(
    Guid Id,
    string Name,
    string FileName,
    DateTime AddedAt);
