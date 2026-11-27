using ALE.ACS.Engine.Abstractions;
using ALE.ACS.Engine.Core;
using ALE.ACS.Engine.Cascade;

namespace ALE.ACS.Engine.Combination;

/// <summary>
/// Controlador PID+Fuzzy. Delega ao PidController interno e aplica
/// o ajuste fuzzy conforme a estrategia:
///   - GainScheduling: fuzzy ajusta Kp/Ti/Td do PID em runtime
///   - Supervisory:    fuzzy escala a saida do PID
///   - FeedForward:    fuzzy soma termo de feedforward a saida do PID
///   - Selector:       fuzzy escolhe entre PID e bang-bang
/// </summary>
public sealed class PidFuzzyController : ControllerBase
{
    private readonly PidFuzzySpec _spec;
    private readonly PidController _pid;
    private readonly FuzzyGainScheduler _fuzzy;

    public PidFuzzyController(PidFuzzySpec spec)
    {
        _spec = spec ?? throw new ArgumentNullException(nameof(spec));
        _pid = new PidController(spec.InnerPid);
        _fuzzy = new FuzzyGainScheduler(spec.FuzzyTerms, spec.FuzzyRules);
    }

    public PidFuzzySpec Spec => _spec;
    public PidController InnerPid => _pid;

    protected override ControllerResult ExecuteCore(ControllerExecutionContext context)
    {
        var sp = context.Input.TryGet(_spec.Setpoint.Name, out var spVal) ? spVal : 0.0;
        var pv = context.Input.TryGet(_spec.Controlled.Name, out var pvVal) ? pvVal : 0.0;
        var error = sp - pv;

        var fuzzyRaw = _fuzzy.Evaluate(error);
        var adjustment = fuzzyRaw * _spec.FuzzyGain;

        double mv;
        string desc;

        switch (_spec.Strategy)
        {
            case CombinationStrategy.GainScheduling:
            case CombinationStrategy.Adaptive:
            {
                var factor = 1.0 + adjustment;
                _pid.Block.Kp = _spec.InnerPid.Kp * factor;
                if (_spec.InnerPid.Ti > 1e-9)
                    _pid.Block.Ti = _spec.InnerPid.Ti / Math.Max(0.1, factor);
                var r = _pid.Execute(context.Input);
                mv = TryGetOutput(r, out var v) ? v : 0.0;
                desc = $"gain-sched: Kp_eff={_pid.Block.Kp:F3} Ti_eff={_pid.Block.Ti:F3}";
                break;
            }

            case CombinationStrategy.Supervisory:
            {
                var r = _pid.Execute(context.Input);
                mv = TryGetOutput(r, out var v) ? v : 0.0;
                mv *= (1.0 + adjustment);
                desc = $"superv: MV_pid={mv / (1.0 + adjustment):F3}*(1+{adjustment:F3})";
                break;
            }

            case CombinationStrategy.FeedForward:
            {
                var r = _pid.Execute(context.Input);
                var mvPid = TryGetOutput(r, out var v) ? v : 0.0;
                var ffTerm = adjustment * (_spec.InnerPid.OutMax - _spec.InnerPid.OutMin) * 0.01;
                mv = mvPid + ffTerm;
                desc = $"feedfwd: MV_pid={mvPid:F3}+ff={ffTerm:F3}";
                break;
            }

            case CombinationStrategy.Selector:
            {
                if (adjustment > 0.5)
                {
                    mv = _spec.InnerPid.OutMax;
                    desc = $"select: MAX (adj={adjustment:F3})";
                }
                else if (adjustment < -0.5)
                {
                    mv = _spec.InnerPid.OutMin;
                    desc = $"select: MIN (adj={adjustment:F3})";
                }
                else
                {
                    var r = _pid.Execute(context.Input);
                    mv = TryGetOutput(r, out var v) ? v : 0.0;
                    desc = $"select: PID (adj={adjustment:F3})";
                }
                break;
            }

            default:
            {
                var r = _pid.Execute(context.Input);
                mv = TryGetOutput(r, out var v) ? v : 0.0;
                desc = "default: PID";
                break;
            }
        }

        mv = Math.Max(_spec.InnerPid.OutMin, Math.Min(_spec.InnerPid.OutMax, mv));

        var outputs = new ControllerVariableCollection();
        outputs.Set(_spec.Manipulated.Name, mv);

        return new ControllerResult(
            outputs,
            ControllerStatus.Success,
            [new ControllerMessage(ControllerMessageSeverity.Info, "PID_FUZZY",
                $"{_spec.Name}: SP={sp:F3} PV={pv:F3} err={error:F3} fuzzy={fuzzyRaw:F4} MV={mv:F3} | {desc}",
                DateTime.UtcNow)],
            TimeSpan.Zero, true);
    }

    private bool TryGetOutput(ControllerResult r, out double value)
    {
        if (r.OutputVariables.TryGet(_spec.Manipulated.Name, out var var) && var is not null)
        {
            value = var.Value;
            return true;
        }
        value = 0.0;
        return false;
    }
}
