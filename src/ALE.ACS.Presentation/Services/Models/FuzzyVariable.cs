using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ALE.ACS.Presentation.Services.Models;

/// <summary>
/// Variavel de processo editavel na UI do tester. A variavel PRINCIPAL
/// e a controlada (PV); as demais sao auxiliares (peso para o supervisor fuzzy).
/// </summary>
public class FuzzyVariable : INotifyPropertyChanged
{
    private string _name = "Var1";
    private string _unit = "%";
    private double _min, _ideal = 50, _max = 100;
    private double _weight = 1.0;
    private bool _isMain;

    public string Name { get => _name; set { _name = value; OnP(); } }
    public string Unit { get => _unit; set { _unit = value; OnP(); } }
    public double Min { get => _min; set { _min = value; OnP(); OnP(nameof(Span)); } }
    public double Ideal { get => _ideal; set { _ideal = value; OnP(); } }
    public double Max { get => _max; set { _max = value; OnP(); OnP(nameof(Span)); } }
    public double Weight { get => _weight; set { _weight = value; OnP(); } }
    public bool IsMain { get => _isMain; set { _isMain = value; OnP(); OnP(nameof(RoleLabel)); } }

    public double Span => _max - _min;
    public string RoleLabel => _isMain ? "PRINCIPAL (controlada)" : "auxiliar";

    public event PropertyChangedEventHandler? PropertyChanged;
    void OnP([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}
