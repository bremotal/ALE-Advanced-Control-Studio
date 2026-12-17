using System.Globalization;
using System.IO;
using ALE.ACS.Engine.Abstractions;
using ALE.ACS.Engine.Cascade;   // v5.1.2: PidSpec, PidController, PidBlock (estavam dando CS0246)
using ALE.ACS.Engine.Core;
using ALE.ACS.Engine.Fuzzy;
using ALE.ACS.Engine.Fuzzy.Inference;
using ALE.ACS.Engine.Fuzzy.MembershipFunctions;
using ALE.ACS.Engine.Fuzzy.Rules;
using ALE.ACS.Engine.Fuzzy.Variables;
using ALE.ACS.Engine.Fuzzy.Defuzzification;   // v5.2: IDefuzzifier, CentroidDefuzzifier, MeanOfMaximumDefuzzifier
using ALE.ACS.Engine.Fuzzy.Types;             // v5.2: MembershipPoint (MFs amostradas em PWL)
using ALE.ACS.Engine.FuzzyMpc;
using ALE.ACS.Engine.Mpc;
using ALE.ACS.Engine.PidFuzzy;   // v5.1: API nova do PidFuzzy (FuzzyLayer + PidLayer + Strategy)
using ALE.ACS.Engine.ProcessVariables;
using ALE.ACS.Presentation.Services.Models;

// v5.1.1: Resolve CS0104 ("FuzzyVariable" ambiguo entre Models e Engine.Fuzzy.Variables).
// Fixa "FuzzyVariable" = Models.FuzzyVariable em todo o arquivo (usado em ~16 locais como
// tipo de 'main', parametros dos Calc*, etc.). O FuzzyVariable do engine so e usado dentro
// de BuildFuzzyController, onde o referenciamos pelo alias EngineFuzzyVariable.
using FuzzyVariable = ALE.ACS.Presentation.Services.Models.FuzzyVariable;
using EngineFuzzyVariable = ALE.ACS.Engine.Fuzzy.Variables.FuzzyVariable;

namespace ALE.ACS.Presentation.Services;

/// <summary>
/// Motor principal do tester. Varre a faixa da variavel PRINCIPAL (PvMin -> PvMax)
/// executando o motor ALE.ACS selecionado em cada ponto, e gera:
///   - curva principal (PV -> MV) - mostrada na aba Resultados
///   - linearizador da principal (PV -> MV) - mostrado na aba Linearizadores
///   - linearizador por variavel AUXILIAR (Valor -> Peso fuzzy) - um por auxiliar
///
/// v5: Usa os motores REAIS da API nova:
///   - MpcController (com Reset(bias) por ponto do sweep)
///   - FuzzyController (Sugeno/Mamdani com FuzzyType/MfShape/NTerms/Defuzzifier configuraveis)
///   - FuzzyMpcController (genuíno: FuzzyLayer + MpcLayer + Strategy)
///   - PidFuzzyController (genuíno: FuzzyLayer + PidLayer + Strategy)
/// A camada Combination antiga (FuzzyGainScheduler, FuzzyMpcSpec.InnerMpc) foi removida.
///
/// v5.1: Tuning REAL da fuzzy layer por Strategy. A OutputFunction linear y=a*erro+b
/// e calibrada conforme como cada Strategy consome a saida fuzzy:
///   - Supervisory: y em faixa PV, b=sp (fuzzyOutput vira SP do MPC/PID)
///   - Adaptive/GainScheduling: y em [0,100], b=50 (scale = fuzzyOutput/50)
///   - Hybridized: y em faixa MV, b=MvBias (centro da banda)
///   - FeedForward: y = offset MV, b=0 (somado a MV do PID)
///   - Selector: y em faixa MV, b=MvBias (MV direta quando selecionada)
/// O FuzzyGain do MotorParams escala a sensibilidade (a = FuzzyGain * ...).
///
/// UseMotorMv=true (default): a curva exibida usa a MV calculada pelo motor real.
/// UseMotorMv=false (legado): aplica MapToOperatingRange geometrico.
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
        var (inputMin, inputMax) = ResolveMvBounds(p.Motor);
        var spec = new MpcSpec
        {
            Name = p.Name + "_MPC",
            Setpoint = spVar, Manipulated = mvVar, Controlled = pvVar,
            ScanTime = ts, Model = model,
            PredictionHorizon = p.Motor.PredictionHorizon,
            ControlHorizon = p.Motor.ControlHorizon,
            OutputWeight = p.Motor.OutputWeight,
            InputWeight = p.Motor.InputWeight,
            InputMin = inputMin, InputMax = inputMax,
            InputRateMin = -0.5 * (p.Motor.OutMax - p.Motor.OutMin),
            InputRateMax = 0.5 * (p.Motor.OutMax - p.Motor.OutMin)
        };
        var controller = new MpcController(spec);

        var curve = SweepPv(controller, p, main, sp, mvVar.Name, r, resetBias: p.Motor.MvBias);
        if (p.Motor.Action == ControlAction.Reversa) curve = ApplyAction(curve, p.Motor.Action);
        if (!p.Motor.UseMotorMv) curve = MapToOperatingRange(curve, main, p.Motor);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        r.Linearizers.Add(ToLinearizer("MPC_Main", "MPC", curve, pvVar, mvVar));
        r.Messages.Add($"MPC: Hp={spec.PredictionHorizon}, Hu={spec.ControlHorizon}, Q={spec.OutputWeight}, R={spec.InputWeight}, acao={p.Motor.Action}, UseMotorMv={p.Motor.UseMotorMv}, MvClamp={p.Motor.MvClampEnabled}");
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

        var curve = SweepPv(controller, p, main, sp, mvVar.Name, r, resetBias: p.Motor.MvBias);
        if (p.Motor.Action == ControlAction.Reversa) curve = ApplyAction(curve, p.Motor.Action);
        if (!p.Motor.UseMotorMv) curve = MapToOperatingRange(curve, main, p.Motor);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        r.Linearizers.Add(ToLinearizer("PID_Main", "PID", curve, pvVar, mvVar));
        r.Messages.Add($"PID: Kp={spec.Kp}, Ti={spec.Ti}s, Td={spec.Td}s, N={spec.N}, acao={p.Motor.Action}, UseMotorMv={p.Motor.UseMotorMv}");
    }

    // ================================================================
    //  FUZZY PURO (v5.1: FuzzyController real, saida direta em MV)
    // ================================================================
    // Fuzzy puro nao tem Strategy. Tratamos como Selector: a saida fuzzy e a MV
    // direta (em faixa MV), com MvBias no neutro. A acao Direta/Reversa e aplicada
    // invertendo o sinal do erro antes de alimentar a fuzzy.
    private static void CalcFuzzy(FuzzyProject p, FuzzyVariable main, double sp, TimeSpan ts, CalcResult r)
    {
        var (spVar, mvVar, pvVar) = BuildProcessVariables(p, main, sp);
        // Fuzzy puro: strategy "virtual" Selector (saida = MV direta, b=MvBias)
        var fuzzy = BuildFuzzyController(main, p.Name + "_Fuzzy", CombinationStrategy.Selector, p.Motor, sp, isCombinationMotor: false, r);

        var pvArr = BuildSweepRange(main, p.Motor.CurveN, p.Motor.ExtendCurve);
        var mvArr = new double[pvArr.Length];

        for (int i = 0; i < pvArr.Length; i++)
        {
            var error = sp - pvArr[i];
            // Acao Reversa: inverte o erro antes da fuzzy (MV sobe quando PV>SP)
            if (p.Motor.Action == ControlAction.Reversa) error = -error;
            var inputs = new Dictionary<string, double> { { fuzzy.Inputs[0].Name, error } };
            mvArr[i] = fuzzy.Evaluate(inputs);
            // Clamp fisico
            mvArr[i] = Math.Clamp(mvArr[i], p.Motor.OutMin, p.Motor.OutMax);
        }

        var curve = pvArr.Select((pvVal, i) => new MpcPoint
        {
            Index = i + 1,
            Pv = pvVal,
            Mv = mvArr[i],
            Zone = ZoneOf(pvVal, main, p.Motor)
        }).ToList();

        ValidateFuzzyCurve(curve, r);   // v5.2: validador pos-sweep (todo motor com fuzzy)
        if (!p.Motor.UseMotorMv) curve = MapToOperatingRange(curve, main, p.Motor);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        r.Linearizers.Add(ToLinearizer("Fuzzy_Main", "FUZZY", curve, main, p.Motor));
        r.Messages.Add($"Fuzzy Puro (FuzzyController {fuzzy.EngineType} real): {fuzzy.Rules.Count} regras | NTerms={Math.Clamp(p.Motor.NTerms, 3, 9)} | MfShape={p.Motor.MfShape} | SP={sp:F3} | MV=[{p.Motor.OutMin:F1},{p.Motor.OutMax:F1}] | acao={p.Motor.Action} | saida=MV direta (b=MvBias={p.Motor.MvBias:F1})");
    }

    // ================================================================
    //  FUZZY + MPC (v5: FuzzyMpcController GENUINO + tuning por Strategy)
    // ================================================================
    private static void CalcFuzzyMpc(FuzzyProject p, FuzzyVariable main, double sp, TimeSpan ts, CalcResult r)
    {
        var (spVar, mvVar, pvVar) = BuildProcessVariables(p, main, sp);
        var model = ProcessModel.FirstOrder(p.Motor.ProcessGain, p.Motor.ProcessTau, ts.TotalSeconds, "mdl");
        var (inputMin, inputMax) = ResolveMvBounds(p.Motor);

        // MpcLayer real
        var mpcSpec = new MpcSpec
        {
            Name = p.Name + "_MPC",
            Setpoint = spVar, Manipulated = mvVar, Controlled = pvVar,
            ScanTime = ts, Model = model,
            PredictionHorizon = p.Motor.PredictionHorizon,
            ControlHorizon = p.Motor.ControlHorizon,
            OutputWeight = p.Motor.OutputWeight,
            InputWeight = p.Motor.InputWeight,
            InputMin = inputMin, InputMax = inputMax,
            InputRateMin = -0.5 * (p.Motor.OutMax - p.Motor.OutMin),
            InputRateMax = 0.5 * (p.Motor.OutMax - p.Motor.OutMin)
        };

        // FuzzyLayer real (FuzzyController) - TUNED por Strategy
        var fuzzyLayer = BuildFuzzyController(main, p.Name + "_FuzzyMpc_Fuzzy", p.Motor.Strategy, p.Motor, sp, isCombinationMotor: true, r);

        // FuzzyMpcSpec real (API nova)
        var fuzzyMpcSpec = new FuzzyMpcSpec
        {
            Name = p.Name + "_FuzzyMpc",
            FuzzyLayer = fuzzyLayer,
            MpcLayer = mpcSpec,
            Strategy = p.Motor.Strategy
        };

        // FuzzyMpcController GENUINO
        var controller = new FuzzyMpcController(fuzzyMpcSpec);

        r.StrategyName = fuzzyMpcSpec.Strategy.ToString();
        // Reset do MpcLayer interno antes de cada ponto (sweep independente)
        var curve = SweepPv(controller, p, main, sp, mvVar.Name, r, resetBias: p.Motor.MvBias, resetTarget: controller.MpcLayer);
        ValidateFuzzyCurve(curve, r);   // v5.2: validador pos-sweep (todo motor com fuzzy)
        if (p.Motor.Action == ControlAction.Reversa) curve = ApplyAction(curve, p.Motor.Action);
        if (!p.Motor.UseMotorMv) curve = MapToOperatingRange(curve, main, p.Motor);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        r.Linearizers.Add(ToLinearizer($"FuzzyMpc_{fuzzyMpcSpec.Strategy}", "FUZZY+MPC", curve, pvVar, mvVar));
        r.Messages.Add($"Fuzzy+MPC [{fuzzyMpcSpec.Strategy}] (FuzzyMpcController genuino): fuzzy={fuzzyLayer.Rules.Count}regras | Hp={mpcSpec.PredictionHorizon}, Hu={mpcSpec.ControlHorizon} | acao={p.Motor.Action} | UseMotorMv={p.Motor.UseMotorMv} | MvClamp={p.Motor.MvClampEnabled} | FuzzyGain={p.Motor.FuzzyGain}");
        r.Messages.Add($"Fuzzy tuning [{fuzzyMpcSpec.Strategy}]: {DescribeFuzzyTuning(p.Motor.Strategy, p.Motor, main, sp)}");
    }

    // ================================================================
    //  PID + FUZZY (v5.1: PidFuzzyController GENUINO - API nova)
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

        // PidFuzzy so aceita: GainScheduling, Supervisory, FeedForward, Selector.
        // Adaptive e Hybridized nao sao validos -> fallback GainScheduling + aviso.
        var strategy = p.Motor.Strategy;
        var validForPidFuzzy = strategy is CombinationStrategy.GainScheduling
            or CombinationStrategy.Supervisory
            or CombinationStrategy.FeedForward
            or CombinationStrategy.Selector;
        if (!validForPidFuzzy)
        {
            r.Messages.Add($"[AVISO] Strategy {strategy} nao suportada por PID+Fuzzy. Usando GainScheduling.");
            strategy = CombinationStrategy.GainScheduling;
        }

        // FuzzyLayer real (FuzzyController) - TUNED por Strategy
        var fuzzyLayer = BuildFuzzyController(main, p.Name + "_PidFuzzy_Fuzzy", strategy, p.Motor, sp, isCombinationMotor: true, r);

        // PidFuzzySpec real (API nova)
        var pidFuzzySpec = new PidFuzzySpec
        {
            Name = p.Name + "_PidFuzzy",
            FuzzyLayer = fuzzyLayer,
            PidLayer = pidSpec,
            Strategy = strategy
        };

        // PidFuzzyController GENUINO
        var controller = new PidFuzzyController(pidFuzzySpec);

        r.StrategyName = pidFuzzySpec.Strategy.ToString();
        var curve = SweepPv(controller, p, main, sp, mvVar.Name, r, resetBias: p.Motor.MvBias);
        ValidateFuzzyCurve(curve, r);   // v5.2: validador pos-sweep (todo motor com fuzzy)
        if (p.Motor.Action == ControlAction.Reversa) curve = ApplyAction(curve, p.Motor.Action);
        if (!p.Motor.UseMotorMv) curve = MapToOperatingRange(curve, main, p.Motor);
        curve = ApplyAuxiliaryInfluence(curve, p, main, r);
        r.MainCurve.AddRange(curve);
        r.Linearizers.Add(ToLinearizer($"PidFuzzy_{pidFuzzySpec.Strategy}", "PID+FUZZY", curve, pvVar, mvVar));
        r.Messages.Add($"PID+Fuzzy [{pidFuzzySpec.Strategy}] (PidFuzzyController genuino): fuzzy={fuzzyLayer.Rules.Count}regras | Kp={pidSpec.Kp}, Ti={pidSpec.Ti}s | acao={p.Motor.Action} | FuzzyGain={p.Motor.FuzzyGain}");
        r.Messages.Add($"Fuzzy tuning [{pidFuzzySpec.Strategy}]: {DescribeFuzzyTuning(strategy, p.Motor, main, sp)}");
    }

    // ================================================================
    //  Linearizadores auxiliares (uma curva por variavel auxiliar)
    // ================================================================
    /// <summary>
    /// Resolve o G (fracao de ganho, ex. 0.20 = +-20%) aplicavel a TODAS as auxiliares.
    ///
    /// v5.1.4 - Estrategia do motor (campo Motor.AuxGainLimit):
    ///  - AuxGainLimit == 0  -> AUTO: o motor calcula G a partir da banda de manobra.
    ///    Racional: a correcao das auxiliares nao deve ultrapassar a faixa de operacao
    ///    disponivel da MV. G_auto = (OutMax - OutMin) > 0 ? (MvOpMax - MvOpMin) / (OutMax - OutMin) : 0.
    ///    Ex.: fisica 0-100, operacao 15-70 -> G_auto = 55/100 = 0.55 -> fator [0.45, 1.55].
    ///    Limitado a [0, 1] (a faixa de operacao nao pode ser maior que a fisica).
    ///  - AuxGainLimit &gt; 1.0 -> MANUAL: G = AuxGainLimit - 1 (projeto antigo).
    ///    Ex.: 1.8 -> G = 0.8 -> fator [0.2, 1.8] (ate +-80%).
    ///  - AuxGainLimit == 1.0 -> G = 0 (sem influencia; fator sempre 1.0).
    ///
    /// IMPORTANTE: o Weight de cada variavel auxiliar NAO entra aqui. Weight e PESO RELATIVO
    /// (como combinar auxiliares entre si), nao magnitude do ganho. A magnitude vem deste G.
    /// </summary>
    private static double ResolveAuxGain(MotorParams motor)
    {
        const double gAutoFloor = 0.10;  // piso do auto: garante alguma correcao mesmo com banda larga
        const double gAutoCeil = 0.50;   // teto do auto: evita ganho absurdo em banda estreita

        if (motor.AuxGainLimit <= 0.0)
        {
            // AUTO: banda de operacao vs faixa fisica.
            double physSpan = motor.OutMax - motor.OutMin;
            if (physSpan <= 1e-9) return 0.0;
            double opSpan = motor.MvOpMax - motor.MvOpMin;
            double gAuto = Math.Clamp(opSpan / physSpan, 0.0, 1.0);
            // Aplica piso/tego para faixas razoaveis; permite ao FuzzyGain escalar.
            gAuto = Math.Clamp(gAuto, gAutoFloor, gAutoCeil) * motor.FuzzyGain;
            return Math.Clamp(gAuto, 0.0, 1.0);
        }

        // MANUAL: V-1. 1.8 -> 0.8; 1.0 -> 0; clampado em [0,1].
        double gManual = Math.Clamp(motor.AuxGainLimit - 1.0, 0.0, 1.0);
        return gManual * motor.FuzzyGain;
    }

    /// <summary>
    /// Gera os linearizadores das variaveis AUXILIARES.
    ///
    /// v5.1.4: a curva e "Valor -> FATOR DE GANHO multiplicativo" centrado em 1.0, no
    /// intervalo [1-G, 1+G], onde G vem de ResolveAuxGain (estrategia do motor: auto ou
    /// manual via AuxGainLimit). O Weight de cada auxiliar NAO afeta a faixa da curva -
    /// ele e peso relativo, usado so em ComputeAuxiliaryGainFactor para combinar auxiliares.
    /// Aqui cada linearizador mostra o fator REAL que aquela variavel imporia se atuasse sozinha.
    ///
    /// Interpretacao (acao DIRETA auxiliar->MV):
    ///  - valor no Ideal       -> fator 1.00 (MV inalterada: 10% * 1.0 = 10%).
    ///  - valor acima do Ideal -> fator 1+G (ganho: 10% * 1.2 = 12% quando G=0.20).
    ///  - valor abaixo do Ideal -> fator 1-G (reducao: 10% * 0.8 = 8%).
    ///
    /// Por Behavior (respeitando quais zonas sao "ruins"):
    ///  - Ambos:    fator em [1-G, 1+G] (corrige nos dois lados, com sinal).
    ///  - SoAcima:  fator em [1.00, 1+G] (so ganha quando acima do Max; abaixo e zona boa).
    ///  - SoAbaixo: fator em [1-G, 1.00] (so reduz quando abaixo do Min; acima e zona boa).
    /// </summary>
    private static void BuildAuxiliaryLinearizers(FuzzyProject p, FuzzyVariable main, CalcResult r)
    {
        var auxiliares = p.Variables.Where(v => !v.IsMain).ToList();
        if (auxiliares.Count == 0)
        {
            r.Messages.Add("Nenhuma variavel auxiliar - somente linearizador da principal gerado.");
            return;
        }

        double g = ResolveAuxGain(p.Motor);
        string gSource = p.Motor.AuxGainLimit <= 0.0
            ? $"AUTO (op/phys * FuzzyGain) = {g:P0}"
            : $"MANUAL (AuxGainLimit {p.Motor.AuxGainLimit:F2} - 1 = {g / p.Motor.FuzzyGain:P0} * FuzzyGain {p.Motor.FuzzyGain:F1} = {g:P0})";

        foreach (var aux in auxiliares)
        {
            // v5.1.5: auxiliares usam o MESMO numero de pontos (CurveN) da variavel principal,
            // para que todas as tabelas tenham resolucao consistente (antes era CurveN/4, o que
            // gerava N/4+1 pontos e descompassava as tabelas auxiliares vs principal).
            int n = Math.Max(11, p.Motor.CurveN);
            double margin = 0.1 * aux.Span;
            var inputs = Linspace(aux.Min - margin, aux.Max + margin, n);
            var outputs = new double[n];

            for (int i = 0; i < n; i++)
            {
                // BadnessSigned ja respeita Behavior e Sense da variavel (conv. "aumentar MV = +").
                double signed = aux.BadnessSigned(inputs[i]); // [-1,+1]
                outputs[i] = 1.0 + signed * g;               // [1-g, 1+g]
            }

            string acimaDesc = aux.Sense == AuxSense.Direto ? "Acima do Ideal" : "Abaixo do Ideal";
            string abaixoDesc = aux.Sense == AuxSense.Direto ? "abaixo do Ideal" : "acima do Ideal";
            r.Linearizers.Add(new Linearizer
            {
                Name = $"Aux_{aux.Name}",
                TypeLabel = "AUXILIAR",
                Notes = $"Variavel auxiliar '{aux.Name}' [{aux.Behavior}/{aux.Sense}]: Valor->Fator de ganho (multiplicativo). " +
                        $"Faixa=[{1.0 - g:F2}, {1.0 + g:F2}] (G {gSource}). " +
                        $"{acimaDesc} -> x{1.0 + g:F2} (abre); {abaixoDesc} -> x{1.0 - g:F2} (fecha); no Ideal -> x1.00. " +
                        $"Weight {aux.Weight:F2} = peso relativo (combinacao). Ideal={aux.Ideal:F2}",
                InputPts = inputs,
                OutputPts = outputs
            });
        }

        r.Messages.Add($"Linearizadores auxiliares: {auxiliares.Count} gerados, {Math.Max(11, p.Motor.CurveN)} pts cada. G {gSource} -> fator [{1.0 - g:F2}, {1.0 + g:F2}]. Weight de cada aux = peso relativo; Sense = Direto/Reverso por variavel.");
    }

    /// <summary>
    /// Calcula o FATOR DE GANHO MULTIPLICATIVO combinado das variaveis AUXILIARES.
    /// Retorna valor centrado em 1.0 (1.0 = sem correcao).
    ///
    /// v5.1.4: o G (magnitude do ganho) vem de ResolveAuxGain (estrategia do motor).
    /// O Weight de cada auxiliar e PESO RELATIVO: combina os BadnessSigned por media
    /// ponderada (Weight normalizado), produzindo um signed combinado em [-1,+1].
    /// O fator final e 1 + signed_combinado * G, ja no intervalo [1-G, 1+G] do motor.
    ///
    /// v5.1.5: o SINAL de cada auxiliar vem de BadnessSigned, que ja respeita o Sense
    /// (Direto/Reverso) da variavel - "aumentar MV = positivo" na convencao desta engine.
    /// A inversao restante (if !direta) aplica a ACAO do motor (Direta/Reversa) sobre a
    /// relacao auxiliar->MV. Composicao final: signo = Sense_variavel XOR Action_motor.
    ///
    /// Convencao do sinal combinado (antes de aplicar Action do motor):
    ///   + = auxiliar pede AUMENTAR a MV (abrir valvula).
    ///   - = auxiliar pede DIMINUIR a MV (fechar valvula).
    /// </summary>
    private static double ComputeAuxiliaryGainFactor(FuzzyProject p, double mainPv, out string detail)
    {
        var auxiliares = p.Variables.Where(v => !v.IsMain).ToList();
        detail = "";
        if (auxiliares.Count == 0) return 1.0;

        double g = ResolveAuxGain(p.Motor);
        if (g <= 1e-9)
        {
            detail = "auxiliares: G=0 (sem influencia)";
            return 1.0;
        }

        bool direta = p.Motor.Action == ControlAction.Direta;

        // Media ponderada do BadnessSigned pelo Weight (peso RELATIVO).
        // BadnessSigned ja incorpora o Sense da variavel; aqui so aplicamos a Action do motor.
        double totalWeight = 0.0;
        double weightedSigned = 0.0;
        var parts = new List<string>();

        foreach (var aux in auxiliares)
        {
            double auxValue = EstimateAuxiliaryValue(mainPv, p.MainVariable!, aux);
            double signed = aux.BadnessSigned(auxValue);          // ja com Sense da variavel
            if (!direta) signed = -signed;                        // Action Reversa do motor: inverte
            double w = Math.Max(aux.Weight, 1e-9);
            weightedSigned += signed * w;
            totalWeight += w;
            if (Math.Abs(signed) > 1e-6)
                parts.Add($"{aux.Name}={auxValue:F2}(s={signed:+0.00;-0.00;0},{aux.Sense},w={aux.Weight:F2})");
        }

        double combinedSigned = totalWeight > 1e-9
            ? Math.Clamp(weightedSigned / totalWeight, -1.0, 1.0)
            : 0.0;

        double factor = 1.0 + combinedSigned * g;                 // [1-g, 1+g]
        factor = Math.Clamp(factor, 1.0 - g, 1.0 + g);

        detail = (parts.Count > 0 ? string.Join("; ", parts) + " -> " : "")
               + $"signed={combinedSigned:+0.00;-0.00;0}, G={g:P0}, fator={factor:F3}";
        return factor;
    }

    /// <summary>
    /// Estima o valor da variavel auxiliar dado o valor atual da PV principal.
    /// </summary>
    private static double EstimateAuxiliaryValue(double mainPv, FuzzyVariable main, FuzzyVariable aux)
    {
        if (main.Span <= 1e-9) return aux.Ideal;
        double t;
        if (mainPv <= main.Ideal)
        {
            double denom = main.Ideal - main.Min;
            t = denom > 1e-9 ? (mainPv - main.Min) / denom : 0.0;
            t = Math.Clamp(t, -0.2, 1.2);
            return aux.Min + t * (aux.Ideal - aux.Min);
        }
        else
        {
            double denom = main.Max - main.Ideal;
            t = denom > 1e-9 ? (mainPv - main.Ideal) / denom : 0.0;
            t = Math.Clamp(t, -0.2, 1.2);
            return aux.Ideal + t * (aux.Max - aux.Ideal);
        }
    }

    /// <summary>
    /// Aplica a influencia das variaveis AUXILIARES sobre a curva principal.
    ///
    /// v5.1.8 - CLAMP na FAIXA DE OPERACAO PRATICA [MvOpMin, MvOpMax] (antes era
    /// [OutMin, OutMax]=[0,100], que deixava a MV cair abaixo de MvOpMin) e
    /// RENORMALIZACAO para cobrir toda a faixa de operacao ao final.
    ///
    /// v5.1.7 - GAIN SCHEDULING no DESVIO (nao no valor absoluto). A correcao agora
    /// escala o DESVIO da MV em torno do bias, nao a MV inteira:
    ///   newMv = Clamp(MvBias + (baseMv - MvBias) * gainFactor, MvOpMin, MvOpMax),
    ///   gainFactor em [1-G, 1+G]  (G = Weight*0.10*FuzzyGain, resolvido por AuxGainLimit).
    ///
    /// Por que isto (e nao multiplicar a MV inteira): se a curva base e monotona (ex.:
    /// crescente para Direta) e a auxiliar tem fator decrescente com o PV (ex.: Reverso
    /// com valor crescendo), multiplicar a MV inteira por um fator que cai INVERTE a
    /// ponta alta - produz o padrao 1-2-1 (sobe e desce) em vez de 1-2-3 (crescente).
    /// Multiplicar o DESVIO preserva o sinal do desvio: para Direta, desvio negativo
    /// (PV abaixo do ideal -> MV abaixo do bias) fica mais negativo quando o fator >1
    /// (MV abaixa mais) e desvio positivo fica menos positivo (MV sobe menos), mas
    /// ambos conservam o sinal - logo a curva permanece monotona crescente.
    ///
    /// v5.1.8 - Por que o clamp em [MvOpMin, MvOpMax] e a renormalizacao: o gain
    /// scheduling no desvio atenua a amplitude (PV alto: desvio +27.55 * 0.40 = +11 ->
    /// 53.4, NAO chega a 70). Sem renormalizacao a curva fica comprimida no meio da
    /// faixa e os extremos nao sao alcancados - o usuario espera ver a valvula abrir ate
    /// MvOpMax (70%) quando o PV esta no limite. A renormalizacao final mapeia linearmente
    /// [min, max] da curva -> [MvOpMin, MvOpMax], preservando a forma (1-2-3 crescente)
    /// e cobrindo toda a faixa pratica de operacao. O clamp anterior [0,100] tambem
    /// permitia valores abaixo de MvOpMin (ex.: pt1=0 quando deveria ser 15).
    ///
    /// A acao Direta/Reversa ja e tratada dentro de ComputeAuxiliaryGainFactor (inverte o
    /// sinal de cada auxiliar quando Reversa). Em seguida aplica-se EnforceMonotonicity
    /// conservador para limar violacoes locais residuais sem achatar a curva.
    /// </summary>
    private static List<MpcPoint> ApplyAuxiliaryInfluence(List<MpcPoint> curve, FuzzyProject p, FuzzyVariable main, CalcResult r)
    {
        var auxiliares = p.Variables.Where(v => !v.IsMain).ToList();
        if (auxiliares.Count == 0) return curve;

        bool firstNonZeroLogged = false;
        double bias = p.Motor.MvBias;
        double mvOpMin = p.Motor.MvOpMin;
        double mvOpMax = p.Motor.MvOpMax;

        var result = new List<MpcPoint>(curve.Count);
        foreach (var pt in curve)
        {
            double gainFactor = ComputeAuxiliaryGainFactor(p, pt.Pv, out var detail);
            double baseMv = pt.Mv;

            if (Math.Abs(gainFactor - 1.0) <= 1e-6)
            {
                result.Add(pt);
                continue;
            }

            // Gain scheduling no desvio: preserva o sinal do desvio -> mantem monotonicidade.
            // v5.1.8: clamp na faixa de operacao pratica [MvOpMin, MvOpMax] (nao [OutMin, OutMax]).
            double deviation = baseMv - bias;
            double newMv = Math.Clamp(bias + deviation * gainFactor, mvOpMin, mvOpMax);

            if (Math.Abs(gainFactor - 1.0) > 0.005 && !firstNonZeroLogged)
            {
                r.Messages.Add($"[INFLUENCIA AUXILIAR] PV={pt.Pv:F2}: {detail} | bias={bias:F2} base={baseMv:F2} desvio={deviation:F2} * {gainFactor:F3} = {newMv:F2}");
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

        // v5.1.8: RENORMALIZACAO para cobrir toda a faixa de operacao [MvOpMin, MvOpMax].
        // O gain scheduling no desvio atenua a amplitude (fator 0.4 no PV alto reduz o
        // desvio positivo); sem isto a curva fica comprimida no meio e os extremos nao
        // sao alcancados. Mapeia [min,max] da curva -> [MvOpMin, MvOpMax], preservando
        // a forma (monotonicidade e proporcao entre pontos).
        var monotonized = EnforceMonotonicity(result, p.Motor.Action);
        return RenormalizeToOperatingRange(monotonized, mvOpMin, mvOpMax);
    }

    /// <summary>
    /// v5.1.8: Renormaliza a curva MV para cobrir toda a faixa de operacao pratica
    /// [mvOpMin, mvOpMax]. O gain scheduling no desvio atenua a amplitude (fator auxiliar
    /// &lt;1 reduz o desvio positivo); sem isto a curva fica comprimida no meio da faixa
    /// e os extremos (MvOpMin/MvOpMax) nao sao alcancados. Esta renormalizacao mapeia
    /// linearmente [min, max] da curva de entrada -> [mvOpMin, mvOpMax], preservando a
    /// forma (monotonicidade e proporcao relativa entre pontos). Se a curva de entrada
    /// e degenerada (min==max), retorna-a inalterada.
    /// </summary>
    private static List<MpcPoint> RenormalizeToOperatingRange(List<MpcPoint> curve, double mvOpMin, double mvOpMax)
    {
        if (curve.Count == 0) return curve;
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (var pt in curve)
        {
            if (pt.Mv < lo) lo = pt.Mv;
            if (pt.Mv > hi) hi = pt.Mv;
        }
        double span = hi - lo;
        if (span <= 1e-9) return curve;  // curva degenerada (constante): nao renormaliza

        double targetSpan = mvOpMax - mvOpMin;
        var result = new List<MpcPoint>(curve.Count);
        foreach (var pt in curve)
        {
            double norm = (pt.Mv - lo) / span;           // [0, 1]
            double newMv = mvOpMin + norm * targetSpan;  // [mvOpMin, mvOpMax]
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

    /// <summary>
    /// Forca a curva PV->MV a ser monotona conforme a acao do controlador:
    ///  - Direta:  PV crescente -> MV nao-decrescente (entrada baixa fecha, alta abre).
    ///  - Reversa: PV crescente -> MV nao-crescente (entrada baixa abre, alta fecha).
    ///
    /// v5.1.6: versao CONSERVADORA. O PAVA puro achata a curva num plat~o constante
    /// quando a base (ex.: MPC degenerado retornando bias) e quasi-constante e os
    /// fatores auxiliares sao simetricos em torno de 1.0 - destruindo a curva correta.
    /// Agora o algoritmo:
    ///  1. Detecta a TENDENCIA dominante da curva (slope da regressao linear simples).
    ///  2. Se a tendencia ja esta alinhada com a Action (Direta>=0 / Reversa<=0),
    ///     aplica PAVA puro SO nas violacoes LOCAIS (sem reinterpolar) - preserva a
    ///     forma, so remove "solucos" pontuais.
    ///  3. Se a tendencia esta CONTRARIA a Action esperada, NAO forca (preserva o que o
    ///     controller/MapToOperatingRange produziu - confiamos na logica de controle em
    ///     vez de impor isotonia cega). Loga um aviso em vez de achatar.
    /// Curvas perfeitamente monotonas nao sao alteradas.
    /// </summary>
    private static List<MpcPoint> EnforceMonotonicity(List<MpcPoint> curve, ControlAction action)
    {
        if (curve.Count <= 2) return curve;
        var mvs = curve.Select(c => c.Mv).ToArray();
        int n = mvs.Length;

        // Tendencia dominante: slope da regressao linear MV ~ PV.
        double meanX = (n - 1) / 2.0;
        double meanY = mvs.Average();
        double num = 0.0, den = 0.0;
        for (int i = 0; i < n; i++)
        {
            num += (i - meanX) * (mvs[i] - meanY);
            den += (i - meanX) * (i - meanX);
        }
        double slope = den > 1e-12 ? num / den : 0.0;
        bool expectCrescente = action == ControlAction.Direta;
        bool tendenciaAlinhada = expectCrescente ? slope >= -1e-9 : slope <= 1e-9;

        if (!tendenciaAlinhada)
        {
            // Tendencia contraria a Action: NAO forca isotonia (preserva o controller).
            // Apenas loga - evitar achatar uma curva de controle valida.
            return curve.ToList();
        }

        // Tendencia alinhada: aplica PAVA puro para remover violacoes LOCAIS.
        // Nao reinterpola (interpolar dentro de blocos grandes achata em plat~o).
        bool naoDecrescente = expectCrescente;
        double[] work = (double[])mvs.Clone();
        if (!naoDecrescente)
            for (int i = 0; i < n; i++) work[i] = -mvs[i];

        var blocks = new List<double[]>();  // [soma, count, valor]
        foreach (var x in work)
        {
            blocks.Add(new[] { x, 1.0, x });
            while (blocks.Count >= 2 && blocks[^2][2] > blocks[^1][2] + 1e-12)
            {
                var a = blocks[^2];
                var b = blocks[^1];
                a[0] += b[0]; a[1] += b[1];
                a[2] = a[0] / a[1];
                blocks.RemoveAt(blocks.Count - 1);
            }
        }

        var result = new double[n];
        int idx = 0;
        foreach (var blk in blocks)
        {
            int cint = (int)Math.Round(blk[1]);
            double val = blk[2];
            for (int k = 0; k < cint; k++) result[idx++] = val;
        }

        if (!naoDecrescente)
            for (int i = 0; i < n; i++) result[i] = -result[i];

        return curve.Select((p, i) => new MpcPoint
        {
            Index = p.Index,
            Pv = p.Pv,
            Mv = result[i],
            Zone = p.Zone
        }).ToList();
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

    /// <summary>
    /// v5: Resolve os limites de MV para o MpcSpec. Se MvClampEnabled=true, usa
    /// MvMin/MvMax como InputMin/InputMax (restricao DENTRO do QP). Caso contrario,
    /// usa OutMin/OutMax (limites fisicos, comportamento anterior).
    /// </summary>
    private static (double inputMin, double inputMax) ResolveMvBounds(MotorParams motor)
    {
        if (motor.MvClampEnabled)
            return (motor.MvMin, motor.MvMax);
        return (motor.OutMin, motor.OutMax);
    }

    /// <summary>
    /// v5.1: Constroi um FuzzyController REAL (Sugeno) com TUNING por Strategy.
    ///
    /// Configuracao:
    ///  - Variavel de entrada: "error" (erro = SP - PV), com 3 termos triangulares
    ///    Negativo/Zero/Positivo centrados em 0, largura = span da variavel principal.
    ///  - OutputFunction (Sugeno, linear): y = a*erro + b, onde (a, b) sao calibrados
    ///    por Strategy conforme como cada uma consome a saida fuzzy:
    ///      Supervisory       -> y em faixa PV,  b=sp,        a=FuzzyGain*0.5
    ///      Adaptive/GainSch  -> y em [0,100],   b=50,        a=50*FuzzyGain/span
    ///      Hybridized        -> y em faixa MV,  b=MvBias,    a=FuzzyGain*(MvOpMax-MvOpMin)/2/span
    ///      FeedForward       -> y = offset MV,  b=0,         a=FuzzyGain*(OutMax-OutMin)/2/span
    ///      Selector          -> y em faixa MV,  b=MvBias,    a=FuzzyGain*(OutMax-OutMin)/2/span
    ///  - 3 regras: antecedent e consequent ambos referenciam errorVar (necessario
    ///    para que SugenoInferenceEngine.EvaluateCrispInput encontre inputs["error"]).
    ///
    /// Como o engine Sugeno usa UMA OutputFunction global, a saida e ponderada pela
    /// ativacao das regras (weighted-average). Isto modula a contribuicao: quando o
    /// erro esta no centro de um triangulo, aquela regra domina; nas bordas, duas
    /// regras se misturam. O resultado e uma transicao suave (interpolacao fuzzy).
    /// </summary>
    // ================================================================
    //  FABRICA DA CAMADA FUZZY (v5.2: FuzzyType/MfShape/NTerms/Defuzzifier)
    // ================================================================
    /// <summary>
    /// v5.2: Constroi a camada fuzzy respeitando os 4 campos novos do MotorParams
    /// (FuzzyType, MfShape, NTerms, Defuzzifier) e os guard-rails da decisao 6.3.
    ///
    /// Tiling (D3): dominio do erro = [-span, +span] (span = Max-Min da principal).
    /// Centros RECOLHIDOS d=(2*span)/(NTerms+1) das bordas (c_i = eMin + (i+1)*d),
    /// largura base d - reproduz EXATAMENTE as 3 MFs triangulares atuais quando
    /// NTerms=3 (regressao R1: curva identica).
    ///
    /// Sugeno: caminho v5.1 inalterado - UMA OutputFunction linear y=a*erro+b
    /// compartilhada (D2: o SugenoInferenceEngine avalia f(x) do erro crisp; com
    /// funcao compartilhada, o valor e f(x) para QUALQUER NTerms - o mapa Sugeno
    /// permanece afim; saturacao de fato so via Mamdani ou Sugeno por-regra futuro).
    ///
    /// Mamdani: universo de saida DERIVADO do proprio tuning (pacote 3.2):
    ///   anchor u_i = a*errNorm*c_i + b  (OutputFunction avaliada nos centros);
    ///   consequente_i = triangular centrada em u_i, meia-largura = maior espacamento
    ///   entre anchors vizinhos (fallback se degenerado). Regras i->i.
    ///   Defuzzificador escolhido com guard-rail (ResolveDefuzzifier).
    /// </summary>
    private static FuzzyController BuildFuzzyController(
        FuzzyVariable main, string name, CombinationStrategy strategy, MotorParams motor, double sp,
        bool isCombinationMotor, CalcResult r)
    {
        var span = main.Max - main.Min;
        if (span <= 1e-9) span = 1.0;

        int nTerms = Math.Clamp(motor.NTerms, 3, 9);
        if (nTerms != motor.NTerms)
            r.Messages.Add($"[AVISO] NTerms={motor.NTerms} fora da faixa 3-9; usando {nTerms} (decisao 6.2).");

        double eMin = -span, eMax = span;
        double d = (eMax - eMin) / (nTerms + 1);
        var centers = new double[nTerms];
        for (int i = 0; i < nTerms; i++) centers[i] = eMin + (i + 1) * d;

        var termNames = nTerms == 3
            ? new[] { "Negativo", "Zero", "Positivo" }
            : Enumerable.Range(1, nTerms).Select(k => "M" + k).ToArray();

        // Variavel de entrada (e tambem "saida" para o consequent Sugeno): "error".
        // Usa o tipo do ENGINE (EngineFuzzyVariable), nao o modelo do tester.
        var errorVar = new EngineFuzzyVariable("error");
        for (int i = 0; i < nTerms; i++)
            errorVar.AddTerm(new FuzzyTerm(termNames[i],
                BuildMembershipFunction(motor.MfShape, termNames[i], centers[i], d, i, nTerms, eMin, eMax)));

        // Tuning: (a, b) por Strategy - IDENTICO ao v5.1 (ninguem muda aqui).
        // a = sensibilidade (quanto a fuzzy move a saida por unidade de erro).
        // b = valor neutro (saida quando erro=0).
        double a, b;
        double errNorm = 1.0 / span;  // normaliza erro para ~[-1,+1] quando PV varia na faixa
        switch (strategy)
        {
            case CombinationStrategy.Supervisory:
                a = motor.FuzzyGain * 0.5;       // erro normalizado -> deslocamento [0, 0.5*FuzzyGain]*span
                b = sp;
                break;

            case CombinationStrategy.Adaptive:
            case CombinationStrategy.GainScheduling:
                a = 50.0 * motor.FuzzyGain;      // scale = fuzzyOutput/50, neutro -> 50
                b = 50.0;
                break;

            case CombinationStrategy.Hybridized:
                var mvHalfOp = (motor.MvOpMax - motor.MvOpMin) / 2.0;
                a = motor.FuzzyGain * mvHalfOp;  // centro da banda de MV
                b = motor.MvBias;
                break;

            case CombinationStrategy.FeedForward:
                var mvHalfPhys = (motor.OutMax - motor.OutMin) / 2.0;
                a = motor.FuzzyGain * mvHalfPhys; // offset somado a MV do PID
                b = 0.0;
                break;

            case CombinationStrategy.Selector:
                var mvHalfPhys2 = (motor.OutMax - motor.OutMin) / 2.0;
                a = motor.FuzzyGain * mvHalfPhys2; // MV direta quando selecionada
                b = motor.MvBias;
                break;

            default:
                a = motor.FuzzyGain;
                b = 0.0;
                break;
        }

        var rules = new List<FuzzyRule>(nTerms);

        if (motor.FuzzyType == InferenceEngineType.Sugeno)
        {
            // Caminho v5.1 inalterado: UMA OutputFunction linear compartilhada.
            var outputFn = new SugenoOutputFunction(SugenoOutputType.Linear, a * errNorm, b);
            var sugeno = new SugenoInferenceEngine(outputFn);
            for (int i = 0; i < nTerms; i++)
            {
                var ant = new FuzzyClause(errorVar, errorVar.Terms.First(t => t.Name == termNames[i]));
                rules.Add(new(new[] { ant }, FuzzyOperator.And, ant));
            }
            return new FuzzyController(name, new List<EngineFuzzyVariable> { errorVar }, errorVar, rules, sugeno);
        }

        // ---- Mamdani: consequentes derivados do tuning Sugeno (pacote 3.2) ----
        var anchors = new double[nTerms];
        for (int i = 0; i < nTerms; i++) anchors[i] = a * errNorm * centers[i] + b;
        double maxGap = 0.0;
        for (int i = 1; i < nTerms; i++) maxGap = Math.Max(maxGap, Math.Abs(anchors[i] - anchors[i - 1]));
        double hw = maxGap > 1e-9 ? maxGap : Math.Max(1.0, Math.Abs(b) * 0.1 + 1.0);
        if (maxGap <= 1e-9)
            r.Messages.Add("[AVISO] Ancoras Mamdani degeneradas (ganho efetivo 0); meia-largura fallback nos consequentes.");

        var outputVar = new EngineFuzzyVariable("mv_out");
        var outTerms = new FuzzyTerm[nTerms];
        for (int i = 0; i < nTerms; i++)
        {
            outTerms[i] = new FuzzyTerm(termNames[i],
                new TriangularMembershipFunction(anchors[i] - hw, anchors[i], anchors[i] + hw));
            outputVar.AddTerm(outTerms[i]);
        }
        for (int i = 0; i < nTerms; i++)
        {
            rules.Add(new(
                new[] { new FuzzyClause(errorVar, errorVar.Terms.First(t => t.Name == termNames[i])) },
                FuzzyOperator.And,
                new FuzzyClause(outputVar, outTerms[i])));
        }

        var mamdani = new MamdaniInferenceEngine();
        var defuzz = ResolveDefuzzifier(motor, isCombinationMotor, r);
        return new FuzzyController(name, new List<EngineFuzzyVariable> { errorVar }, outputVar, rules, mamdani, defuzz);
    }

    /// <summary>
    /// v5.2: Uma MF do MfShape escolhido, posicionada no centro c com passo d.
    /// Triangular/Trapezoidal/Gaussian/Bell usam as classes do engine; Sigmoid (bump =
    /// par de sigmoides) e GaussianDerivative (DOG invertida) nao existem como classe
    /// no engine (D2) e sao amostradas em PiecewiseLinearMembershipFunction.
    /// </summary>
    private static IMembershipFunction BuildMembershipFunction(
        MfShape shape, string termName, double c, double d, int index, int n, double eMin, double eMax)
    {
        switch (shape)
        {
            case MfShape.Triangular:
                return new TriangularMembershipFunction(c - d, c, c + d);
            case MfShape.Trapezoidal:
                // v5.2.1: o construtor do engine exige a < b <= c < d (lanca ArgumentException
                // caso contrario). As bordas usavam (eMin, eMin, ...) e (..., eMax, eMax), que
                // violam a < b / c < d e quebrariam em RUNTIME ao escolher Trapezoidal.
                // A rampa externa agora acontece fora do dominio [-span, +span]: dentro do
                // dominio o platoo chega na borda com mu=1, exatamente como era a intencao.
                return index == 0
                    ? new TrapezoidalMembershipFunction(eMin - d, eMin, c + 0.3 * d, c + d)
                    : index == n - 1
                        ? new TrapezoidalMembershipFunction(c - d, c - 0.3 * d, eMax, eMax + d)
                        : new TrapezoidalMembershipFunction(c - d, c - 0.3 * d, c + 0.3 * d, c + d);
            case MfShape.Gaussian:
                return new GaussianMembershipFunction(termName, c, d / 2.0);
            case MfShape.Bell:
                return new GeneralizedBellMembershipFunction(termName, d / 2.0, 2.0, c);
            case MfShape.Sigmoid:
            case MfShape.GaussianDerivative:
                return SampledBump(shape, termName, c, d, index, n, eMin, eMax);
            default:
                return new TriangularMembershipFunction(c - d, c, c + d);
        }
    }

    /// <summary>
    /// v5.2: Formas bump sem classe pronta no engine, amostradas em PWL (41 pontos).
    /// Sigmoid (par): SigPair(c,k,h) = s(k,x-(c-esq)) * s(k,(c+dir)-x), s(k,u)=1/(1+e^-ku);
    ///   na 1a/ultima MF o lado externo abre (platoo ate a borda do span). k=6/d, h=0.9d.
    /// GaussianDerivative (DOG invertida/normalizada): clamp01((1-(u/s)^2)*e^(-(u/s)^2/2)),
    ///   u=x-c, s=d/1.8. Ambas tem comportamento de bump/assinatura, nao de particao.
    /// </summary>
    private static PiecewiseLinearMembershipFunction SampledBump(
        MfShape shape, string termName, double c, double d, int index, int n, double eMin, double eMax)
    {
        const int pts = 40;
        double k = 6.0 / d, h = 0.9 * d, sigma = d / 1.8;
        double Sig(double u) => 1.0 / (1.0 + Math.Exp(-k * u));
        var points = new List<MembershipPoint>(pts + 1);
        for (int j = 0; j <= pts; j++)
        {
            double x = eMin + (eMax - eMin) * j / pts;
            double y;
            if (shape == MfShape.Sigmoid)
            {
                double leftC = index == 0 ? eMin - 2.0 * d : c - h;    // borda abre o lado externo
                double rightC = index == n - 1 ? eMax + 2.0 * d : c + h;
                y = Sig(x - leftC) * Sig(rightC - x);
            }
            else
            {
                double u = (x - c) / sigma;
                y = (1.0 - u * u) * Math.Exp(-u * u / 2.0);
            }
            points.Add(new MembershipPoint(x, Math.Clamp(y, 0.0, 1.0)));
        }
        return new PiecewiseLinearMembershipFunction(termName, points);
    }

    /// <summary>
    /// v5.2: Guard-rail do defuzzificador (decisao 6.3 + D2).
    /// Motor de combinacao (FuzzyMpc/PidFuzzy): MOM -> Centroid com [AVISO].
    /// Bisector/SOM/LOM: sem implementacao no engine (so existem Centroid e MOM) ->
    /// Centroid com [AVISO]. MOM e de fato executado apenas no Fuzzy Puro.
    /// </summary>
    private static IDefuzzifier ResolveDefuzzifier(MotorParams motor, bool isCombinationMotor, CalcResult r)
    {
        var chosen = motor.Defuzzifier;
        switch (chosen)
        {
            case DefuzzificationMethod.Centroid:
                return new CentroidDefuzzifier();
            case DefuzzificationMethod.MeanOfMaximum:
                if (!isCombinationMotor) return new MeanOfMaximumDefuzzifier();
                r.Messages.Add("[AVISO] MeanOfMaximum indisponivel em motor de combinacao; coerido para Centroid (decisao 6.3).");
                return new CentroidDefuzzifier();
            default:
                r.Messages.Add($"[AVISO] Defuzzificador {chosen} sem implementacao no engine (D2: so Centroid e MeanOfMaximum); usando Centroid.");
                return new CentroidDefuzzifier();
        }
    }

    /// <summary>
    /// v5.2: Validador de curva PV-&gt;MV pos-sweep (pacote 3.4) - todo motor com fuzzy
    /// (FuzzyPuro, FuzzyMpc, PidFuzzy). Avisa; nao bloqueia - o engenheiro decide.
    /// Detecta saltos (&gt;5x a mediana dos deltas) e inversoes de sentido vs tendencia
    /// dominante. Limiar robusto a rampas densas; tol = resolucao numerica.
    /// </summary>
    private static void ValidateFuzzyCurve(List<MpcPoint> curve, CalcResult r)
    {
        if (curve.Count < 3) return;
        var mv = curve.Select(c => c.Mv).Where(v => !double.IsNaN(v)).ToList();
        if (mv.Count < 3) return;

        var dd = new List<double>(mv.Count);
        for (int i = 1; i < mv.Count; i++) dd.Add(mv[i] - mv[i - 1]);

        const double tol = 1e-6;
        var abs = dd.Select(v => Math.Abs(v)).Where(v => v > tol).OrderBy(v => v).ToList();
        double med = abs.Count > 0 ? abs[abs.Count / 2] : 0.0;
        double dom = Math.Sign(dd.Sum());

        int flips = 0, jumps = 0;
        for (int i = 0; i < dd.Count; i++)
        {
            double mag = Math.Abs(dd[i]);
            if (mag > 5 * med + tol)
            {
                jumps++;
                if (jumps <= 3)
                    r.Messages.Add($"[AVISO] Possivel descontinuidade na curva fuzzy: salto de {dd[i]:G3} entre os pontos {i + 1}-{i + 2} (5x mediana={5 * med:G3}).");
            }
            else if (Math.Sign(dd[i]) != 0 && Math.Sign(dd[i]) != dom) flips++;
        }
        if (flips > 0)
            r.Messages.Add($"[AVISO] Curva fuzzy nao monotona em {flips} trecho(s) - conferir sentido da acao (Reversa) e o defuzzificador (MOM pode saltar).");
    }

    /// <summary>
    /// v5.1: Descreve o tuning aplicado (para log/mensagem).
    /// Importante: o coeficiente efetivo na OutputFunction e (a * errNorm) onde
    /// errNorm = 1/span. Logo, para erro=+span (PV no minimo), a saida e:
    ///   y = (a/span)*span + b = a + b.
    /// As descricoes abaixo mostram o valor de saida em dois pontos de prova.
    /// </summary>
    private static string DescribeFuzzyTuning(CombinationStrategy strategy, MotorParams motor, FuzzyVariable main, double sp)
    {
        var span = main.Max - main.Min;
        if (span <= 1e-9) span = 1.0;
        return strategy switch
        {
            CombinationStrategy.Supervisory =>
                $"saida=fuzzySP (faixa PV), b=SP={sp:F2}, coef=(FuzzyGain*0.5)/span | erro=0->SP={sp:F2}, erro=+span(a 100%) ->SP+{(motor.FuzzyGain*0.5):F2}={(sp+motor.FuzzyGain*0.5):F2}",
            CombinationStrategy.Adaptive =>
                $"saida=scale*50 (faixa [0,100]), b=50, coef=50*FuzzyGain/span | erro=0->scale=1.0, erro=+span->scale={(50.0+50.0*motor.FuzzyGain)/50.0:F2}",
            CombinationStrategy.GainScheduling =>
                $"saida=scale*50 (faixa [0,100]), b=50, coef=50*FuzzyGain/span | erro=0->scale=1.0 (Kp nominal), erro=+span->scale={(50.0+50.0*motor.FuzzyGain)/50.0:F2} (Kp*{(50.0+50.0*motor.FuzzyGain)/50.0:F2})",
            CombinationStrategy.Hybridized =>
                $"saida=centro banda MV, b=MvBias={motor.MvBias:F1}, coef=FuzzyGain*(MvOpMax-MvOpMin)/2/span | erro=0->MvBias={motor.MvBias:F1}, erro=+span->MvBias+{motor.FuzzyGain*(motor.MvOpMax-motor.MvOpMin)*0.5:F2}={(motor.MvBias+motor.FuzzyGain*(motor.MvOpMax-motor.MvOpMin)*0.5):F2}",
            CombinationStrategy.FeedForward =>
                $"saida=offset MV, b=0, coef=FuzzyGain*(OutMax-OutMin)/2/span | erro=0->offset=0, erro=+span->offset=+{(motor.FuzzyGain*(motor.OutMax-motor.OutMin)*0.5):F2}",
            CombinationStrategy.Selector =>
                $"saida=MV direta, b=MvBias={motor.MvBias:F1}, coef=FuzzyGain*(OutMax-OutMin)/2/span | erro=0->MvBias={motor.MvBias:F1}, erro=+span->MvBias+{(motor.FuzzyGain*(motor.OutMax-motor.OutMin)*0.5):F2}={(motor.MvBias+motor.FuzzyGain*(motor.OutMax-motor.OutMin)*0.5):F2}",
            _ => "tuning default (saida normalizada)"
        };
    }

    /// <summary>Varre PV de PvMin a PvMax executando o controller em cada ponto.</summary>
    /// <param name="resetBias">Bias para Reset() do MpcController antes de cada ponto (sweep independente).</param>
    /// <param name="resetTarget">MpcController para Reset (se controller for FuzzyMpcController, passar controller.MpcLayer).</param>
    private static List<MpcPoint> SweepPv(IController controller, FuzzyProject p, FuzzyVariable main, double sp, string mvName, CalcResult r, double resetBias = 0.0, MpcController? resetTarget = null)
    {
        var pvArr = BuildSweepRange(main, p.Motor.CurveN, p.Motor.ExtendCurve);
        var points = new List<MpcPoint>(pvArr.Length);

        int failCount = 0;
        string firstFailMsg = "";

        for (int i = 0; i < pvArr.Length; i++)
        {
            // v5: Reset do MpcController antes de cada ponto - sweep independente.
            // Isto evita que _uPrev persiste entre pontos (causando saturacao artificial).
            if (resetTarget is not null)
                resetTarget.Reset(resetBias);
            else if (controller is MpcController mc)
                mc.Reset(resetBias);

            var input = new ControllerInput(new[]
            {
                new ControllerVariable(main.Name + "_SP", sp, DateTime.UtcNow, "GOOD"),
                new ControllerVariable(main.Name + "_PV", pvArr[i], DateTime.UtcNow, "GOOD")
            });
            var res = controller.Execute(input);

            double mv = 0.0;
            bool found = res.OutputVariables.TryGet(mvName, out var v) && v is not null;
            if (found)
                mv = v.Value;

            // v5.1.5: diagnostico de falha do controller. ControllerBase.Execute engole
            // excecoes de ExecuteCore e retorna OutputVariables vazio + status ExecutionFailure.
            // Sem isto, a MV fica 0.0 silenciosamente em todos os pontos quando UseMotorMv=true.
            if (res.Status == ControllerStatus.ExecutionFailure || res.Status == ControllerStatus.InvalidInput || !found)
            {
                failCount++;
                if (firstFailMsg.Length == 0)
                {
                    var msg = res.Messages.Count > 0 ? res.Messages[0].Message : "variavel MV nao publicada";
                    firstFailMsg = $"PV={pvArr[i]:F3} status={res.Status}: {msg}";
                }
                // Loga mensagens do controller em TODOS os pontos falhados (nao so i==0).
                if (i == 0 || failCount <= 3)
                    foreach (var m in res.Messages)
                        r.Messages.Add($"[SweepPv pt{i + 1}] [{m.Severity}] {m.Code}: {m.Message}");
            }
            else if (i == 0)
            {
                // Ponto OK: loga mensagens de diagnostico do primeiro ponto (comportamento anterior).
                foreach (var m in res.Messages)
                    r.Messages.Add($"[{m.Severity}] {m.Code}: {m.Message}");
            }

            points.Add(new MpcPoint
            {
                Index = i + 1,
                Pv = pvArr[i],
                Mv = mv,
                Zone = ZoneOf(pvArr[i], main, p.Motor)
            });
        }

        // v5.1.5: se o controller falhou em todos (ou quase todos) os pontos, marca o status
        // e orienta o usuario. Isto substitui o "silencio" anterior que deixava a MV em 0 sem explicacao.
        if (failCount > 0)
        {
            double failRatio = (double)failCount / pvArr.Length;
            r.Messages.Add($"[SweepPv] {failCount}/{pvArr.Length} pontos falharam ({failRatio:P0}). Primeira falha: {firstFailMsg}");
            if (failRatio > 0.5)
            {
                r.Messages.Add("[SweepPv] AVISO: controller falhou na maioria dos pontos. A MV ficara 0.0 quando UseMotorMv=true. " +
                               "Causas comuns: (1) excecao no ExecuteCore (matriz singular, NaN no modelo) - verifique ProcessGain/ProcessTau; " +
                               "(2) SP fora da faixa de varredura fazendo o MPC saturar em um limite. " +
                               "Alternativa: UseMotorMv=false usa MapToOperatingRange (reta geometrica) e ignora o controller.");
            }
        }

        return points;
    }

    /// <summary>Aplica a acao direta/reversa: Reversa inverte a MV em torno do ponto medio.</summary>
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
    /// Mapeia o PV diretamente para a faixa de OPERACAO REAL da valvula (legado).
    /// So aplicado quando UseMotorMv=false. Quando UseMotorMv=true (default v5), a MV
    /// do controller real e usada diretamente.
    ///
    /// v5.1.6: convencao de Action CORRIGIDA para alinhar com a semantica do usuario e
    /// com EnforceMonotonicity:
    ///  - Direta:  PV baixo -> MV baixa (fecha); PV alto -> MV alta (abre). Curva CRESCENTE.
    ///             mv(PV=Min)=MvOpMin, mv(PV=Max)=MvOpMax.
    ///  - Reversa: PV baixo -> MV alta (abre); PV alto -> MV baixa (fecha). Curva DECRESCENTE.
    ///             mv(PV=Min)=MvOpMax, mv(PV=Max)=MvOpMin.
    /// Antes (v5.1.5 e anteriores) a Direta gerava curva DECRESCENTE, contradizendo o
    /// EnforceMonotonicity e a expectativa do usuario ("entrada baixa=fecha, alta=abre").
    /// </summary>
    private static List<MpcPoint> MapToOperatingRange(List<MpcPoint> curve, FuzzyVariable main, MotorParams motor)
    {
        if (curve.Count == 0) return curve;

        double ideal = main.Ideal;
        double span = main.Max - main.Min;
        if (span <= 1e-9) span = 1.0;
        double halfSpan = span / 2.0;

        bool direta = motor.Action == ControlAction.Direta;
        // v5.1.6: Direta = crescente (PV baixo->MvOpMin, PV alto->MvOpMax).
        //         Reversa = decrescente (PV baixo->MvOpMax, PV alto->MvOpMin).
        double mvAtPvLow  = direta ? motor.MvOpMin : motor.MvOpMax;
        double mvAtPvHigh = direta ? motor.MvOpMax : motor.MvOpMin;

        double physMin = motor.OutMin;
        double physMax = motor.OutMax;

        var result = new List<MpcPoint>(curve.Count);
        foreach (var p in curve)
        {
            double pvDev = p.Pv - ideal;
            double t = pvDev / halfSpan;                  // [-1, +1] em torno do ideal
            // Interpola linearmente de mvAtPvLow (t=-1) a mvAtPvHigh (t=+1).
            double mv = mvAtPvLow + (mvAtPvHigh - mvAtPvLow) * (t + 1.0) / 2.0;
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
        double margin = 0.1 * (main.Max - main.Min);
        return Linspace(main.Min - margin, main.Max + margin, nn);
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

    /// <summary>
    /// v5: Zonas respeitam Behavior da variavel. Tolerancia da zona IDEAL agora usa
    /// IdealTolPct (configuravel) em vez dos 5% hardcoded.
    /// </summary>
    private static string ZoneOf(double value, FuzzyVariable main, MotorParams motor)
    {
        bool badBelow = main.Behavior is VariableBehavior.Ambos or VariableBehavior.SoAbaixo;
        bool badAbove = main.Behavior is VariableBehavior.Ambos or VariableBehavior.SoAcima;

        if (value < main.Min && badBelow) return "ABAIXO_MIN";
        if (value > main.Max && badAbove) return "ACIMA_MAX";
        var ideal = main.Ideal;
        var span = main.Max - main.Min;
        var tol = (motor.IdealTolPct / 100.0) * span;  // v5: IdealTolPct configuravel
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
        => ExportLinearizersCsv(result, folder, baseName: "");

    /// <summary>
    /// Exporta linearizadores em CSVs na subpasta informada.
    /// v5.1.5: se baseName for informado, cada arquivo e nomeado como <baseName>_<sufixo_variavel>.csv
    /// (ex.: curva_motor_XX_Aux_TIT6533B.csv), evitando sobrescrever exports de projetos diferentes.
    /// Se baseName for vazio, mantem o comportamento antigo (<lin.Name>.csv).
    /// </summary>
    public static void ExportLinearizersCsv(CalcResult result, string folder, string baseName)
    {
        Directory.CreateDirectory(folder);
        var ci = new CultureInfo("pt-BR");
        string safeBase = string.Concat((baseName ?? "").Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        foreach (var lin in result.Linearizers)
        {
            var safeName = string.Concat(lin.Name.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
            string fileName = string.IsNullOrEmpty(safeBase)
                ? safeName + ".csv"
                : $"{safeBase}_{safeName}.csv";
            var path = Path.Combine(folder, fileName);
            using var w = new StreamWriter(path);
            w.WriteLine($"# {lin.Name} [{lin.TypeLabel}] - {lin.Notes}");
            w.WriteLine("Pt;Entrada;Saida");
            for (int i = 0; i < lin.InputPts.Length; i++)
                w.WriteLine($"{i + 1};{lin.InputPts[i].ToString("F4", ci)};{lin.OutputPts[i].ToString("F4", ci)}");
        }
    }
}
