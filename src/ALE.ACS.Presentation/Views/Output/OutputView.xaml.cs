using System.Windows.Controls;
using System.Windows.Data;
using ALE.ACS.Presentation.Models.Output;

namespace ALE.ACS.Presentation.Views.Output;

/// <summary>
/// Code-behind do painel de saída (3 abas: Output / Errors / Build).
/// </summary>
/// <remarks>
/// Os filtros CollectionViewSource declarados no XAML chamam
/// os métodos FilterInfo/FilterErrors/FilterBuild abaixo para
/// particionar OutputEntries por nível de log.
/// </remarks>
public partial class OutputView : UserControl
{
    public OutputView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Filtro da aba "Output": todas as entradas de Info.
    /// </summary>
    private void FilterInfo(object sender, FilterEventArgs e)
    {
        if (e.Item is OutputLogEntry entry)
        {
            e.Accepted = entry.Level == OutputLogLevel.Info;
        }
        else
        {
            e.Accepted = false;
        }
    }

    /// <summary>
    /// Filtro da aba "Errors": Warning + Error.
    /// </summary>
    private void FilterErrors(object sender, FilterEventArgs e)
    {
        if (e.Item is OutputLogEntry entry)
        {
            e.Accepted = entry.Level == OutputLogLevel.Warning
                      || entry.Level == OutputLogLevel.Error;
        }
        else
        {
            e.Accepted = false;
        }
    }

    /// <summary>
    /// Filtro da aba "Build": placeholder — por enquanto aceita tudo
    /// para que a aba não fique sempre vazia. Será refinado quando
    /// integrarmos eventos reais de build (dotnet build output).
    /// </summary>
    private void FilterBuild(object sender, FilterEventArgs e)
    {
        if (e.Item is OutputLogEntry entry)
        {
            // Heurística simples: entradas cuja mensagem menciona
            // "build", "compil", "error CS", etc.
            var msg = entry.Message ?? string.Empty;
            e.Accepted = msg.Contains("build", StringComparison.OrdinalIgnoreCase)
                      || msg.Contains("compil", StringComparison.OrdinalIgnoreCase)
                      || msg.Contains("CS", StringComparison.Ordinal);
        }
        else
        {
            e.Accepted = false;
        }
    }
}
