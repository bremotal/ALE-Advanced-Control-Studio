using ALE.ACS.Domain.Common.Results;
using ALE.ACS.Domain.Enterprises;

namespace ALE.ACS.Application.Interfaces;

/// <summary>
/// Serviço de aplicação responsável pelo gerenciamento de empresas
/// (workspaces de topo da árvore TIA Portal).
/// </summary>
/// <remarks>
/// Mantém a empresa ativa em memória (single-user, single-enterprise
/// por sessão). A persistência é feita sob demanda pelo caller
/// (MainWindowViewModel.SaveEnterprise) — o serviço só resolve
/// as operações de domínio e publica eventos via IEventBus.
/// </remarks>
public interface IEnterpriseService
{
    /// <summary>
    /// Empresa ativa na sessão atual (pode ser null).
    /// </summary>
    Enterprise? Current { get; }

    /// <summary>
    /// Cria uma nova empresa e a define como ativa.
    /// </summary>
    /// <param name="name">Nome da empresa.</param>
    /// <returns>Resultado da criação com a empresa criada.</returns>
    Result<Enterprise> Create(string name);

    /// <summary>
    /// Cataloga um projeto existente na empresa ativa.
    /// </summary>
    /// <param name="projectName">Nome do projeto.</param>
    /// <param name="projectFileName">Caminho do arquivo do projeto.</param>
    /// <returns>Resultado da catalogação.</returns>
    Result<ProjectEntry> CatalogProject(string projectName, string projectFileName);

    /// <summary>
    /// Remove um projeto do catálogo da empresa ativa.
    /// </summary>
    bool RemoveProject(string projectName);

    /// <summary>
    /// Fecha a empresa ativa (limpa o estado em memória).
    /// Não persiste — chame Save antes se necessário.
    /// </summary>
    void Close();
}
