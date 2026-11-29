using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace ALE.ACS.Engine.TechnologyObjects;

/// <summary>
/// Configuracao de hardware da estacao (limites analógicos, escala).
/// Hoje apenas registra a escala 0-100% da MV (OutMin/OutMax global); na Fase 2
/// ira agregar canais analógicos e direcao de acao por canal.
/// </summary>
public class HwConfig : INotifyPropertyChanged
{
    private double _scaleMin = 0.0;
    private double _scaleMax = 100.0;
    private string _units = "%";

    public double ScaleMin { get => _scaleMin; set { _scaleMin = value; OnP(); } }
    public double ScaleMax { get => _scaleMax; set { _scaleMax = value; OnP(); } }
    public string Units { get => _units; set { _units = value; OnP(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}

/// <summary>
/// Station (controlador virtual) - o "PLC" do ALE.ACS. Contem a lista de
/// Technology Objects, a configuracao de hardware e (a partir da Fase 2/3)
/// Program Blocks, Tag Tables e Watch Tables.
///
/// Migracao de FuzzyProject -> AcsProject.Station:
///   FuzzyProject.Variables[]  -> Station.TechnologyObjects[]
///   FuzzyProject.Setpoint     -> Station.SetpointGlobal (default p/ TO principal)
///   FuzzyProject.Motor        -> distribuido nos TOs (cada TO tem seu Configuration)
/// </summary>
public class ControllerStation : INotifyPropertyChanged
{
    private string _name = "ControllerInstance";
    private double _setpointGlobal = 50.0;

    /// <summary>Nome da estacao (ex.: "ControllerInstance").</summary>
    public string Name { get => _name; set { _name = value; OnP(); } }

    /// <summary>
    /// Setpoint global (default para o TO principal). Cada TO pode ter seu proprio
    /// SP na secao Tags; se vazio, usa este. Origem: FuzzyProject.Setpoint.
    /// </summary>
    public double SetpointGlobal
    {
        get => _setpointGlobal;
        set { _setpointGlobal = value; OnP(); }
    }

    /// <summary>Configuracao de hardware da estacao.</summary>
    public HwConfig HwConfig { get; } = new();

    /// <summary>Lista de Technology Objects da estacao.</summary>
    public ObservableCollection<TechnologyObject> TechnologyObjects { get; } = new();

    /// <summary>TO principal (controlado). Null se nenhum marcado.</summary>
    public TechnologyObject? MainTechnologyObject
        => TechnologyObjects.FirstOrDefault(to => to.Configuration.Role == TechnologyObjectRole.Principal);

    /// <summary>TOs auxiliares.</summary>
    public IEnumerable<TechnologyObject> AuxiliaryTechnologyObjects
        => TechnologyObjects.Where(to => to.Configuration.Role == TechnologyObjectRole.Auxiliar);

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}

/// <summary>
/// AcsProject - raiz do projeto no formato v2 (TIA Portal-like).
/// Substitui FuzzyProject como topo da hierarquia. A serializacao ganha um
/// campo "SchemaVersion" para distinguir v1 (FuzzyProject) de v2 (AcsProject).
/// </summary>
public class AcsProject : INotifyPropertyChanged
{
    private string _projectName = "Projeto1";

    /// <summary>Versao do schema de serializacao ("v2").</summary>
    public string SchemaVersion { get; set; } = "v2";

    /// <summary>Nome do projeto. Origem: FuzzyProject.Name.</summary>
    public string ProjectName
    {
        get => _projectName;
        set { _projectName = value; OnP(); }
    }

    /// <summary>Estacao (controlador virtual) do projeto.</summary>
    public ControllerStation Station { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}
