using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ALE.ACS.Engine.Abstractions;
using ALE.ACS.Engine.Cascade;
using ALE.ACS.Engine.Combination;
using ALE.ACS.Engine.Core;
using ALE.ACS.Engine.Mpc;
using ALE.ACS.Engine.ProcessVariables;
using ALE.ACS.Engine.TechnologyObjects;
using ALE.ACS.Presentation.Services.Models;
// Alias para resolver ambiguidade: ControlAction/VariableBehavior existem tanto
// em Engine.TechnologyObjects (novo, destino correto) quanto em Presentation.Services.Models
// (legado, mantido para compatibilidade). Preferimos os do TechnologyObjects.
using ControlAction = ALE.ACS.Engine.TechnologyObjects.ControlAction;
using VariableBehavior = ALE.ACS.Engine.TechnologyObjects.VariableBehavior;

namespace ALE.ACS.Presentation.Services;

/// <summary>
/// Motor principal do tester (Fase 1 - modelo TIA Portal-like).
///
/// Varre a faixa da variavel PRINCIPAL (TechnologyObject com Role=Principal)
/// executando o controlador ALE.ACS selecionado em cada ponto, e gera:
///   - curva principal (PV -> MV) - mostrada na aba Resultados
///   - linearizador da principal (PV -> MV) - preenchido em TO.Linearizer
///   - linearizador por variavel AUXILIAR (Valor -> Peso fuzzy) - um por auxiliar
///   - diagnosticos por TO (zona, erro, severidade aux, alarmes) - TO.Diagnostics
///
/// PIPELINE IDENTICO ao LinearizerEngine v1 (preserva todos os resultados
/// numericos ja validados, incluindo a faixa de operacao MV 15-70%):
///   SweepPv -> ApplyAction -> MapToOperatingRange -> ApplyAuxiliaryInfluence
///
/// A unica diferenca em relacao ao v1 e a fonte dos dados: le de
/// AcsProject.Station.TechnologyObjects[] em vez de FuzzyProject.Variables[]
/// + MotorParams global. Cada TO carrega sua propria Configuration.
/// </summary>
public static class LinearizerEngineV2
{
    /// <summary>Executa o controlador selecionado varrendo a faixa de PV do TO principal.</summary>
    public static CalcResult Calculate(AcsProject project)
    {
        var result = new CalcResult();
        var main = project.Station.MainTechnologyObject;
        if (main is null)
        {
            result.Status = "ERRO: nenhum Technology Object marcado como Principal.";
            return result;
        }

        var cfg = main.Configuration;

        // ---- Valida Setpoint: deve estar dentro da faixa da PV principal ----
        double effectiveSp = project.Station.SetpointGlobal;
        if (effectiveSp < cfg.PvMin || effectiveSp > cfg.PvMax)
        {
            result.Messages.Add($"[AVISO] Setpoint {project.Station.SetpointGlobal:F3} fora da faixa [{cfg.PvMin:F3}, {cfg.PvMax:F3}]. Usando PvIdeal={cfg.PvIdeal:F3} como SP.");
            effectiveSp = cfg.PvIdeal;
        }

        // Atualiza tags do TO principal (snapshot do estado de calculo)
        main.Tags.Sp.Value = effectiveSp;

        result.MotorName = cfg.ControladorType.ToString();
        var scanTs = TimeSpan.FromSeconds(cfg.ScanSec);

        try
        {
            switch (cfg.ControladorType)
            {
                case ControladorType.MpcPuro:
                    CalcMpc(project, main, effectiveSp, scanTs, result);
                    break;
                case ControladorType.PidPuro:
                    CalcPid(project, main, effectiveSp, scanTs, result);
                    break;
                case ControladorType.FuzzyPuro:
                    CalcFuzzy(project, main, effectiveSp, scanTs, result);
                    break;
                case ControladorType.FuzzyMpc:
                    CalcFuzzyMpc(project, main, effectiveSp, scanTs, result);
                    break;
                case ControladorType.PidFuzzy:
                    CalcPidFuzzy(project, main, effectiveSp, scanTs, result);
                    break;
            }

            // ---- Linearizadores por TO auxiliar (curva Valor -> Peso fuzzy) ----
            BuildAuxiliaryLinearizers(project, main, result);

            // ---- Atualiza diagnosticos do TO principal (zona/erro no SP) ----
            UpdateMainDiagnostics(project, main, effectiveSp, result);

            // ---- Atualiza tags de todos os TOs (Watch Table - Fase 3) ----
            UpdateAllTags(project, main, effectiveSp);

            result.Status ??= "OK";
        }
        catch (Exception ex)
        {
            result.Status = "ERRO: " + ex.Message;
            result.Messages.Add(ex.Message);
        }

        return result;
    }

    // ================================================================
    //  MPC PURO
    // ================================================================
    private static void CalcMpc(AcsProject p, TechnologyObject main, double sp, TimeSpan ts, CalcResult r)
    {
        var c = main.Configuration;
        var (spVar, mvVar, pvVar) = BuildProcessVariables(main, sp);
        var model = ProcessModel.FirstOrder(c.ProcessGain, c.ProcessTau, ts.TotalSeconds, "mdl");
        var spec = new MpcSpec
        {
            Name = p.ProjectName + "_MPC",
            Setpoint = spVar, Manipulated = mvVar, Controlled = pvVar,
            ScanTime = ts, Model = model,
            PredictionHorizon = c.PredictionHorizon,
            ControlHorizon = c.ControlHorizon,
            OutputWeight = c.OutputWeight,
            InputWeight = c.InputWeight,
            InputMin = c.OutMin, InputMax = c.OutMax,
            InputRateMin = -0.5 * (c.OutMax - c.OutMin),
            InputRateMax = 0.5 * (c.OutMax - c.OutMin)
        };
        var controller = new MpcController(spec);

        var curve = SweepPv(controller, main, sp, mvVar.Name, r);
        curve = ApplyAction(curve, c.Acao);
        curve = MapToOperatingRange(curve, main);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        AssignToLinearizer(main, r, "MPC_Main", "MPC", curve, $"{main.Name}_PV->{main.Name}_MV, {curve.Count} pts | MV=[{c.OutMin:F1},{c.OutMax:F1}]");
        r.Messages.Add($"MPC: Hp={spec.PredictionHorizon}, Hu={spec.ControlHorizon}, Q={spec.OutputWeight}, R={spec.InputWeight}, acao={c.Acao}");
    }

    // ================================================================
    //  PID PURO
    // ================================================================
    private static void CalcPid(AcsProject p, TechnologyObject main, double sp, TimeSpan ts, CalcResult r)
    {
        var c = main.Configuration;
        var (spVar, mvVar, pvVar) = BuildProcessVariables(main, sp);
        var spec = new PidSpec(
            p.ProjectName + "_PID", spVar, mvVar, pvVar, ts)
        {
            Kp = c.Kp, Ti = c.Ti, Td = c.Td,
            N = c.N, OutMin = c.OutMin, OutMax = c.OutMax
        };
        var controller = new PidController(spec);

        var curve = SweepPv(controller, main, sp, mvVar.Name, r);
        curve = ApplyAction(curve, c.Acao);
        curve = MapToOperatingRange(curve, main);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        AssignToLinearizer(main, r, "PID_Main", "PID", curve, $"{main.Name}_PV->{main.Name}_MV, {curve.Count} pts | MV=[{c.OutMin:F1},{c.OutMax:F1}]");
        r.Messages.Add($"PID: Kp={spec.Kp}, Ti={spec.Ti}s, Td={spec.Td}s, N={spec.N}, acao={c.Acao}");
    }

    // ================================================================
    //  FUZZY PURO (camada Sugeno auto-contida)
    // ================================================================
    private static void CalcFuzzy(AcsProject p, TechnologyObject main, double sp, TimeSpan ts, CalcResult r)
    {
        var c = main.Configuration;
        var (terms, rules) = BuildSugenoLayer(main);
        var scheduler = new FuzzyGainScheduler(terms, rules);

        double mvMid = (c.OutMin + c.OutMax) / 2.0;
        double mvHalf = (c.OutMax - c.OutMin) / 2.0;

        var pvArr = BuildSweepRange(main, c.CurveN, c.ExtendCurve);
        var mvArr = new double[pvArr.Length];

        for (int i = 0; i < pvArr.Length; i++)
        {
            var error = sp - pvArr[i];
            var fuzzyOut = scheduler.Evaluate(error);
            if (c.Acao == ControlAction.Reversa) fuzzyOut = -fuzzyOut;
            mvArr[i] = mvMid + fuzzyOut * mvHalf;
        }

        var curve = pvArr.Select((pvVal, i) => new MpcPoint
        {
            Index = i + 1,
            Pv = pvVal,
            Mv = mvArr[i],
            Zone = main.ZoneOf(pvVal).ToString().ToUpperInvariant().Replace("ABAIXOMIN", "ABAIXO_MIN").Replace("ACIMAMAX", "ACIMA_MAX")
        }).ToList();

        curve = MapToOperatingRange(curve, main);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        AssignToLinearizer(main, r, "Fuzzy_Main", "FUZZY", curve, $"{main.Name}_PV->{main.Name}_MV, {curve.Count} pts | MV=[{c.OutMin:F1},{c.OutMax:F1}]");
        r.Messages.Add($"Fuzzy Puro (Sugeno auto-contido): {rules.Count} regras | SP={sp:F3} | MV=[{c.OutMin:F1},{c.OutMax:F1}] | acao={c.Acao}");
    }

    // ================================================================
    //  FUZZY + MPC
    // ================================================================
    private static void CalcFuzzyMpc(AcsProject p, TechnologyObject main, double sp, TimeSpan ts, CalcResult r)
    {
        var c = main.Configuration;
        var (spVar, mvVar, pvVar) = BuildProcessVariables(main, sp);
        var model = ProcessModel.FirstOrder(c.ProcessGain, c.ProcessTau, ts.TotalSeconds, "mdl");
        var mpcSpec = new MpcSpec
        {
            Name = p.ProjectName + "_MPC",
            Setpoint = spVar, Manipulated = mvVar, Controlled = pvVar,
            ScanTime = ts, Model = model,
            PredictionHorizon = c.PredictionHorizon,
            ControlHorizon = c.ControlHorizon,
            OutputWeight = c.OutputWeight,
            InputWeight = c.InputWeight,
            InputMin = c.OutMin, InputMax = c.OutMax,
            InputRateMin = -0.5 * (c.OutMax - c.OutMin),
            InputRateMax = 0.5 * (c.OutMax - c.OutMin)
        };
        var (terms, rules) = BuildSugenoLayer(main);
        var fuzzyMpcSpec = new FuzzyMpcSpec
        {
            InnerMpc = mpcSpec,
            Strategy = c.Strategy,
            FuzzyTerms = terms,
            FuzzyRules = rules,
            FuzzyGain = c.FuzzyGain
        };
        var controller = new FuzzyMpcController(fuzzyMpcSpec);

        r.StrategyName = fuzzyMpcSpec.Strategy.ToString();
        var curve = SweepPv(controller, main, sp, mvVar.Name, r);
        curve = ApplyAction(curve, c.Acao);
        curve = MapToOperatingRange(curve, main);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        AssignToLinearizer(main, r, $"FuzzyMpc_{fuzzyMpcSpec.Strategy}", "FUZZY+MPC", curve, $"{main.Name}_PV->{main.Name}_MV, {curve.Count} pts | MV=[{c.OutMin:F1},{c.OutMax:F1}]");
        r.Messages.Add($"Fuzzy+MPC [{fuzzyMpcSpec.Strategy}]: fuzzy={rules.Count}regras, gain={fuzzyMpcSpec.FuzzyGain} | Hp={mpcSpec.PredictionHorizon}, Hu={mpcSpec.ControlHorizon} | acao={c.Acao}");
    }

    // ================================================================
    //  PID + FUZZY
    // ================================================================
    private static void CalcPidFuzzy(AcsProject p, TechnologyObject main, double sp, TimeSpan ts, CalcResult r)
    {
        var c = main.Configuration;
        var (spVar, mvVar, pvVar) = BuildProcessVariables(main, sp);
        var pidSpec = new PidSpec(
            p.ProjectName + "_PID", spVar, mvVar, pvVar, ts)
        {
            Kp = c.Kp, Ti = c.Ti, Td = c.Td,
            N = c.N, OutMin = c.OutMin, OutMax = c.OutMax
        };
        var (terms, rules) = BuildSugenoLayer(main);
        var pidFuzzySpec = new PidFuzzySpec
        {
            InnerPid = pidSpec,
            Strategy = c.Strategy,
            FuzzyTerms = terms,
            FuzzyRules = rules,
            FuzzyGain = c.FuzzyGain
        };
        var controller = new PidFuzzyController(pidFuzzySpec);

        r.StrategyName = pidFuzzySpec.Strategy.ToString();
        var curve = SweepPv(controller, main, sp, mvVar.Name, r);
        curve = ApplyAction(curve, c.Acao);
        curve = MapToOperatingRange(curve, main);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        AssignToLinearizer(main, r, $"PidFuzzy_{pidFuzzySpec.Strategy}", "PID+FUZZY", curve, $"{main.Name}_PV->{main.Name}_MV, {curve.Count} pts | MV=[{c.OutMin:F1},{c.OutMax:F1}]");
        r.Messages.Add($"PID+Fuzzy [{pidFuzzySpec.Strategy}]: fuzzy={rules.Count}regras, gain={pidFuzzySpec.FuzzyGain} | Kp={pidSpec.Kp}, Ti={pidSpec.Ti}s | acao={c.Acao}");
    }

    // ================================================================
    //  Linearizadores auxiliares (uma curva por TO auxiliar)
    // ================================================================
    private static void BuildAuxiliaryLinearizers(AcsProject p, TechnologyObject main, CalcResult r)
    {
        var auxiliares = p.Station.AuxiliaryTechnologyObjects.ToList();
        if (auxiliares.Count == 0)
        {
            r.Messages.Add("Nenhum TO auxiliar - somente linearizador da principal gerado.");
            return;
        }

        int curveN = main.Configuration.CurveN;

        foreach (var aux in auxiliares)
        {
            var ac = aux.Configuration;
            int n = Math.Max(11, curveN / 4);
            double margin = 0.1 * ac.PvSpan;
            var inputs = Linspace(ac.PvMin - margin, ac.PvMax + margin, n);
            var outputs = new double[n];

            for (int i = 0; i < n; i++)
            {
                double bad = aux.Badness(inputs[i]);
                outputs[i] = ac.AuxWeight * bad;
            }

            // Preenche o Linearizer do TO auxiliar (TO.Linearizer)
            aux.Linearizer.Name = $"Aux_{aux.Name}";
            aux.Linearizer.TypeLabel = "AUXILIAR";
            aux.Linearizer.Notes = $"TO auxiliar '{aux.Name}' [{ac.Behavior}]: Valor->Peso fuzzy. Peso max={ac.AuxWeight:F2} na zona ruim. Ideal={ac.PvIdeal:F2}";
            aux.Linearizer.InputPts = inputs;
            aux.Linearizer.OutputPts = outputs;

            // Tambem adiciona na lista de linearizadores do CalcResult (compatibilidade UI)
            r.Linearizers.Add(new Linearizer
            {
                Name = $"Aux_{aux.Name}",
                TypeLabel = "AUXILIAR",
                Notes = aux.Linearizer.Notes,
                InputPts = inputs,
                OutputPts = outputs
            });
        }

        r.Messages.Add($"Linearizadores auxiliares: {auxiliares.Count} gerados (curva Valor->Peso, respeitando Behavior de cada TO).");
    }

    /// <summary>
    /// Calcula o fator de correcao (0 a 1) derivado dos TOs AUXILIARES.
    /// Logica identica ao v1 ComputeAuxiliarySeverity.
    /// </summary>
    private static double ComputeAuxiliarySeverity(AcsProject p, double mainPv, out string detail)
    {
        var auxiliares = p.Station.AuxiliaryTechnologyObjects.ToList();
        detail = "";
        if (auxiliares.Count == 0) return 0.0;

        double totalWeight = 0.0;
        double totalBadness = 0.0;
        var parts = new List<string>();

        foreach (var aux in auxiliares)
        {
            double auxValue = EstimateAuxiliaryValue(mainPv, p.Station.MainTechnologyObject!, aux);
            double bad = aux.Badness(auxValue);
            if (bad > 1e-6)
            {
                totalBadness += bad * aux.Configuration.AuxWeight;
                totalWeight += aux.Configuration.AuxWeight;
                parts.Add($"{aux.Name}={auxValue:F2}(bad={bad:F2})");
            }
        }

        if (totalWeight <= 1e-9)
        {
            detail = "auxiliares OK";
            return 0.0;
        }

        double severity = Math.Clamp(totalBadness / totalWeight, 0.0, 1.0);
        detail = string.Join("; ", parts) + $" -> severidade={severity:F2}";
        return severity;
    }

    /// <summary>Estima o valor do TO auxiliar dado o valor atual da PV principal. Logica identica ao v1.</summary>
    private static double EstimateAuxiliaryValue(double mainPv, TechnologyObject main, TechnologyObject aux)
    {
        var mc = main.Configuration;
        var ac = aux.Configuration;
        if (mc.PvSpan <= 1e-9) return ac.PvIdeal;
        double t;
        if (mainPv <= mc.PvIdeal)
        {
            double denom = mc.PvIdeal - mc.PvMin;
            t = denom > 1e-9 ? (mainPv - mc.PvMin) / denom : 0.0;
            t = Math.Clamp(t, -0.2, 1.2);
            return ac.PvMin + t * (ac.PvIdeal - ac.PvMin);
        }
        else
        {
            double denom = mc.PvMax - mc.PvIdeal;
            t = denom > 1e-9 ? (mainPv - mc.PvIdeal) / denom : 0.0;
            t = Math.Clamp(t, -0.2, 1.2);
            return ac.PvIdeal + t * (ac.PvMax - ac.PvIdeal);
        }
    }

    /// <summary>Aplica a influencia dos TOs auxiliares sobre a curva principal. Logica identica ao v1.</summary>
    private static List<MpcPoint> ApplyAuxiliaryInfluence(List<MpcPoint> curve, AcsProject p, TechnologyObject main, CalcResult r)
    {
        var auxiliares = p.Station.AuxiliaryTechnologyObjects.ToList();
        if (auxiliares.Count == 0) return curve;

        var c = main.Configuration;
        double physSpan = c.OutMax - c.OutMin;
        double gain = c.FuzzyGain;
        bool direta = c.Acao == ControlAction.Direta;
        bool firstNonZeroLogged = false;

        var result = new List<MpcPoint>(curve.Count);
        foreach (var pt in curve)
        {
            double severity = ComputeAuxiliarySeverity(p, pt.Pv, out var detail);
            double baseMv = pt.Mv;

            if (severity <= 1e-6)
            {
                result.Add(pt);
                continue;
            }

            double push = severity * gain * (physSpan / 2.0);
            double direction = pt.Pv < c.PvIdeal ? +1.0 : -1.0;
            if (!direta) direction = -direction;

            double newMv = Math.Clamp(baseMv + direction * push, c.OutMin, c.OutMax);

            if (severity > 0.05 && !firstNonZeroLogged)
            {
                r.Messages.Add($"[INFLUENCIA AUXILIAR] PV={pt.Pv:F2}: {detail} | MV {baseMv:F2}->{newMv:F2} (push={push:F2})");
                firstNonZeroLogged = true;
            }

            result.Add(new MpcPoint
            {
                Index = pt.Index,
                Pv = pt.Pv,
                Mv = newMv,
                Zone = pt.Zone
            });
        }
        return result;
    }

    // ================================================================
    //  Helpers
    // ================================================================

    private static (ProcessVariable sp, ProcessVariable mv, ProcessVariable pv)
        BuildProcessVariables(TechnologyObject main, double sp)
    {
        var c = main.Configuration;
        var unit = ParseUnit(c.PvUnit);
        var spVar = new ProcessVariable(main.Name + "_SP", ProcessVariableKind.SP, unit, c.PvMin, c.PvMax, sp);
        var pvVar = new ProcessVariable(main.Name + "_PV", ProcessVariableKind.PV, unit, c.PvMin, c.PvMax);
        var mvVar = new ProcessVariable(main.Name + "_MV", ProcessVariableKind.MV, EngineeringUnit.Percent, c.OutMin, c.OutMax);
        return (spVar, mvVar, pvVar);
    }

    /// <summary>Varre PV de PvMin a PvMax executando o controller em cada ponto. Logica identica ao v1.</summary>
    private static List<MpcPoint> SweepPv(IController controller, TechnologyObject main, double sp, string mvName, CalcResult r)
    {
        var c = main.Configuration;
        var pvArr = BuildSweepRange(main, c.CurveN, c.ExtendCurve);
        var points = new List<MpcPoint>(pvArr.Length);

        for (int i = 0; i < pvArr.Length; i++)
        {
            var input = new ControllerInput(new[]
            {
                new ControllerVariable(main.Name + "_SP", sp, DateTime.UtcNow, "GOOD"),
                new ControllerVariable(main.Name + "_PV", pvArr[i], DateTime.UtcNow, "GOOD")
            });
            var res = controller.Execute(input);

            double mv = 0.0;
            if (res.OutputVariables.TryGet(mvName, out var v) && v is not null)
                mv = v.Value;

            if (i == 0)
                foreach (var m in res.Messages)
                    r.Messages.Add($"[{m.Severity}] {m.Code}: {m.Message}");

            points.Add(new MpcPoint
            {
                Index = i + 1,
                Pv = pvArr[i],
                Mv = mv,
                Zone = main.ZoneOf(pvArr[i]).ToString().ToUpperInvariant().Replace("ABAIXOMIN", "ABAIXO_MIN").Replace("ACIMAMAX", "ACIMA_MAX")
            });
        }

        return points;
    }

    /// <summary>Aplica a acao direta/reversa: Reversa inverte a MV em torno do ponto medio. Logica identica ao v1.</summary>
    private static List<MpcPoint> ApplyAction(List<MpcPoint> curve, ControlAction action)
    {
        if (action == ControlAction.Direta) return curve;
        var mvs = curve.Select(c => c.Mv).Where(v => !double.IsNaN(v)).ToList();
        if (mvs.Count == 0) return curve;
        double mvMin = mvs.Min(), mvMax = mvs.Max();
        double mid = (mvMin + mvMax) / 2.0;
        return curve.Select(p => new MpcPoint
        {
            Index = p.Index,
            Pv = p.Pv,
            Mv = 2 * mid - p.Mv,
            Zone = p.Zone
        }).ToList();
    }

    /// <summary>
    /// Mapeia o PV diretamente para a faixa de OPERACAO REAL da valvula. Logica
    /// IDENTICA ao v1 MapToOperatingRange (preserva a faixa 15-70% validada).
    /// </summary>
    private static List<MpcPoint> MapToOperatingRange(List<MpcPoint> curve, TechnologyObject main)
    {
        if (curve.Count == 0) return curve;
        var c = main.Configuration;

        double ideal = c.PvIdeal;
        double span = c.PvMax - c.PvMin;
        if (span <= 1e-9) span = 1.0;
        double halfSpan = span / 2.0;

        bool direta = c.Acao == ControlAction.Direta;
        double mvHigh = direta ? c.MvOpMax : c.MvOpMin;
        double mvLow  = direta ? c.MvOpMin : c.MvOpMax;

        double physMin = c.OutMin;
        double physMax = c.OutMax;

        var result = new List<MpcPoint>(curve.Count);
        foreach (var p in curve)
        {
            double pvDev = p.Pv - ideal;
            double t = pvDev / halfSpan;
            double mv = mvHigh + (mvLow - mvHigh) * (t + 1.0) / 2.0;
            mv = Math.Clamp(mv, physMin, physMax);

            result.Add(new MpcPoint
            {
                Index = p.Index,
                Pv = p.Pv,
                Mv = mv,
                Zone = p.Zone
            });
        }
        return result;
    }

    /// <summary>Constroi faixa de varredura: [PvMin, PvMax] ou estendida 10% alem dos limites.</summary>
    private static double[] BuildSweepRange(TechnologyObject main, int n, bool extend)
    {
        var c = main.Configuration;
        int nn = Math.Max(2, n);
        if (!extend) return Linspace(c.PvMin, c.PvMax, nn);
        double margin = 0.1 * (c.PvMax - c.PvMin);
        return Linspace(c.PvMin - margin, c.PvMax + margin, nn);
    }

    /// <summary>Constroi camada fuzzy Sugeno (3 termos, saida -1/0/+1). Logica identica ao v1.</summary>
    private static (List<FuzzyAdjustmentTerm> terms, List<FuzzyAdjustmentRule> rules)
        BuildSugenoLayer(TechnologyObject main)
    {
        var c = main.Configuration;
        var span = c.PvMax - c.PvMin;
        var terms = new List<FuzzyAdjustmentTerm>
        {
            new() { Name = "Negativo", A = -span, B = -span / 2, C = 0 },
            new() { Name = "Zero", A = -span / 2, B = 0, C = span / 2 },
            new() { Name = "Positivo", A = 0, B = span / 2, C = span }
        };
        var rules = new List<FuzzyAdjustmentRule>
        {
            new() { Antecedent = "Negativo", Output = -1.0 },
            new() { Antecedent = "Zero", Output = 0.0 },
            new() { Antecedent = "Positivo", Output = 1.0 }
        };
        return (terms, rules);
    }

    /// <summary>
    /// Atribui a curva ao Linearizer do TO principal E adiciona uma copia em
    /// CalcResult.Linearizers (compatibilidade com a UI existente da Fase 1).
    /// Na Fase 2, a UI passara a ler de TO.Linearizer diretamente e o
    /// CalcResult.Linearizers sera removido.
    /// </summary>
    private static void AssignToLinearizer(TechnologyObject main, CalcResult r, string name, string typeLabel, List<MpcPoint> curve, string notes)
    {
        var inputs = curve.Select(p => p.Pv).ToArray();
        var outputs = curve.Select(p => p.Mv).ToArray();

        // Preenche o Linearizer do TO (modelo TIA Portal-like)
        main.Linearizer.Name = name;
        main.Linearizer.TypeLabel = typeLabel;
        main.Linearizer.Notes = notes;
        main.Linearizer.InputPts = inputs;
        main.Linearizer.OutputPts = outputs;

        // Compatibilidade: adiciona tambem em CalcResult.Linearizers para a UI atual
        r.Linearizers.Add(new Linearizer
        {
            Name = name,
            TypeLabel = typeLabel,
            Notes = notes,
            InputPts = inputs,
            OutputPts = outputs
        });
    }

    private static double[] Linspace(double min, double max, int n)
    {
        if (n <= 1) return new[] { min };
        var arr = new double[n];
        var step = (max - min) / (n - 1);
        for (int i = 0; i < n; i++) arr[i] = min + i * step;
        return arr;
    }

    private static EngineeringUnit ParseUnit(string unit)
        => unit?.Trim() switch
        {
            "%" => EngineeringUnit.Percent,
            "C" or "°C" => EngineeringUnit.Celsius,
            "bar" => EngineeringUnit.Bar,
            _ => EngineeringUnit.Custom(unit ?? "-", "unidade customizada")
        };

    /// <summary>Atualiza a secao Diagnostics do TO principal (zona, erro, severidade, alarmes).</summary>
    private static void UpdateMainDiagnostics(AcsProject p, TechnologyObject main, double sp, CalcResult r)
    {
        var c = main.Configuration;
        var d = main.Diagnostics;

        // Zona e erro no SP (ponto de operacao)
        d.Zone = main.ZoneOf(sp);
        d.Erro = sp - c.PvIdeal;

        // Severidade auxiliar no SP
        double sev = ComputeAuxiliarySeverity(p, c.PvIdeal, out var detail);
        d.SeveridadeAux = sev;
        d.Detail = detail;
        d.Alarmes.Clear();

        // Alarme: PV principal fora da faixa
        if (sp < c.PvMin || sp > c.PvMax)
            d.Alarmes.Add(new ToAlarm { Code = "PV_OUT_OF_RANGE", Severity = "WARN",
                Message = $"SP {sp:F3} fora da faixa [{c.PvMin:F3}, {c.PvMax:F3}]" });

        // Alarme: severidade auxiliar elevada
        if (sev > 0.5)
            d.Alarmes.Add(new ToAlarm { Code = "AUX_HIGH_SEVERITY", Severity = "WARN",
                Message = $"Severidade auxiliar elevada: {sev:F2} ({detail})" });

        // Alarmes por auxiliar em zona ruim
        foreach (var aux in p.Station.AuxiliaryTechnologyObjects)
        {
            double auxValue = EstimateAuxiliaryValue(c.PvIdeal, main, aux);
            if (aux.IsInBadZone(auxValue))
                d.Alarmes.Add(new ToAlarm { Code = "AUX_BAD_ZONE", Severity = "WARN",
                    Message = $"{aux.Name}={auxValue:F2} em zona ruim [{aux.Configuration.Behavior}]" });
        }
    }

    // ================================================================
    //  CSV Export (compatibilidade - mesmo formato do v1)
    // ================================================================

    /// <summary>
    /// Atualiza as tags nominais de TODOS os TOs no ponto de operacao (SP),
    /// para a Watch Table da Fase 3. Para o TO principal:
    ///   - PV = SP (ponto de operacao varrido)
    ///   - SP = effectiveSp
    ///   - MV = saida do controlador no SP (interpolada da curva principal)
    /// Para TOs auxiliares:
    ///   - PV = valor estimado dado o SP do principal (EstimateAuxiliaryValue)
    ///   - SP/MV = 0 (nao aplicavel - auxiliares nao tem SP/MV proprio)
    ///
    /// As tags PV/SP dos auxiliares ficam forcadas como leitura; so o principal
    /// e editavel na Watch Table (IsEditable = PV/SP).
    /// </summary>
    private static void UpdateAllTags(AcsProject p, TechnologyObject main, double sp)
    {
        var c = main.Configuration;

        // --- TO principal ---
        main.Tags.Pv.Value = sp;
        main.Tags.Sp.Value = sp;
        // MV no SP: interpola da curva principal gerada (ponto mais proximo)
        if (main.Linearizer.Count > 0)
        {
            double mvAtSp = InterpolateLinearizer(main.Linearizer.InputPts, main.Linearizer.OutputPts, sp);
            main.Tags.Mv.Value = mvAtSp;
        }
        main.Tags.Pv.Quality = "GOOD";
        main.Tags.Sp.Quality = "GOOD";
        main.Tags.Mv.Quality = "GOOD";

        // --- TOs auxiliares ---
        foreach (var aux in p.Station.AuxiliaryTechnologyObjects)
        {
            double auxValue = EstimateAuxiliaryValue(sp, main, aux);
            aux.Tags.Pv.Value = auxValue;
            aux.Tags.Pv.Quality = "GOOD";
            // Auxiliares nao tem SP/MV proprio no modelo atual
            aux.Tags.Sp.Value = 0;
            aux.Tags.Sp.Quality = "BAD";
            aux.Tags.Mv.Value = 0;
            aux.Tags.Mv.Quality = "BAD";
        }
    }

    /// <summary>Interpolacao linear numa curva (InputPts -> OutputPts). Extrapolacao com a borda mais proxima.</summary>
    private static double InterpolateLinearizer(double[] xs, double[] ys, double x)
    {
        if (xs.Length == 0) return 0;
        if (xs.Length == 1) return ys[0];
        if (x <= xs[0]) return ys[0];
        if (x >= xs[^1]) return ys[^1];
        for (int i = 0; i < xs.Length - 1; i++)
        {
            if (x >= xs[i] && x <= xs[i + 1])
            {
                double t = (x - xs[i]) / (xs[i + 1] - xs[i]);
                return ys[i] + t * (ys[i + 1] - ys[i]);
            }
        }
        return ys[^1];
    }

    /// <summary>Exporta curva principal em CSV (separador ; decimal ,).</summary>
    public static void ExportMpcCsv(CalcResult result, string path)
    {
        using var w = new StreamWriter(path);
        w.WriteLine($"# Motor: {result.MotorName}; Estrategia: {result.StrategyName}; Status: {result.Status}");
        w.WriteLine("Pt;PV;MV;Zona");
        var ci = new CultureInfo("pt-BR");
        foreach (var p in result.MainCurve)
            w.WriteLine($"{p.Index};{p.Pv.ToString("F4", ci)};{p.Mv.ToString("F4", ci)};{p.Zone ?? ""}");
    }

    /// <summary>Exporta linearizadores em CSVs na subpasta csv/.</summary>
    public static void ExportLinearizersCsv(CalcResult result, string folder)
    {
        Directory.CreateDirectory(folder);
        var ci = new CultureInfo("pt-BR");
        foreach (var lin in result.Linearizers)
        {
            var safeName = string.Concat(lin.Name.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
            var path = Path.Combine(folder, safeName + ".csv");
            using var w = new StreamWriter(path);
            w.WriteLine($"# {lin.Name} [{lin.TypeLabel}] - {lin.Notes}");
            w.WriteLine("Pt;Entrada;Saida");
            for (int i = 0; i < lin.InputPts.Length; i++)
                w.WriteLine($"{i + 1};{lin.InputPts[i].ToString("F4", ci)};{lin.OutputPts[i].ToString("F4", ci)}");
        }
    }
}
