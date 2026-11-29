using System.Globalization;
using System.Windows.Data;
using System.Windows;

namespace ALE.ACS.Presentation.Services.Models;

/// <summary>
/// Converte bool -> Visibility (true = Visible, false = Collapsed).
/// Usado na UI para mostrar/ocultar os campos de controlador conforme o TO
/// e Principal (true) ou Auxiliar (false).
/// </summary>
public sealed class VisibilityConverter : IValueConverter
{
    public static readonly VisibilityConverter Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is bool b && b ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is Visibility v && v == Visibility.Visible;
}
