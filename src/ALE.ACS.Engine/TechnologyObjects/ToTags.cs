using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ALE.ACS.Engine.TechnologyObjects;

/// <summary>
/// Tag nominal de I/O de um Technology Object. Substitui o acesso por indice
/// (variables[0].Name) por acesso nominal (DIC6530.PV). Cada tag tem nome,
/// valor, qualidade e timestamp. Na Fase 3, as Watch Tables irao forcar/escrever
/// diretamente nestas tags.
/// </summary>
public class ToTag : INotifyPropertyChanged
{
    private string _name = "";
    private double _value;
    private string _quality = "GOOD";

    /// <summary>Nome nominal da tag (ex.: "DIC6530_PV").</summary>
    public string Name { get => _name; set { _name = value; OnP(); } }

    /// <summary>Valor atual (lido do processo no runtime, ou forçado pela Watch Table na Fase 3).</summary>
    public double Value { get => _value; set { _value = value; OnP(); } }

    /// <summary>Qualidade: GOOD / BAD / SUBSTITUTE (OPC-UA style).</summary>
    public string Quality { get => _quality; set { _quality = value; OnP(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}

/// <summary>
/// Colecao de tags de um Technology Object. Enderecamento nominal: PV, SP, MV
/// para TO principal; valor + peso fuzzy para TO auxiliar. Na Fase 2, as
/// Tag Tables (ProcessVariables, Setpoints, ManipulatedVars) irao agregar
/// todas as tags homonimas de todos os TOs da estacao.
/// </summary>
public class ToTags : INotifyPropertyChanged
{
    public ToTag Pv { get; } = new();
    public ToTag Sp { get; } = new();
    public ToTag Mv { get; } = new();

    /// <summary>Status do loop: AUTO / MANUAL / CASCADED (Fase 3).</summary>
    private string _autoMan = "AUTO";
    public string AutoMan { get => _autoMan; set { _autoMan = value; OnP(); } }

    /// <summary>Inicializa as tags com nomes derivados do prefixo do TO (ex.: "DIC6530").</summary>
    public void Initialize(string toName)
    {
        Pv.Name = toName + "_PV";
        Sp.Name = toName + "_SP";
        Mv.Name = toName + "_MV";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}
