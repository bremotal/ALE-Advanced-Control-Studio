using ALE.ACS.Engine.Abstractions;
using ALE.ACS.Engine.Core;
using ALE.ACS.Engine.Fuzzy;
using ALE.ACS.Engine.Mpc;
using ALE.ACS.Engine.ProcessVariables;

namespace ALE.ACS.Engine.FuzzyMpc;

/// <summary>
/// Combination controller: Fuzzy + MPC.
/// Adaptive: Fuzzy scales MPC weights via UpdateWeights.
/// Supervisory: Fuzzy produces setpoint for MPC.
/// Hybridized: Fuzzy defines band; MPC output clipped to it.
/// Selector: Criterion selects between Fuzzy and MPC outputs.
/// </summary>
public sealed class FuzzyMpcController : ControllerBase
{
    private readonly FuzzyMpcSpec _spec;
    private readonly FuzzyController _fuzzy;
    private readonly MpcController _mpc;
    private readonly double _origOutputWeight;
    private readonly double _origInputWeight;
    private readonly double _origInputRateWeight;

    public FuzzyMpcController(FuzzyMpcSpec spec)
    {
        _spec = spec ?? throw new ArgumentNullException(nameof(spec));
        _fuzzy = spec.FuzzyLayer ?? throw new ArgumentNullException(nameof(spec.FuzzyLayer));
        _mpc = new MpcController(spec.MpcLayer);
        _origOutputWeight = spec.MpcLayer.OutputWeight;
        _origInputWeight = spec.MpcLayer.InputWeight;
        _origInputRateWeight = spec.MpcLayer.InputRateWeight;
    }

    public FuzzyMpcSpec Spec => _spec;
    public FuzzyController FuzzyLayer => _fuzzy;
    public MpcController MpcLayer => _mpc;

    protected override ControllerResult ExecuteCore(ControllerExecutionContext context)
    {
        var sp = context.Input.TryGet(_spec.Setpoint.Name, out var spVal) ? spVal : 0.0;
        var pv = context.Input.TryGet(_spec.Controlled.Name, out var pvVal) ? pvVal : 0.0;
        var error = sp - pv;

        var fuzzyInputs = BuildFuzzyInputs(context, sp, pv, error);
        var fuzzyOutput = _fuzzy.Evaluate(fuzzyInputs);

        return _spec.Strategy switch
        {
            CombinationStrategy.Adaptive => ExecuteAdaptive(context, fuzzyOutput, sp, pv),
            CombinationStrategy.Supervisory => ExecuteSupervisory(context, fuzzyOutput, pv),
            CombinationStrategy.Hybridized => ExecuteHybridized(context, fuzzyOutput, sp, pv),
            CombinationStrategy.Selector => ExecuteSelector(context, fuzzyOutput, error, sp, pv),
            _ => throw new InvalidOperationException(
                $"Strategy {_spec.Strategy} not supported for Fuzzy+MPC.")
        };
    }

    private Dictionary<string, double> BuildFuzzyInputs(
        ControllerExecutionContext context, double sp, double pv, double error)
    {
        var inputs = new Dictionary<string, double>();
        foreach (var fuzzyVar in _fuzzy.Inputs)
        {
            if (context.Input.TryGet(fuzzyVar.Name, out var val))
            {
                inputs[fuzzyVar.Name] = val;
            }
            else
            {
                inputs[fuzzyVar.Name] = fuzzyVar.Name.ToUpperInvariant() switch
                {
                    "ERROR" or "E" => error,
                    "SP" or "SETPOINT" => sp,
                    "PV" or "PROCESSVARIABLE" or "MEASUREMENT" => pv,
                    "ABSERROR" => Math.Abs(error),
                    _ => 0.0
                };
            }
        }
        return inputs;
    }

    private ControllerResult ExecuteAdaptive(
        ControllerExecutionContext context, double fuzzyOutput, double sp, double pv)
    {
        var scale = fuzzyOutput / 50.0;
        scale = Math.Max(0.01, Math.Min(10.0, scale));

        _mpc.UpdateWeights(
            _origOutputWeight * scale,
            _origInputWeight * scale,
            _origInputRateWeight * scale);

        var mpcResult = _mpc.Execute(context.Input);
        var mv = ReadOutput(mpcResult, _spec.Manipulated.Name);

        var outputs = new ControllerVariableCollection();
        outputs.Set(_spec.Manipulated.Name, mv);
        outputs.Set(_spec.Name + "_FuzzyScale", scale);

        return new ControllerResult(
            outputs,
            mpcResult.Status,
            [new ControllerMessage(ControllerMessageSeverity.Info, "FUZZY_MPC_ADAPTIVE",
                $"Fuzzy={fuzzyOutput:F3} scale={scale:F3} SP={sp:F3} PV={pv:F3} MV={mv:F3}",
                DateTime.UtcNow)],
            TimeSpan.Zero, true);
    }

    private ControllerResult ExecuteSupervisory(
        ControllerExecutionContext context, double fuzzyOutput, double pv)
    {
        var modifiedInput = ReplaceVariable(context.Input, _spec.Setpoint.Name, fuzzyOutput);
        var mpcResult = _mpc.Execute(modifiedInput);
        var mv = ReadOutput(mpcResult, _spec.Manipulated.Name);

        var outputs = new ControllerVariableCollection();
        outputs.Set(_spec.Manipulated.Name, mv);
        outputs.Set(_spec.Name + "_FuzzySP", fuzzyOutput);

        return new ControllerResult(
            outputs,
            mpcResult.Status,
            [new ControllerMessage(ControllerMessageSeverity.Info, "FUZZY_MPC_SUP",
                $"FuzzySP={fuzzyOutput:F3} PV={pv:F3} MV={mv:F3}",
                DateTime.UtcNow)],
            TimeSpan.Zero, true);
    }

    private ControllerResult ExecuteHybridized(
        ControllerExecutionContext context, double fuzzyOutput, double sp, double pv)
    {
        var mpcResult = _mpc.Execute(context.Input);
        var mpcMv = ReadOutput(mpcResult, _spec.Manipulated.Name);

        var halfRange = Math.Abs(fuzzyOutput) * 0.1 + 1.0;
        var clippedMv = Math.Max(fuzzyOutput - halfRange, Math.Min(fuzzyOutput + halfRange, mpcMv));

        var outputs = new ControllerVariableCollection();
        outputs.Set(_spec.Manipulated.Name, clippedMv);
        outputs.Set(_spec.Name + "_FuzzyCenter", fuzzyOutput);
        outputs.Set(_spec.Name + "_Band", halfRange);

        return new ControllerResult(
            outputs,
            mpcResult.Status,
            [new ControllerMessage(ControllerMessageSeverity.Info, "FUZZY_MPC_HYBRID",
                $"Center={fuzzyOutput:F3} band=[{fuzzyOutput - halfRange:F2},{fuzzyOutput + halfRange:F2}] MpcMV={mpcMv:F3} MV={clippedMv:F3}",
                DateTime.UtcNow)],
            TimeSpan.Zero, true);
    }

    private ControllerResult ExecuteSelector(
        ControllerExecutionContext context, double fuzzyOutput, double error, double sp, double pv)
    {
        var mpcResult = _mpc.Execute(context.Input);
        var mpcMv = ReadOutput(mpcResult, _spec.Manipulated.Name);

        double selectedMv;
        string branch;

        var criterion = _spec.SelectorCriterion ?? SelectorCriterion.Threshold;

        if (criterion == SelectorCriterion.Threshold)
        {
            var threshold = _spec.ThresholdValue ?? 0.0;
            if (Math.Abs(error) > threshold)
            {
                selectedMv = mpcMv;
                branch = $"MPC(|e|={Math.Abs(error):F3}>{threshold:F3})";
            }
            else
            {
                selectedMv = fuzzyOutput;
                branch = $"Fuzzy(|e|={Math.Abs(error):F3}<={threshold:F3})";
            }
        }
        else if (criterion == SelectorCriterion.FuzzyRule)
        {
            var conf = Math.Max(0.0, Math.Min(1.0, fuzzyOutput / 100.0));
            selectedMv = conf * mpcMv + (1.0 - conf) * fuzzyOutput;
            branch = $"Blend(conf={conf:F2})";
        }
        else
        {
            var useMpc = context.Input.TryGet("UseMpc", out var um) ? um > 0.5 : true;
            selectedMv = useMpc ? mpcMv : fuzzyOutput;
            branch = useMpc ? "MPC(manual)" : "Fuzzy(manual)";
        }

        var outputs = new ControllerVariableCollection();
        outputs.Set(_spec.Manipulated.Name, selectedMv);
        outputs.Set(_spec.Name + "_MpcMV", mpcMv);
        outputs.Set(_spec.Name + "_FuzzyMV", fuzzyOutput);

        return new ControllerResult(
            outputs,
            mpcResult.Status,
            [new ControllerMessage(ControllerMessageSeverity.Info, "FUZZY_MPC_SELECTOR",
                $"{branch} SP={sp:F3} PV={pv:F3} MV={selectedMv:F3}",
                DateTime.UtcNow)],
            TimeSpan.Zero, true);
    }

    private static double ReadOutput(ControllerResult result, string name)
    {
        if (result.OutputVariables.TryGet(name, out var cv) && cv is not null)
            return cv.Value;
        return 0.0;
    }

    private static ControllerInput ReplaceVariable(
        ControllerInput original, string name, double newValue)
    {
        var vars = original.Variables.AsReadOnlyList();
        var newVars = new List<ControllerVariable>();
        var found = false;
        foreach (var v in vars)
        {
            if (v.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                newVars.Add(new ControllerVariable(name, newValue, DateTime.UtcNow, string.Empty));
                found = true;
            }
            else
            {
                newVars.Add(v);
            }
        }
        if (!found)
            newVars.Add(new ControllerVariable(name, newValue, DateTime.UtcNow, string.Empty));
        return new ControllerInput(newVars);
    }
}