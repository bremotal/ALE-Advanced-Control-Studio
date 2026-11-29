using System.ComponentModel;
using System.Runtime.CompilerServices;
using ALE.ACS.Engine.Combination;

namespace ALE.ACS.Engine.TechnologyObjects;

/// <summary>
/// Tipo de controlador instalado num Technology Object.
/// Substitui o antigo enum TesterMotor (preservando os mesmos valores, apenas
/// renomeado e movido para o namespace TechnologyObjects). A Fase 4 ira
/// substituir isto por uma referencia LibraryType + Version.
/// </summary>
public enum ControladorType
{
    MpcPuro,
    FuzzyPuro,
    PidPuro,
    FuzzyMpc,
    PidFuzzy
}

/// <summary>
/// Acao do controlador. Determina a direcao da MV em funcao do erro.
/// Direta  (MV sobe quando PV abaixo do SP): aquecimento, vazao de recheio.
/// Reversa (MV sobe quando PV acima do SP): resfriamento, vazao de dreno.
///
/// Migrado de ALE.ACS.Presentation.Services.Models.ControlAction para o
/// namespace TechnologyObjects (a UI continua expondo via alias, ver embaixo).
/// </summary>
public enum ControlAction
{
    Direta,
    Reversa
}

/// <summary>
/// Comportamento da variavel em relacao aos limites Min/Max.
/// Determina quais zonas sao consideradas "ruins" (geram correcao fuzzy).
/// Migrado de FuzzyVariable.VariableBehavior para o namespace TechnologyObjects.
/// </summary>
public enum VariableBehavior
{
    /// <summary>Ruim acima do maximo E abaixo do minimo.</summary>
    Ambos,
    /// <summary>Ruim somente acima do maximo.</summary>
    SoAcima,
    /// <summary>Ruim somente abaixo do minimo.</summary>
    SoAbaixo
}

/// <summary>
/// Papel de um Technology Object dentro da estacao.
/// Principal = variavel controlada (PV); Auxiliar = peso para o supervisor fuzzy.
/// Substitui o antigo bool FuzzyVariable.IsMain.
/// </summary>
public enum TechnologyObjectRole
{
    Principal,
    Auxiliar
}
