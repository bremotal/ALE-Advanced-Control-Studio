using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using ALE.ACS.Engine.TechnologyObjects;

namespace ALE.ACS.Presentation.Services.Models;

/// <summary>
/// Linha da Watch Table (Fase 3). Expoe, para cada tag nominal de cada TO:
///   - TO de origem (nome)
///   - Nome da tag (ex.: "DIC6530_PV")
///   - Tipo (PV / SP / MV)
///   - Valor atual (editavel - permite "forçar" um valor e recalcular)
///   - Qualidade (GOOD / BAD / SUBSTITUTE - estilo OPC-UA)
///   - Unidade (clonada da Configuration, para exibicao)
///
/// A Watch Table e o substituto TIA Portal-like do "ForceValues" do v1: em vez
/// de digitar valores numa TextBox multi-linha, o usuario edita celulas. Cada
/// linha aponta de volta para o ToTag correspondente, entao o Calculate() le
/// diretamente os valores forcados.
/// </summary>
public class WatchTableRow : INotifyPropertyChanged
{
    private double _value;
    private string _quality = "GOOD";

    /// <summary>TO de origem (ex.: "TO_DIC6530").</summary>
    public string ToName { get; init; } = "";

    /// <summary>Nome nominal da tag (ex.: "DIC6530_PV").</summary>
    public string TagName { get; init; } = "";

    /// <summary>Tipo da tag: PV, SP ou MV.</summary>
    public string Kind { get; init; } = "";

    /// <summary>Unidade de engenharia (%GL, C, %, ...).</summary>
    public string Unit { get; init; } = "";

    /// <summary>Referência ao ToTag de origem (para escrever o valor forçado).</summary>
    public ToTag? Source { get; init; }

    /// <summary>Valor atual (editavel). Escreve de volta no ToTag.Source.</summary>
    public double Value
    {
        get => _value;
        set
        {
            _value = value;
            if (Source is not null) Source.Value = value;
            OnP();
        }
    }

    /// <summary>Qualidade: GOOD / BAD / SUBSTITUTE.</summary>
    public string Quality
    {
        get => _quality;
        set { _quality = value; OnP(); }
    }

    /// <summary>True se a celula e editavel (PV/SP sim; MV e calculada, so leitura).</summary>
    public bool IsEditable => Kind is "PV" or "SP";

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}

/// <summary>
/// Card de diagnostico (Fase 3) - um por Technology Object. Resume o estado
/// runtime do TO de forma visual: nome, papel, zona (com cor), erro, severidade
/// auxiliar e contador de alarmes. A aba Diagnósticos mostra uma grade desses
/// cards + a lista de alarmes ativos.
/// </summary>
public class DiagnosticCard : INotifyPropertyChanged
{
    private string _zoneLabel = "-";
    private double _erro;
    private double _severidadeAux;
    private int _alarmeCount;
    private string _detail = "";

    public string ToName { get; init; } = "";
    public string Role { get; init; } = "";
    public string Behavior { get; init; } = "";

    public string ZoneLabel
    {
        get => _zoneLabel;
        set { _zoneLabel = value; OnP(); OnP(nameof(ZoneBrush)); }
    }

    public double Erro { get => _erro; set { _erro = value; OnP(); } }
    public double SeveridadeAux { get => _severidadeAux; set { _severidadeAux = value; OnP(); OnP(nameof(SevText)); } }
    public int AlarmeCount { get => _alarmeCount; set { _alarmeCount = value; OnP(); OnP(nameof(HasAlarmes)); } }
    public string Detail { get => _detail; set { _detail = value; OnP(); } }

    /// <summary>True se ha alarmes ativos (para o badge na UI).</summary>
    public bool HasAlarmes => _alarmeCount > 0;

    /// <summary>Severidade formatada (0.00 - 1.00).</summary>
    public string SevText => _severidadeAux.ToString("F2");

    /// <summary>Cor da zona como SolidColorBrush pronto para binding direto (estilo TIA Portal: verde=Ideal, amarelo=Baixo/Alto, vermelho=fora).</summary>
    public SolidColorBrush ZoneBrush => _zoneLabel switch
    {
        "IDEAL" => new SolidColorBrush(Color.FromRgb(0x1B, 0x8A, 0x3A)),
        "BAIXO" => new SolidColorBrush(Color.FromRgb(0xE6, 0xA7, 0x00)),
        "ALTO" => new SolidColorBrush(Color.FromRgb(0xE6, 0xA7, 0x00)),
        "ABAIXO_MIN" => new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B)),
        "ACIMA_MAX" => new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B)),
        _ => new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x66))
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}

/// <summary>
/// Conversor de severidade de alarme para SolidColorBrush (WARN=amarelo,
/// ERROR=vermelho, INFO=azul). Usado na lista de alarmes da aba Diagnósticos.
/// </summary>
public sealed class AlarmSeverityToColorConverter : System.Windows.Data.IValueConverter
{
    public static readonly AlarmSeverityToColorConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
    {
        if (value is string s && s.Length > 0)
        {
            return s[0] switch
            {
                'E' or 'e' => new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B)), // ERROR
                'W' or 'w' => new SolidColorBrush(Color.FromRgb(0xE6, 0xA7, 0x00)), // WARN
                'I' or 'i' => new SolidColorBrush(Color.FromRgb(0x2D, 0x6C, 0xA0)), // INFO
                _ => new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x66))
            };
        }
        return new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x66));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// bool -> SolidColorBrush (true = azul escuro editavel, false = cinza so leitura).
/// Usado para colorir a celula "Valor" da Watch Table conforme pode ser editada.
/// </summary>
public sealed class EditableToBrushConverter : System.Windows.Data.IValueConverter
{
    public static readonly EditableToBrushConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        => value is bool b && b
            ? new SolidColorBrush(Color.FromRgb(0x16, 0x22, 0x35))   // editavel: azul escuro
            : new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)); // so leitura: cinza

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// Inverte um bool (true -> false, false -> true). Usado no DataGrid da Watch
/// Table: a coluna "Valor" tem IsReadOnly="{Binding IsEditable, Converter=Not}",
/// porque a propriedade da linha e "e editavel?" e a coluna pede "e so leitura?".
/// </summary>
public sealed class NotConverter : System.Windows.Data.IValueConverter
{
    public static readonly NotConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        => value is bool b ? !b : (object)false;

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        => value is bool b ? !b : (object)false;
}

/// <summary>
/// bool -> Visibility INVERTIDO (true = Collapsed, false = Visible). Usado
/// para mostrar placeholders/badges quando a condicao e FALSA (ex.: badge de
/// alarmes so aparece quando HasAlarmes = true, mas o placeholder de "vazio"
/// so aparece quando HasWatchRows = false).
/// </summary>
public sealed class InverseVisibilityConverter : System.Windows.Data.IValueConverter
{
    public static readonly InverseVisibilityConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        => value is bool b && b ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        => value is System.Windows.Visibility v && v == System.Windows.Visibility.Collapsed;
}
