using System;
using System.Collections.Generic;
using System.Linq;
using ALE.ACS.Engine.Combination;
using ALE.ACS.Engine.TechnologyObjects;

namespace ALE.ACS.Presentation.Services.ProjectMigration;

/// <summary>
/// DTO no formato v1 (FuzzyProject serializado). Replica fielmente os campos do
/// ProjectSerializer antigo (pres/ViewModels/FuzzyPlcViewModel.cs), para que
/// qualquer .json salvo pela versao anterior seja lido sem perda.
/// </summary>
internal sealed class AcsProjectDtoV1
{
    public string Name { get; set; } = "";
    public double Setpoint { get; set; }
    public string SelectedMotor { get; set; } = "";
    public MotorDtoV1 Motor { get; set; } = new();
    public List<VarDtoV1> Variables { get; set; } = new();
}

internal sealed class MotorDtoV1
{
    public int PredictionHorizon { get; set; } = 20;
    public int ControlHorizon { get; set; } = 5;
    public double OutputWeight { get; set; } = 1.0;
    public double InputWeight { get; set; } = 0.1;
    public double ProcessGain { get; set; } = 1.0;
    public double ProcessTau { get; set; } = 10.0;
    public double Kp { get; set; } = 2.0;
    public double Ti { get; set; } = 8.0;
    public double Td { get; set; } = 1.5;
    public double N { get; set; } = 8.0;
    public double OutMin { get; set; } = 0.0;
    public double OutMax { get; set; } = 100.0;
    public double MvBias { get; set; } = 40.0;
    public double MvOpMin { get; set; } = 15.0;
    public double MvOpMax { get; set; } = 70.0;
    public string Strategy { get; set; } = "Supervisory";
    public double FuzzyGain { get; set; } = 1.0;
    public int NTerms { get; set; } = 3;
    public string Action { get; set; } = "Direta";
    public bool ExtendCurve { get; set; } = true;
    public double ScanSec { get; set; } = 1.0;
    public int CurveN { get; set; } = 51;
}

internal sealed class VarDtoV1
{
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "%";
    public double Min { get; set; }
    public double Ideal { get; set; } = 50;
    public double Max { get; set; } = 100;
    public double Weight { get; set; } = 1.0;
    public bool IsMain { get; set; }
    public string Behavior { get; set; } = "Ambos";
}

/// <summary>
/// Migrador de projeto v1 (FuzzyProject) -> v2 (AcsProject).
///
/// Regras (ver Documento de Arquitetura, Tabela 3, 4 e 5):
///   - Cada FuzzyVariable vira um TechnologyObject.
///   - FuzzyVariable.IsMain -> TO.Configuration.Role (Principal | Auxiliar).
///   - FuzzyVariable.Min/Max/Ideal/Unit -> TO.Configuration.PvMin/PvMax/PvIdeal/PvUnit.
///   - FuzzyVariable.Behavior/Weight -> TO.Configuration.Behavior/AuxWeight (so auxiliares).
///   - O MotorParams global e copiado para o TO PRINCIPAL (cada TO passa a ter
///     seu proprio Configuration; na v1 era um motor global, entao todos os
///     parametros do motor vao para o TO principal). Os TOs auxiliares nao
///     recebem parametros de controlador (so PV + Behavior + Weight).
///   - FuzzyProject.Name -> AcsProject.ProjectName.
///   - FuzzyProject.Setpoint -> AcsProject.Station.SetpointGlobal.
///   - FuzzyProject.SelectedMotor -> TO[Principal].Configuration.ControladorType.
///
/// A migracao e nao-destrutiva: o .json v1 original nao e alterado. O usuario
/// pode re-abrir o v1 a qualquer momento; ele so sera re-salvo como v2 quando o
/// usuario explicitamente salvar.
/// </summary>
public static class ProjectMigrator
{
    /// <summary>Migra um DTO v1 para AcsProject (v2) em memoria.</summary>
    /// <remarks>
    /// internal porque o parametro AcsProjectDtoV1 e internal (DTO de
    /// serializacao, nao faz parte da API publica). O unico chamador e
    /// AcsProjectSerializer.Load, na mesma assembly.
    /// </remarks>
    internal static AcsProject MigrateV1ToV2(AcsProjectDtoV1 v1)
    {
        var project = new AcsProject
        {
            SchemaVersion = "v2",
            ProjectName = v1.Name
        };
        project.Station.Name = "ControllerInstance";
        project.Station.SetpointGlobal = v1.Setpoint;

        // Detecta o enum TesterMotor v1 -> ControladorType v2 (mesmos nomes)
        ControladorType controladorType = ControladorType.FuzzyMpc;
        if (Enum.TryParse<ControladorType>(v1.SelectedMotor, out var ct))
            controladorType = ct;

        foreach (var v in v1.Variables)
        {
            var to = new TechnologyObject { Name = DeriveToName(v.Name) };
            var c = to.Configuration;

            // Papel
            c.Role = v.IsMain ? TechnologyObjectRole.Principal : TechnologyObjectRole.Auxiliar;

            // PV
            c.PvMin = v.Min;
            c.PvMax = v.Max;
            c.PvIdeal = v.Ideal;
            c.PvUnit = string.IsNullOrEmpty(v.Unit) ? "%" : v.Unit;

            // Behavior + Weight (aplicavel a todos; so e usado em auxiliares)
            if (Enum.TryParse<VariableBehavior>(v.Behavior, out var beh))
                c.Behavior = beh;
            c.AuxWeight = v.Weight;

            // So o TO principal recebe os parametros do motor global
            if (v.IsMain)
            {
                var m = v1.Motor;
                c.ControladorType = controladorType;
                if (Enum.TryParse<ControlAction>(m.Action, out var ac)) c.Acao = ac;
                c.OutMin = m.OutMin; c.OutMax = m.OutMax;
                c.MvBias = m.MvBias; c.MvOpMin = m.MvOpMin; c.MvOpMax = m.MvOpMax;
                c.Kp = m.Kp; c.Ti = m.Ti; c.Td = m.Td; c.N = m.N;
                c.PredictionHorizon = m.PredictionHorizon; c.ControlHorizon = m.ControlHorizon;
                c.OutputWeight = m.OutputWeight; c.InputWeight = m.InputWeight;
                c.ProcessGain = m.ProcessGain; c.ProcessTau = m.ProcessTau;
                if (Enum.TryParse<CombinationStrategy>(m.Strategy, out var st)) c.Strategy = st;
                c.FuzzyGain = m.FuzzyGain; c.NTerms = m.NTerms;
                c.ScanSec = m.ScanSec; c.CurveN = m.CurveN; c.ExtendCurve = m.ExtendCurve;
            }

            // HwConfig default (escala 0-100% herdada dos limites fisicos do motor)
            if (v.IsMain)
            {
                project.Station.HwConfig.ScaleMin = v1.Motor.OutMin;
                project.Station.HwConfig.ScaleMax = v1.Motor.OutMax;
            }

            project.Station.TechnologyObjects.Add(to);
        }

        return project;
    }

    /// <summary>
    /// Deriva o nome do TO a partir do nome da variavel v1.
    /// Ex.: "DIC6530" -> "TO_DIC6530"; "TIC B4" -> "TO_TIC_B4" (espacos -> _).
    /// </summary>
    private static string DeriveToName(string varName)
    {
        if (string.IsNullOrWhiteSpace(varName)) return "TO_1";
        var clean = string.Concat(varName.Trim().Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
        if (!clean.StartsWith("TO_")) clean = "TO_" + clean;
        return clean;
    }
}
