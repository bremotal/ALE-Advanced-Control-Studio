using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ALE.ACS.Engine.TechnologyObjects;

/// <summary>
/// Estado de zona de um Technology Object no runtime. Classificacao da PV
/// em relacao a faixa e ao Ideal, respeitando o Behavior (so marca como "ruim"
/// as regioes que o Behavior considera problematicas).
/// </summary>
public enum ToZone
{
    /// <summary>PV abaixo do Min e Behavior considera isso ruim (Ambos | SoAbaixo).</summary>
    AbaixoMin,
    /// <summary>PV dentro da faixa, abaixo do Ideal (tolerancia 5% do span).</summary>
    Baixo,
    /// <summary>PV dentro da tolerancia do Ideal.</summary>
    Ideal,
    /// <summary>PV dentro da faixa, acima do Ideal.</summary>
    Alto,
    /// <summary>PV acima do Max e Behavior considera isso ruim (Ambos | SoAcima).</summary>
    AcimaMax
}

/// <summary>
/// Alarme ativo num Technology Object. Cada alarme tem codigo, severidade e
/// mensagem. A Fase 3 ira expor estes alarmes num painel de diagnosticos.
/// </summary>
public class ToAlarm
{
    public string Code { get; init; } = "";
    public string Severity { get; init; } = "WARN"; // WARN | ERROR | INFO
    public string Message { get; init; } = "";
}

/// <summary>
/// Estado runtime e alarmes de um Technology Object. Preenchido pelo OB_Cyclic
/// ao final de cada execucao. Na Fase 1, o LinearizerEngine preenche esta
/// secao (ainda sem OB formal, mas ja no lugar certo). Na Fase 3, o painel de
/// Diagnosticos le daqui.
/// </summary>
public class ToDiagnostics : INotifyPropertyChanged
{
    private ToZone _zone;
    private double _erro; // SP - PV
    private double _severidadeAux; // severidade combinada ponderada das auxiliares (0-1)
    private string _detail = "";

    /// <summary>Zona atual da PV.</summary>
    public ToZone Zone { get => _zone; set { _zone = value; OnP(); OnP(nameof(ZoneLabel)); } }

    /// <summary>Erro atual (SP - PV).</summary>
    public double Erro { get => _erro; set { _erro = value; OnP(); } }

    /// <summary>Severidade combinada das auxiliares (0-1). So relevante no TO principal.</summary>
    public double SeveridadeAux { get => _severidadeAux; set { _severidadeAux = value; OnP(); } }

    /// <summary>Detalhe textual da severidade auxiliar (ex.: "TIC B4=98.5(bad=0.3) -> severidade=0.30").</summary>
    public string Detail { get => _detail; set { _detail = value; OnP(); } }

    /// <summary>Alarmes ativos no loop.</summary>
    public List<ToAlarm> Alarmes { get; } = new();

    public string ZoneLabel => _zone switch
    {
        ToZone.AbaixoMin => "ABAIXO_MIN",
        ToZone.Baixo => "BAIXO",
        ToZone.Ideal => "IDEAL",
        ToZone.Alto => "ALTO",
        ToZone.AcimaMax => "ACIMA_MAX",
        _ => "?"
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}
