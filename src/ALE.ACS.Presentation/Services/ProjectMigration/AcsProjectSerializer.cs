using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using ALE.ACS.Engine.Combination;
using ALE.ACS.Engine.TechnologyObjects;

namespace ALE.ACS.Presentation.Services.ProjectMigration;

/// <summary>
/// Serializador de projeto com auto-deteccao de versao de schema.
///
/// - Le .json no formato v1 (FuzzyProject: {name, setpoint, selectedMotor, motor, variables[]})
///   e converte on-the-fly para AcsProject (DTO de migracao).
/// - Le .json no formato v2 (AcsProject: {schemaVersion, projectName, station{...}}) direto.
/// - Sempre salva no formato v2.
///
/// Isso garante compatibilidade reversa: projetos .acsproj v1 existentes sao
/// lidos sem alteracao, e re-salvos como v2. O usuario nunca perde trabalho.
/// </summary>
public static class AcsProjectSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Salva o AcsProject no formato v2.</summary>
    public static void Save(AcsProject project, string path)
    {
        project.SchemaVersion = "v2";
        var dto = AcsProjectDtoV2.FromProject(project);
        string json = JsonSerializer.Serialize(dto, Options);
        File.WriteAllText(path, json);
    }

    /// <summary>
    /// Carrega um projeto, auto-detectando v1 vs v2. Projetos v1 sao migrados
    /// on-the-fly para AcsProject (via ProjectMigrator).
    /// </summary>
    public static AcsProject Load(string path)
    {
        string json = File.ReadAllText(path);
        using var doc = JsonDocument.Parse(json);

        // Heuristica de deteccao: v2 tem "schemaVersion" ou "station";
        // v1 tem "variables" no top level + "selectedMotor".
        bool isV2 = doc.RootElement.TryGetProperty("schemaVersion", out _)
                 || doc.RootElement.TryGetProperty("station", out _);

        if (isV2)
        {
            var dto = JsonSerializer.Deserialize<AcsProjectDtoV2>(json, Options)
                ?? throw new InvalidDataException("Arquivo de projeto v2 invalido.");
            return dto.ToProject();
        }
        else
        {
            // v1 -> migra
            var dtoV1 = JsonSerializer.Deserialize<AcsProjectDtoV1>(json, Options)
                ?? throw new InvalidDataException("Arquivo de projeto v1 invalido.");
            return ProjectMigrator.MigrateV1ToV2(dtoV1);
        }
    }
}

// ================================================================
//  DTO v2 (formato alvo)
// ================================================================

internal sealed class AcsProjectDtoV2
{
    public string SchemaVersion { get; set; } = "v2";
    public string ProjectName { get; set; } = "";
    public StationDto Station { get; set; } = new();

    public static AcsProjectDtoV2 FromProject(AcsProject p)
    {
        var dto = new AcsProjectDtoV2
        {
            SchemaVersion = p.SchemaVersion,
            ProjectName = p.ProjectName,
            Station = new StationDto
            {
                Name = p.Station.Name,
                SetpointGlobal = p.Station.SetpointGlobal,
                HwConfig = new HwConfigDto
                {
                    ScaleMin = p.Station.HwConfig.ScaleMin,
                    ScaleMax = p.Station.HwConfig.ScaleMax,
                    Units = p.Station.HwConfig.Units
                },
                TechnologyObjects = p.Station.TechnologyObjects.Select(ToDto).ToList()
            }
        };
        return dto;
    }

    private static ToDto ToDto(TechnologyObject to) => new()
    {
        Name = to.Name,
        Configuration = ToConfigDto(to.Configuration)
    };

    private static ToConfigDto ToConfigDto(ToConfiguration c) => new()
    {
        Role = c.Role.ToString(),
        // PV
        PvMin = c.PvMin, PvMax = c.PvMax, PvIdeal = c.PvIdeal, PvUnit = c.PvUnit,
        // Auxiliar
        Behavior = c.Behavior.ToString(), AuxWeight = c.AuxWeight,
        // Principal
        ControladorType = c.ControladorType.ToString(), Acao = c.Acao.ToString(),
        // Limites MV
        OutMin = c.OutMin, OutMax = c.OutMax,
        MvBias = c.MvBias, UseMvBias = c.UseMvBias, MvOpMin = c.MvOpMin, MvOpMax = c.MvOpMax,
        // Trava hard MV (Fase 4) - persiste para sobreviver a save/load
        MvMin = c.MvMin, MvMax = c.MvMax,
        // PID
        Kp = c.Kp, Ti = c.Ti, Td = c.Td, N = c.N,
        // MPC
        PredictionHorizon = c.PredictionHorizon, ControlHorizon = c.ControlHorizon,
        OutputWeight = c.OutputWeight, InputWeight = c.InputWeight,
        ProcessGain = c.ProcessGain, ProcessTau = c.ProcessTau,
        // Combinacao
        Strategy = c.Strategy.ToString(), FuzzyGain = c.FuzzyGain, NTerms = c.NTerms,
        // Comum
        ScanSec = c.ScanSec, CurveN = c.CurveN, ExtendCurve = c.ExtendCurve
    };

    public AcsProject ToProject()
    {
        var p = new AcsProject
        {
            SchemaVersion = SchemaVersion,
            ProjectName = ProjectName
        };
        p.Station.Name = Station.Name;
        p.Station.SetpointGlobal = Station.SetpointGlobal;
        p.Station.HwConfig.ScaleMin = Station.HwConfig.ScaleMin;
        p.Station.HwConfig.ScaleMax = Station.HwConfig.ScaleMax;
        p.Station.HwConfig.Units = Station.HwConfig.Units;

        foreach (var toDto in Station.TechnologyObjects)
        {
            var to = new TechnologyObject { Name = toDto.Name };
            var c = to.Configuration;
            var cd = toDto.Configuration;

            if (Enum.TryParse<TechnologyObjectRole>(cd.Role, out var role)) c.Role = role;
            c.PvMin = cd.PvMin; c.PvMax = cd.PvMax; c.PvIdeal = cd.PvIdeal; c.PvUnit = cd.PvUnit;
            if (Enum.TryParse<VariableBehavior>(cd.Behavior, out var beh)) c.Behavior = beh;
            c.AuxWeight = cd.AuxWeight;
            if (Enum.TryParse<ControladorType>(cd.ControladorType, out var ct)) c.ControladorType = ct;
            if (Enum.TryParse<ControlAction>(cd.Acao, out var ac)) c.Acao = ac;
            c.OutMin = cd.OutMin; c.OutMax = cd.OutMax;
            c.MvBias = cd.MvBias; c.UseMvBias = cd.UseMvBias; c.MvOpMin = cd.MvOpMin; c.MvOpMax = cd.MvOpMax;
            // Trava hard MV (Fase 4) - restaura do projeto salvo
            c.MvMin = cd.MvMin; c.MvMax = cd.MvMax;
            c.Kp = cd.Kp; c.Ti = cd.Ti; c.Td = cd.Td; c.N = cd.N;
            c.PredictionHorizon = cd.PredictionHorizon; c.ControlHorizon = cd.ControlHorizon;
            c.OutputWeight = cd.OutputWeight; c.InputWeight = cd.InputWeight;
            c.ProcessGain = cd.ProcessGain; c.ProcessTau = cd.ProcessTau;
            if (Enum.TryParse<CombinationStrategy>(cd.Strategy, out var st)) c.Strategy = st;
            c.FuzzyGain = cd.FuzzyGain; c.NTerms = cd.NTerms;
            c.ScanSec = cd.ScanSec; c.CurveN = cd.CurveN; c.ExtendCurve = cd.ExtendCurve;

            p.Station.TechnologyObjects.Add(to);
        }
        return p;
    }
}

internal sealed class StationDto
{
    public string Name { get; set; } = "ControllerInstance";
    public double SetpointGlobal { get; set; }
    public HwConfigDto HwConfig { get; set; } = new();
    public List<ToDto> TechnologyObjects { get; set; } = new();
}

internal sealed class HwConfigDto
{
    public double ScaleMin { get; set; } = 0.0;
    public double ScaleMax { get; set; } = 100.0;
    public string Units { get; set; } = "%";
}

internal sealed class ToDto
{
    public string Name { get; set; } = "";
    public ToConfigDto Configuration { get; set; } = new();
}

internal sealed class ToConfigDto
{
    public string Role { get; set; } = "Principal";
    public double PvMin { get; set; }
    public double PvMax { get; set; } = 100;
    public double PvIdeal { get; set; } = 50;
    public string PvUnit { get; set; } = "%";
    public string Behavior { get; set; } = "Ambos";
    public double AuxWeight { get; set; } = 1.0;
    public string ControladorType { get; set; } = "FuzzyMpc";
    public string Acao { get; set; } = "Direta";
    public double OutMin { get; set; } = 0.0;
    public double OutMax { get; set; } = 100.0;
    public double MvBias { get; set; } = 40.0;
    public bool UseMvBias { get; set; } = false;
    public double MvOpMin { get; set; } = 15.0;
    public double MvOpMax { get; set; } = 70.0;
    // Trava hard da MV (Fase 4) - sem isto, projetos salvos perdiam MvMin/MvMax
    // e a trava sumia ao recarregar.
    public double MvMin { get; set; } = 0.0;
    public double MvMax { get; set; } = 100.0;
    public double Kp { get; set; } = 2.0;
    public double Ti { get; set; } = 8.0;
    public double Td { get; set; } = 1.5;
    public double N { get; set; } = 8.0;
    public int PredictionHorizon { get; set; } = 20;
    public int ControlHorizon { get; set; } = 5;
    public double OutputWeight { get; set; } = 1.0;
    public double InputWeight { get; set; } = 0.1;
    public double ProcessGain { get; set; } = 1.0;
    public double ProcessTau { get; set; } = 10.0;
    public string Strategy { get; set; } = "Supervisory";
    public double FuzzyGain { get; set; } = 1.0;
    public int NTerms { get; set; } = 3;
    public double ScanSec { get; set; } = 1.0;
    public int CurveN { get; set; } = 51;
    public bool ExtendCurve { get; set; } = true;
}
