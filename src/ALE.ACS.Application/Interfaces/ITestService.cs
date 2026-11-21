using ALE.ACS.Domain.Common.Results;
using ALE.ACS.Domain.Tests;

namespace ALE.ACS.Application.Interfaces;

/// <summary>
/// Serviço de aplicação responsável pelos testes (cenários de validação)
/// de um projeto.
/// </summary>
/// <remarks>
/// Mantém em memória os testes do projeto ativo. O caller é responsável
/// por chamar <c>ClearForProject</c> quando o projeto muda e por persistir
/// a lista ao salvar o projeto.
/// </remarks>
public interface ITestService
{
    /// <summary>
    /// Testes do projeto ativo (somente leitura).
    /// </summary>
    IReadOnlyCollection<Test> Tests { get; }

    /// <summary>
    /// Cria um novo teste vinculado ao projeto ativo.
    /// </summary>
    /// <param name="name">Nome do teste.</param>
    /// <param name="projectId">Id do projeto pai.</param>
    /// <returns>Resultado da criação.</returns>
    Result<Test> Create(string name, Guid projectId);

    /// <summary>
    /// Remove um teste pelo id.
    /// </summary>
    bool Remove(Guid testId);

    /// <summary>
    /// Localiza um teste pelo nome (case-insensitive).
    /// </summary>
    Test? Find(string name);

    /// <summary>
    /// Limpa todos os testes (usado ao fechar/abrir projeto).
    /// </summary>
    void ClearForProject();

    /// <summary>
    /// Recarrega a coleção a partir de uma lista persistida.
    /// Usado ao abrir um projeto existente.
    /// </summary>
    void Load(IEnumerable<Test> tests);
}
