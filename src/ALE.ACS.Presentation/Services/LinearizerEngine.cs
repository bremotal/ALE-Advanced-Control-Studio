using System.Globalization;
using System.IO;
using ALE.ACS.Engine.Abstractions;
using ALE.ACS.Engine.Cascade;
using ALE.ACS.Engine.Combination;
using ALE.ACS.Engine.Core;
using ALE.ACS.Engine.Mpc;
using ALE.ACS.Engine.ProcessVariables;
using ALE.ACS.Presentation.Services.Models;

namespace ALE.ACS.Presentation.Services;

/// <summary>
/// Motor principal do tester. Varre a faixa da variavel PRINCIPAL (PvMin -> PvMax)
/// executando o motor ALE.ACS selecionado em cada ponto, e gera:
///   - curva principal (PV -> MV) - mostrada na aba Resultados
///   - linearizador da principal (PV -> MV) - mostrado na aba Linearizadores
///   - linearizador por variavel AUXILIAR (Valor -> Peso fuzzy) - um por auxiliar
///
/// Usa os motores REAIS: MpcController, PidController, FuzzyGainScheduler (Sugeno
/// auto-contido), FuzzyMpcController, PidFuzzyController.
/// </summary>
public static class LinearizerEngine
{
    /// <summary>Executa o motor selecionado varrendo a faixa de PV.</summary>
    public static CalcResult Calculate(FuzzyProject project)
    {
        var result = new CalcResult();
        var main = project.MainVariable;
        if (main is null)
        {
            result.Status = "ERRO: marque uma variavel como PRINCIPAL.";
            return result;
        }

        // ---- Valida Setpoint: deve estar dentro da faixa da variavel principal ----
        double effectiveSp = project.Setpoint;
        if (effectiveSp < main.Min || effectiveSp > main.Max)
        {
            // Fora da faixa: usa o Ideal da variavel principal como SP efetivo
            result.Messages.Add($"[AVISO] Setpoint {project.Setpoint:F3} fora da faixa [{main.Min:F3}, {main.Max:F3}]. Usando Ideal={main.Ideal:F3} como SP.");
            effectiveSp = main.Ideal;
        }

        result.MotorName = project.SelectedMotor.ToString();
        var scanTs = TimeSpan.FromSeconds(project.Motor.ScanSec);

        try
        {
            switch (project.SelectedMotor)
            {
                case TesterMotor.MpcPuro:
                    CalcMpc(project, main, effectiveSp, scanTs, result);
                    break;
                case TesterMotor.PidPuro:
                    CalcPid(project, main, effectiveSp, scanTs, result);
                    break;
                case TesterMotor.FuzzyPuro:
                    CalcFuzzy(project, main, effectiveSp, scanTs, result);
                    break;
                case TesterMotor.FuzzyMpc:
                    CalcFuzzyMpc(project, main, effectiveSp, scanTs, result);
                    break;
                case TesterMotor.PidFuzzy:
                    CalcPidFuzzy(project, main, effectiveSp, scanTs, result);
                    break;
            }

            // ---- Linearizadores por variavel AUXILIAR (curva Valor -> Peso fuzzy) ----
            BuildAuxiliaryLinearizers(project, main, result);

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
    private static void CalcMpc(FuzzyProject p, FuzzyVariable main, double sp, TimeSpan ts, CalcResult r)
    {
        var (spVar, mvVar, pvVar) = BuildProcessVariables(p, main, sp);
        var model = ProcessModel.FirstOrder(p.Motor.ProcessGain, p.Motor.ProcessTau, ts.TotalSeconds, "mdl");
        var spec = new MpcSpec
        {
            Name = p.Name + "_MPC",
            Setpoint = spVar, Manipulated = mvVar, Controlled = pvVar,
            ScanTime = ts, Model = model,
            PredictionHorizon = p.Motor.PredictionHorizon,
            ControlHorizon = p.Motor.ControlHorizon,
            OutputWeight = p.Motor.OutputWeight,
            InputWeight = p.Motor.InputWeight,
            InputMin = p.Motor.OutMin, InputMax = p.Motor.OutMax,
            InputRateMin = -0.5 * (p.Motor.OutMax - p.Motor.OutMin),
            InputRateMax = 0.5 * (p.Motor.OutMax - p.Motor.OutMin)
        };
        var controller = new MpcController(spec);

        var curve = SweepPv(controller, p, main, sp, mvVar.Name, r);
        curve = ApplyAction(curve, p.Motor.Action);
        curve = MapToOperatingRange(curve, main, p.Motor);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        r.Linearizers.Add(ToLinearizer("MPC_Main", "MPC", curve, pvVar, mvVar));
        r.Messages.Add($"MPC: Hp={spec.PredictionHorizon}, Hu={spec.ControlHorizon}, Q={spec.OutputWeight}, R={spec.InputWeight}, acao={p.Motor.Action}");
    }

    // ================================================================
    //  PID PURO
    // ================================================================
    private static void CalcPid(FuzzyProject p, FuzzyVariable main, double sp, TimeSpan ts, CalcResult r)
    {
        var (spVar, mvVar, pvVar) = BuildProcessVariables(p, main, sp);
        var spec = new PidSpec(
            p.Name + "_PID", spVar, mvVar, pvVar, ts)
        {
            Kp = p.Motor.Kp, Ti = p.Motor.Ti, Td = p.Motor.Td,
            N = p.Motor.N, OutMin = p.Motor.OutMin, OutMax = p.Motor.OutMax
        };
        var controller = new PidController(spec);

        var curve = SweepPv(controller, p, main, sp, mvVar.Name, r);
        curve = ApplyAction(curve, p.Motor.Action);
        curve = MapToOperatingRange(curve, main, p.Motor);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        r.Linearizers.Add(ToLinearizer("PID_Main", "PID", curve, pvVar, mvVar));
        r.Messages.Add($"PID: Kp={spec.Kp}, Ti={spec.Ti}s, Td={spec.Td}s, N={spec.N}, acao={p.Motor.Action}");
    }

    // ================================================================
    //  FUZZY PURO (camada Sugeno auto-contida - NAO depende do Mamdani stub)
    // ================================================================
    private static void CalcFuzzy(FuzzyProject p, FuzzyVariable main, double sp, TimeSpan ts, CalcResult r)
    {
        var (terms, rules) = BuildSugenoLayer(main);
        var scheduler = new FuzzyGainScheduler(terms, rules);

        double mvMid = (p.Motor.OutMin + p.Motor.OutMax) / 2.0;
        double mvHalf = (p.Motor.OutMax - p.Motor.OutMin) / 2.0;

        var pvArr = BuildSweepRange(main, p.Motor.CurveN, p.Motor.ExtendCurve);
        var mvArr = new double[pvArr.Length];

        for (int i = 0; i < pvArr.Length; i++)
        {
            var error = sp - pvArr[i];
            var fuzzyOut = scheduler.Evaluate(error);
            // Acao Reversa inverte a saida fuzzy (erro positivo -> MV baixa)
            if (p.Motor.Action == ControlAction.Reversa) fuzzyOut = -fuzzyOut;
            mvArr[i] = mvMid + fuzzyOut * mvHalf;
        }

        var curve = pvArr.Select((pvVal, i) => new MpcPoint
        {
            Index = i + 1,
            Pv = pvVal,
            Mv = mvArr[i],
            Zone = ZoneOf(pvVal, main)
        }).ToList();

        curve = MapToOperatingRange(curve, main, p.Motor);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        r.Linearizers.Add(ToLinearizer("Fuzzy_Main", "FUZZY", curve, main, p.Motor));
        r.Messages.Add($"Fuzzy Puro (Sugeno auto-contido): {rules.Count} regras | SP={sp:F3} | MV=[{p.Motor.OutMin:F1},{p.Motor.OutMax:F1}] | acao={p.Motor.Action}");
    }

    // ================================================================
    //  FUZZY + MPC
    // ================================================================
    private static void CalcFuzzyMpc(FuzzyProject p, FuzzyVariable main, double sp, TimeSpan ts, CalcResult r)
    {
        var (spVar, mvVar, pvVar) = BuildProcessVariables(p, main, sp);
        var model = ProcessModel.FirstOrder(p.Motor.ProcessGain, p.Motor.ProcessTau, ts.TotalSeconds, "mdl");
        var mpcSpec = new MpcSpec
        {
            Name = p.Name + "_MPC",
            Setpoint = spVar, Manipulated = mvVar, Controlled = pvVar,
            ScanTime = ts, Model = model,
            PredictionHorizon = p.Motor.PredictionHorizon,
            ControlHorizon = p.Motor.ControlHorizon,
            OutputWeight = p.Motor.OutputWeight,
            InputWeight = p.Motor.InputWeight,
            InputMin = p.Motor.OutMin, InputMax = p.Motor.OutMax,
            InputRateMin = -0.5 * (p.Motor.OutMax - p.Motor.OutMin),
            InputRateMax = 0.5 * (p.Motor.OutMax - p.Motor.OutMin)
        };
        var (terms, rules) = BuildSugenoLayer(main);
        var fuzzyMpcSpec = new FuzzyMpcSpec
        {
            InnerMpc = mpcSpec,
            Strategy = p.Motor.Strategy,
            FuzzyTerms = terms,
            FuzzyRules = rules,
            FuzzyGain = p.Motor.FuzzyGain
        };
        var controller = new FuzzyMpcController(fuzzyMpcSpec);

        r.StrategyName = fuzzyMpcSpec.Strategy.ToString();
        var curve = SweepPv(controller, p, main, sp, mvVar.Name, r);
        curve = ApplyAction(curve, p.Motor.Action);
        curve = MapToOperatingRange(curve, main, p.Motor);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        r.Linearizers.Add(ToLinearizer($"FuzzyMpc_{fuzzyMpcSpec.Strategy}", "FUZZY+MPC", curve, pvVar, mvVar));
        r.Messages.Add($"Fuzzy+MPC [{fuzzyMpcSpec.Strategy}]: fuzzy={rules.Count}regras, gain={fuzzyMpcSpec.FuzzyGain} | Hp={mpcSpec.PredictionHorizon}, Hu={mpcSpec.ControlHorizon} | acao={p.Motor.Action}");
    }

    // ================================================================
    //  PID + FUZZY
    // ================================================================
    private static void CalcPidFuzzy(FuzzyProject p, FuzzyVariable main, double sp, TimeSpan ts, CalcResult r)
    {
        var (spVar, mvVar, pvVar) = BuildProcessVariables(p, main, sp);
        var pidSpec = new PidSpec(
            p.Name + "_PID", spVar, mvVar, pvVar, ts)
        {
            Kp = p.Motor.Kp, Ti = p.Motor.Ti, Td = p.Motor.Td,
            N = p.Motor.N, OutMin = p.Motor.OutMin, OutMax = p.Motor.OutMax
        };
        var (terms, rules) = BuildSugenoLayer(main);
        var pidFuzzySpec = new PidFuzzySpec
        {
            InnerPid = pidSpec,
            Strategy = p.Motor.Strategy,
            FuzzyTerms = terms,
            FuzzyRules = rules,
            FuzzyGain = p.Motor.FuzzyGain
        };
        var controller = new PidFuzzyController(pidFuzzySpec);

        r.StrategyName = pidFuzzySpec.Strategy.ToString();
        var curve = SweepPv(controller, p, main, sp, mvVar.Name, r);
        curve = ApplyAction(curve, p.Motor.Action);
        curve = MapToOperatingRange(curve, main, p.Motor);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        r.Linearizers.Add(ToLinearizer($"PidFuzzy_{pidFuzzySpec.Strategy}", "PID+FUZZY", curve, pvVar, mvVar));
        r.Messages.Add($"PID+Fuzzy [{pidFuzzySpec.Strategy}]: fuzzy={rules.Count}regras, gain={pidFuzzySpec.FuzzyGain} | Kp={pidSpec.Kp}, Ti={pidSpec.Ti}s | acao={p.Motor.Action}");
    }

    // ================================================================
    //  Linearizadores auxiliares (uma curva por variavel auxiliar)
    // ================================================================
    private static void BuildAuxiliaryLinearizers(FuzzyProject p, FuzzyVariable main, CalcResult r)
    {
        var auxiliares = p.Variables.Where(v => !v.IsMain).ToList();
        if (auxiliares.Count == 0)
        {
            r.Messages.Add("Nenhuma variavel auxiliar - somente linearizador da principal gerado.");
            return;
        }

        foreach (var aux in auxiliares)
        {
            // Para cada auxiliar: curva Valor -> Peso (contribuicao fuzzy ponderada)
            // O peso = Weight * Badness(valor) - ou seja, maximo na zona mais "ruim"
            // e zero quando o valor esta na faixa toleravel (conforme Behavior).
            // Ex.: temperatura de resfriamento (SoAcima) so gera peso quando > Max.
            int n = Math.Max(11, p.Motor.CurveN / 4);
            // Estende a faixa do auxiliar para mostrar tambem a regiao de saturacao
            double margin = 0.1 * aux.Span;
            var inputs = Linspace(aux.Min - margin, aux.Max + margin, n);
            var outputs = new double[n];

            for (int i = 0; i < n; i++)
            {
                double bad = aux.Badness(inputs[i]);
                outputs[i] = aux.Weight * bad;
            }

            r.Linearizers.Add(new Linearizer
            {
                Name = $"Aux_{aux.Name}",
                TypeLabel = "AUXILIAR",
                Notes = $"Variavel auxiliar '{aux.Name}' [{aux.Behavior}]: Valor->Peso fuzzy. Peso max={aux.Weight:F2} na zona ruim. Ideal={aux.Ideal:F2}",
                InputPts = inputs,
                OutputPts = outputs
            });
        }

        r.Messages.Add($"Linearizadores auxiliares: {auxiliares.Count} gerados (curva Valor->Peso, respeitando Behavior de cada variavel).");
    }

    /// <summary>
    /// Calcula o fator de correcao (0 a 1) derivado das variaveis AUXILIARES.
    /// Quando uma auxiliar esta em zona ruim (conforme seu Behavior), ela gera
    /// uma correcao que escala a agressividade do motor principal - mesmo se a
    /// PV principal estiver no Ideal. Retorna a severidade combinada ponderada.
    /// Ex.: temperatura auxiliar caindo abaixo do minimo -> severidade alta ->
    /// o motor principal atua mais rapido para prender alcool na coluna.
    /// </summary>
    private static double ComputeAuxiliarySeverity(FuzzyProject p, double mainPv, out string detail)
    {
        var auxiliares = p.Variables.Where(v => !v.IsMain).ToList();
        detail = "";
        if (auxiliares.Count == 0) return 0.0;

        // Para cada auxiliar, estima o valor assumido quando a PV principal esta em mainPv.
        // Usamos interpolacao linear do valor da auxiliar entre [Min,PV,Max] -> [aux.Min, aux.Ideal, aux.Max].
        // Isso aproxima o acoplamento processual sem exigir modelo rigido.
        double totalWeight = 0.0;
        double totalBadness = 0.0;
        var parts = new List<string>();

        foreach (var aux in auxiliares)
        {
            double auxValue = EstimateAuxiliaryValue(mainPv, p.MainVariable!, aux);
            double bad = aux.Badness(auxValue);
            if (bad > 1e-6)
            {
                totalBadness += bad * aux.Weight;
                totalWeight += aux.Weight;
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

    /// <summary>
    /// Estima o valor da variavel auxiliar dado o valor atual da PV principal.
    /// Mapeamento: PV principal em seu Min -> aux no Min; no Ideal -> aux no Ideal;
    /// no Max -> aux no Max; fora da faixa -> extrapolacao linear.
    /// </summary>
    private static double EstimateAuxiliaryValue(double mainPv, FuzzyVariable main, FuzzyVariable aux)
    {
        if (main.Span <= 1e-9) return aux.Ideal;
        double t;
        if (mainPv <= main.Ideal)
        {
            // Trecho Min -> Ideal
            double denom = main.Ideal - main.Min;
            t = denom > 1e-9 ? (mainPv - main.Min) / denom : 0.0;
            t = Math.Clamp(t, -0.2, 1.2);
            return aux.Min + t * (aux.Ideal - aux.Min);
        }
        else
        {
            // Trecho Ideal -> Max
            double denom = main.Max - main.Ideal;
            t = denom > 1e-9 ? (mainPv - main.Ideal) / denom : 0.0;
            t = Math.Clamp(t, -0.2, 1.2);
            return aux.Ideal + t * (aux.Max - aux.Ideal);
        }
    }

    /// <summary>
    /// Aplica a influencia das variaveis AUXILIARES sobre a curva principal. Quando uma
    /// auxiliar esta em zona ruim (conforme seu Behavior), ela empurra a MV alem do que
    /// o PV principal sozinho indicaria - mesmo se a PV principal estiver no Ideal.
    ///
    /// Ex.: grau alcoolico (PV principal) no Ideal, mas temperatura auxiliar caindo abaixo
    /// do minimo (SoAbaixo) -> o motor deve abrir mais a valvula para prender alcool na
    /// coluna, indo alem da faixa de operacao normal [MvOpMin, MvOpMax] ate os limites
    /// fisicos [OutMin, OutMax] (0-100%).
    ///
    /// O push e proporcional a severity * gain * (faixa fisica total), aplicado na direcao
    /// da acao corretora. A MV resultante e saturada nos limites fisicos da valvula.
    /// </summary>
    private static List<MpcPoint> ApplyAuxiliaryInfluence(List<MpcPoint> curve, FuzzyProject p, FuzzyVariable main, CalcResult r)
    {
        var auxiliares = p.Variables.Where(v => !v.IsMain).ToList();
        if (auxiliares.Count == 0) return curve;

        // Usa a faixa FISICA total (0-100%) como amplitude do push, para que a correcao
        // auxiliar possa levar a MV alem da faixa de operacao normal quando necessario.
        double physSpan = p.Motor.OutMax - p.Motor.OutMin;
        double gain = p.Motor.FuzzyGain;
        bool direta = p.Motor.Action == ControlAction.Direta;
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

            // Amplitude do push: severity * gain * 50% da faixa fisica (max ~50 pts de MV
            // quando severity=1 e gain=1). Isso permite extrapolar alem de MvOpMax/MvOpMin.
            double push = severity * gain * (physSpan / 2.0);

            // Direcao da correcao:
            //  - Acao DIRETA (ex.: aquecer/recheio): se PV principal abaixo do Ideal,
            //    queremos ABRIR mais a valvula (MV sobe). Se acima, FECHAR (MV desce).
            //  - Acao REVERSA (ex.: resfriar/dreno): inverte.
            // Observacao: a direcao tambem depende do tipo de desvio da auxiliar. Se a
            // auxiliar esta abaixo do minimo (ex.: temp caiu), no caso do alcool queremos
            // abrir mais a valvula para reter -> MV sobe (direta, PV principal qualquer).
            // Simplificacao: empurra na direcao que "abre" (sobe MV) quando a auxiliar
            // indica problema de retencao/falta, e "fecha" quando indica excesso. Como
            // nao temos sinal direto da auxiliar aqui, usamos a regra do PV principal:
            // abaixo do Ideal -> abre; acima -> fecha (direta). Isso cobre o caso tipico.
            double direction = pt.Pv < main.Ideal ? +1.0 : -1.0;
            if (!direta) direction = -direction;

            double newMv = Math.Clamp(baseMv + direction * push, p.Motor.OutMin, p.Motor.OutMax);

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
        BuildProcessVariables(FuzzyProject p, FuzzyVariable main, double sp)
    {
        var unit = ParseUnit(main.Unit);
        var spVar = new ProcessVariable(main.Name + "_SP", ProcessVariableKind.SP, unit, main.Min, main.Max, sp);
        var pvVar = new ProcessVariable(main.Name + "_PV", ProcessVariableKind.PV, unit, main.Min, main.Max);
        var mvVar = new ProcessVariable(main.Name + "_MV", ProcessVariableKind.MV, EngineeringUnit.Percent, p.Motor.OutMin, p.Motor.OutMax);
        return (spVar, mvVar, pvVar);
    }

    /// <summary>Varre PV de PvMin a PvMax executando o controller em cada ponto.</summary>
    private static List<MpcPoint> SweepPv(IController controller, FuzzyProject p, FuzzyVariable main, double sp, string mvName, CalcResult r)
    {
        var pvArr = BuildSweepRange(main, p.Motor.CurveN, p.Motor.ExtendCurve);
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
                Zone = ZoneOf(pvArr[i], main)
            });
        }

        return points;
    }

    /// <summary>Aplica a acao direta/reversa: Reversa inverte a MV em torno do ponto medio.</summary>
    private static List<MpcPoint> ApplyAction(List<MpcPoint> curve, ControlAction action)
    {
        if (action == ControlAction.Direta) return curve;
        // Reversa: espelha a MV em torno do ponto medio [mvMin, mvMax]
        var mvs = curve.Select(c => c.Mv).Where(v => !double.IsNaN(v)).ToList();
        if (mvs.Count == 0) return curve;
        double mvMin = mvs.Min(), mvMax = mvs.Max();
        double mid = (mvMin + mvMax) / 2.0;
        // Recria pontos com MV espelhada (MpcPoint eh class com init-only)
        return curve.Select(p => new MpcPoint
        {
            Index = p.Index,
            Pv = p.Pv,
            Mv = 2 * mid - p.Mv,
            Zone = p.Zone
        }).ToList();
    }

    /// <summary>
    /// Mapeia o PV diretamente para a faixa de OPERACAO REAL da valvula, descartando
    /// a MV "fisica" do motor (que depende de ganho/tau e fica comprimida em faixas
    /// estreitas de PV). A curva resultante e o linearizador PV->MV que o PLC usa.
    ///
    /// Ancoragem (acao DIRETA - MV sobe quando PV baixo):
    ///   PV = Ideal  -> MV = MvBias  (ponto central de operacao, ex.: 40%)
    ///   PV = Min    -> MV = MvOpMax (valvula abre no maximo da operacao, ex.: 70%)
    ///   PV = Max    -> MV = MvOpMin (valvula fecha no minimo da operacao, ex.: 15%)
    ///   PV fora de [Min, Max] -> extrapola linearmente ate saturar em OutMin/OutMax
    ///   (limites fisicos 0-100%). Isso DA ESPACO para as auxiliares empurrarem alem
    ///   da faixa de operacao quando uma variavel auxiliar esta em zona ruim.
    ///
    /// Acao REVERSA inverte MvOpMax/MvOpMin (ex.: resfriamento - MV sobe quando PV alto).
    /// A forma da curva do motor original e descartada: o linearizador de PLC e
    /// determinado pela geometria PV->faixa de operacao, nao pelo modelo dinamico.
    /// </summary>
    private static List<MpcPoint> MapToOperatingRange(List<MpcPoint> curve, FuzzyVariable main, MotorParams motor)
    {
        if (curve.Count == 0) return curve;

        double ideal = main.Ideal;
        double span = main.Max - main.Min;
        if (span <= 1e-9) span = 1.0;
        double halfSpan = span / 2.0;

        bool direta = motor.Action == ControlAction.Direta;
        // mvHigh = MV quando PV bem abaixo do Ideal; mvLow = MV quando PV bem acima.
        // Acao direta: PV baixo -> abre valvula (MV alta); PV alto -> fecha (MV baixa).
        double mvHigh = direta ? motor.MvOpMax : motor.MvOpMin;
        double mvLow  = direta ? motor.MvOpMin : motor.MvOpMax;

        double physMin = motor.OutMin;
        double physMax = motor.OutMax;

        var result = new List<MpcPoint>(curve.Count);
        foreach (var p in curve)
        {
            double pvDev = p.Pv - ideal;          // >0 se PV acima do Ideal
            double t = pvDev / halfSpan;          // ~-1 no Min, ~+1 no Max
            // Interpola entre mvHigh (t=-1) e mvLow (t=+1); t=0 -> ponto medio.
            // Nao usamos MvBias aqui para manter a transformacao afim e estavel;
            // MvBias fica como referencia visual/UI. O ponto medio natural entre
            // MvOpMin e MvOpMax cumpre o papel de bias de operacao.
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

    /// <summary>Constroi faixa de varredura: [Min, Max] ou estendida 10% alem dos limites.</summary>
    private static double[] BuildSweepRange(FuzzyVariable main, int n, bool extend)
    {
        int nn = Math.Max(2, n);
        if (!extend) return Linspace(main.Min, main.Max, nn);
        // Estende 10% alem de cada borda para mostrar saturacao
        double margin = 0.1 * (main.Max - main.Min);
        return Linspace(main.Min - margin, main.Max + margin, nn);
    }

    /// <summary>Constroi camada fuzzy Sugeno (3 termos, saida -1/0/+1) para combinacoes e fuzzy puro.</summary>
    private static (List<FuzzyAdjustmentTerm> terms, List<FuzzyAdjustmentRule> rules)
        BuildSugenoLayer(FuzzyVariable main)
    {
        var span = main.Max - main.Min;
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

    private static Linearizer ToLinearizer(string name, string typeLabel, List<MpcPoint> curve, ProcessVariable pv, ProcessVariable mv)
        => MakeLinearizer(name, typeLabel, curve.Select(p => p.Pv).ToArray(), curve.Select(p => p.Mv).ToArray(),
            $"{name}: {pv.Name}->{mv.Name}, {curve.Count} pts");

    private static Linearizer ToLinearizer(string name, string typeLabel, List<MpcPoint> curve, FuzzyVariable main, MotorParams motor)
        => MakeLinearizer(name, typeLabel, curve.Select(p => p.Pv).ToArray(), curve.Select(p => p.Mv).ToArray(),
            $"{name}: {main.Name}_PV->{main.Name}_MV, {curve.Count} pts | MV=[{motor.OutMin:F1},{motor.OutMax:F1}]");

    private static Linearizer MakeLinearizer(string name, string typeLabel, double[] inputs, double[] outputs, string notes)
        => new() { Name = name, TypeLabel = typeLabel, Notes = notes, InputPts = inputs, OutputPts = outputs };

    private static double[] Linspace(double min, double max, int n)
    {
        if (n <= 1) return new[] { min };
        var arr = new double[n];
        var step = (max - min) / (n - 1);
        for (int i = 0; i < n; i++) arr[i] = min + i * step;
        return arr;
    }

    private static string ZoneOf(double value, FuzzyVariable main)
    {
        // Zonas respeitam o Behavior da variavel: so marcamos como "ruim"
        // as regioes que o Behavior considera problematicas.
        bool badBelow = main.Behavior is VariableBehavior.Ambos or VariableBehavior.SoAbaixo;
        bool badAbove = main.Behavior is VariableBehavior.Ambos or VariableBehavior.SoAcima;

        if (value < main.Min && badBelow) return "ABAIXO_MIN";
        if (value > main.Max && badAbove) return "ACIMA_MAX";
        // Dentro da faixa: ainda classifica em relacao ao Ideal para visualizacao
        var ideal = main.Ideal;
        var span = main.Max - main.Min;
        var tol = 0.05 * span;
        if (Math.Abs(value - ideal) < tol) return "IDEAL";
        return value < ideal ? "BAIXO" : "ALTO";
    }

    private static EngineeringUnit ParseUnit(string unit)
        => unit?.Trim() switch
        {
            "%" => EngineeringUnit.Percent,
            "C" or "°C" => EngineeringUnit.Celsius,
            "bar" => EngineeringUnit.Bar,
            _ => EngineeringUnit.Custom(unit ?? "-", "unidade customizada")
        };

    // ================================================================
    //  CSV Export
    // ================================================================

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
