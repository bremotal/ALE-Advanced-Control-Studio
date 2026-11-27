using ALE.ACS.Engine.Abstractions;
using ALE.ACS.Engine.Cascade;
using ALE.ACS.Engine.Core;
using ALE.ACS.Engine.Fuzzy;
using ALE.ACS.Engine.ProcessVariables;

namespace ALE.ACS.Engine.PidFuzzy;

/// <summary>
/// Combination controller: PID + Fuzzy.
/// GainScheduling: Fuzzy scales PID gains via PidBlock.Kp/Ti/Td.
/// Supervisory: Fuzzy produces setpoint for PID.
/// FeedForward: Fuzzy compensation added to PID output.
/// Selector: Criterion selects between Fuzzy and PID outputs.
/// </summary>
public sealed class PidFuzzyController : ControllerBase
{
    private readonly PidFuzzySpec _spec;
    private readonly FuzzyController _fuzzy;
    private readonly PidController _pid;
    private readonly double _origKp;
    private readonly double _origTi;
    private readonly double _origTd;

    public PidFuzzyController(PidFuzzySpec spec)
    {
        _spec = spec ?? throw new ArgumentNullException(nameof(spec));
        _fuzzy = spec.FuzzyLayer ?? throw new ArgumentNullException(nameof(spec.FuzzyLayer));
        _pid = new PidController(spec.PidLayer);
        _origKp = spec.PidLayer.Kp;
        _origTi = spec.PidLayer.Ti;
        _origTd = spec.PidLayer.Td;
    }

    public PidFuzzySpec Spec => _spec;
    public FuzzyController FuzzyLayer => _fuzzy;
    public PidController PidLayer => _pid;

    protected override ControllerResult ExecuteCore(ControllerExecutionContext context)
    {
        var sp = context.Input.TryGet(_spec.Setpoint.Name, out var spVal) ? spVal : 0.0;
        var pv = context.Input.TryGet(_spec.Controlled.Name, out var pvVal) ? pvVal : 0.0;
        var error = sp - pv;

        var fuzzyInputs = BuildFuzzyInputs(context, sp, pv, error);
        var fuzzyOutput = _fuzzy.Evaluate(fuzzyInputs);

        return _spec.Strategy switch
        {
            CombinationStrategy.GainScheduling => ExecuteGainScheduling(context, fuzzyOutput, sp, pv),
            CombinationStrategy.Supervisory => ExecuteSupervisory(context, fuzzyOutput, pv),
            CombinationStrategy.FeedForward => ExecuteFeedForward(context, fuzzyOutput, sp, pv),
            CombinationStrategy.Selector => ExecuteSelector(context, fuzzyOutput, error, sp, pv),
            _ => throw new InvalidOperationException(
                $"Strategy {_spec.Strategy} not supported for PID+Fuzzy.")
        };
    }

    private Dictionary<string, double> BuildFuzzyInputs(
        ControllerExecutionContext context, double sp, double pv, double error)
    {
        var inputs = new Dictionary<string, double>();
        foreach (var fuzzyVar in _fuzzy.Inputs)
        {
            if (context.Input.TryGet(fuzzyVar.Name, out var val))
                inputs[fuzzyVar.Name] = val;
            else
                inputs[fuzzyVar.Name] = fuzzyVar.Name.ToUpperInvariant() switch
                {
                    "ERROR" or "E" => error,
                    "SP" or "SETPOINT" => sp,
                    "PV" or "PROCESSVARIABLE" or "MEASUREMENT" => pv,
                    "ABSERROR" => Math.Abs(error),
                    _ => 0.0
                };
        }
        return inputs;
    }

    private ControllerResult ExecuteGainScheduling(
        ControllerExecutionContext context, double fuzzyOutput, double sp, double pv)
    {
        var scale = fuzzyOutput / 50.0;
        scale = Math.Max(0.01, Math.Min(10.0, scale));

        _pid.Block.Kp = _origKp * scale;
        _pid.Block.Ti = Math.Max(0.001, _origTi * scale);
        _pid.Block.Td = _origTd * scale;

        var pidResult = _pid.Execute(context.Input);
        var mv = ReadOutput(pidResult, _spec.Manipulated.Name);

        var outputs = new ControllerVariableCollection();
        outputs.Set(_spec.Manipulated.Name, mv);
        outputs.Set(_spec.Name + "_FuzzyScale", scale);
        outputs.Set(_spec.Name + "_Kp", _pid.Block.Kp);

        return new ControllerResult(
            outputs,
            pidResult.Status,
            [new ControllerMessage(ControllerMessageSeverity.Info, "PID_FUZZY_GS",
                $"Fuzzy={fuzzyOutput:F3} scale={scale:F3} Kp={_pid.Block.Kp:F4} SP={sp:F3} PV={pv:F3} MV={mv:F3}",
                DateTime.UtcNow)],
            TimeSpan.Zero, true);
    }

    private ControllerResult ExecuteSupervisory(
        ControllerExecutionContext context, double fuzzyOutput, double pv)
    {
        var modifiedInput = ReplaceVariable(context.Input, _spec.Setpoint.Name, fuzzyOutput);
        var pidResult = _pid.Execute(modifiedInput);
        var mv = ReadOutput(pidResult, _spec.Manipulated.Name);

        var outputs = new ControllerVariableCollection();
        outputs.Set(_spec.Manipulated.Name, mv);
        outputs.Set(_spec.Name + "_FuzzySP", fuzzyOutput);

        return new ControllerResult(
            outputs,
            pidResult.Status,
            [new ControllerMessage(ControllerMessageSeverity.Info, "PID_FUZZY_SUP",
                $"FuzzySP={fuzzyOutput:F3} PV={pv:F3} MV={mv:F3}",
                DateTime.UtcNow)],
            TimeSpan.Zero, true);
    }

    private ControllerResult ExecuteFeedForward(
        ControllerExecutionContext context, double fuzzyOutput, double sp, double pv)
    {
        var pidResult = _pid.Execute(context.Input);
        var pidMv = ReadOutput(pidResult, _spec.Manipulated.Name);

        var mv = pidMv + fuzzyOutput;

        var outputs = new ControllerVariableCollection();
        outputs.Set(_spec.Manipulated.Name, mv);
        outputs.Set(_spec.Name + "_PidMV", pidMv);
        outputs.Set(_spec.Name + "_FF", fuzzyOutput);

        return new ControllerResult(
            outputs,
            pidResult.Status,
            [new ControllerMessage(ControllerMessageSeverity.Info, "PID_FUZZY_FF",
                $"PidMV={pidMv:F3} FF={fuzzyOutput:F3} MV={mv:F3} SP={sp:F3} PV={pv:F3}",
                DateTime.UtcNow)],
            TimeSpan.Zero, true);
    }

    private ControllerResult ExecuteSelector(
        ControllerExecutionContext context, double fuzzyOutput, double error, double sp, double pv)
    {
        var pidResult = _pid.Execute(context.Input);
        var pidMv = ReadOutput(pidResult, _spec.Manipulated.Name);

        double selectedMv;
        string branch;

        var criterion = _spec.SelectorCriterion ?? SelectorCriterion.Threshold;

        if (criterion == SelectorCriterion.Threshold)
        {
            var threshold = _spec.ThresholdValue ?? 0.0;
            if (Math.Abs(error) > threshold)
            {
                selectedMv = pidMv;
                branch = $"PID(|e|={Math.Abs(error):F3}>{threshold:F3})";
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
            selectedMv = conf * pidMv + (1.0 - conf) * fuzzyOutput;
            branch = $"Blend(conf={conf:F2})";
        }
        else
        {
            var usePid = context.Input.TryGet("UsePid", out var up) ? up > 0.5 : true;
            selectedMv = usePid ? pidMv : fuzzyOutput;
            branch = usePid ? "PID(manual)" : "Fuzzy(manual)";
        }

        var outputs = new ControllerVariableCollection();
        outputs.Set(_spec.Manipulated.Name, selectedMv);
        outputs.Set(_spec.Name + "_PidMV", pidMv);
        outputs.Set(_spec.Name + "_FuzzyMV", fuzzyOutput);

        return new ControllerResult(
            outputs,
            pidResult.Status,
            [new ControllerMessage(ControllerMessageSeverity.Info, "PID_FUZZY_SELECTOR",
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