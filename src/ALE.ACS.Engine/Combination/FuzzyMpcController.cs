using ALE.ACS.Engine.Abstractions;
using ALE.ACS.Engine.Core;
using ALE.ACS.Engine.Mpc;

namespace ALE.ACS.Engine.Combination;

/// <summary>
/// Controlador Fuzzy+MPC. Delega ao MpcController interno e aplica
/// o ajuste fuzzy conforme a estrategia:
///   - Adaptive:    fuzzy ajusta o erro visto pelo MPC (agressividade)
///   - Supervisory: fuzzy escala a saida do MPC
///   - Hybridized:  fuzzy ajusta o setpoint alimentado ao MPC
///   - Selector:    fuzzy escolhe entre MPC e bang-bang
/// </summary>
public sealed class FuzzyMpcController : ControllerBase
{
    private readonly FuzzyMpcSpec _spec;
    private readonly MpcController _mpc;
    private readonly FuzzyGainScheduler _fuzzy;

    public FuzzyMpcController(FuzzyMpcSpec spec)
    {
        _spec = spec ?? throw new ArgumentNullException(nameof(spec));
        _mpc = new MpcController(spec.InnerMpc);
        _fuzzy = new FuzzyGainScheduler(spec.FuzzyTerms, spec.FuzzyRules);
    }

    public FuzzyMpcSpec Spec => _spec;
    public MpcController InnerMpc => _mpc;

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
            case CombinationStrategy.Supervisory:
            {
                var r = _mpc.Execute(context.Input);
                mv = TryGetOutput(r, out var v) ? v : 0.0;
                mv *= (1.0 + adjustment);
                desc = $"superv: MV_mpc={mv / (1.0 + adjustment):F3}*(1+{adjustment:F3})";
                break;
            }

            case CombinationStrategy.Hybridized:
            {
                var spEff = sp + adjustment;
                var inp = ReplaceVariable(context.Input, _spec.Setpoint.Name, spEff);
                var r = _mpc.Execute(inp);
                mv = TryGetOutput(r, out var v) ? v : 0.0;
                desc = $"hybrid: SP_eff={spEff:F3} (SP={sp:F3}+{adjustment:F3})";
                break;
            }

            case CombinationStrategy.Adaptive:
            {
                var errEff = error * (1.0 + adjustment);
                var pvEff = sp - errEff;
                var inp = ReplaceVariable(context.Input, _spec.Controlled.Name, pvEff);
                var r = _mpc.Execute(inp);
                mv = TryGetOutput(r, out var v) ? v : 0.0;
                desc = $"adapt: err_eff={errEff:F3} (err={error:F3}*(1+{adjustment:F3}))";
                break;
            }

            case CombinationStrategy.Selector:
            {
                if (adjustment > 0.5)
                {
                    mv = _spec.InnerMpc.InputMax;
                    desc = $"select: BANG-HIGH (adj={adjustment:F3})";
                }
                else if (adjustment < -0.5)
                {
                    mv = _spec.InnerMpc.InputMin;
                    desc = $"select: BANG-LOW (adj={adjustment:F3})";
                }
                else
                {
                    var r = _mpc.Execute(context.Input);
                    mv = TryGetOutput(r, out var v) ? v : 0.0;
                    desc = $"select: MPC (adj={adjustment:F3})";
                }
                break;
            }

            default:
            {
                var r = _mpc.Execute(context.Input);
                mv = TryGetOutput(r, out var v) ? v : 0.0;
                desc = "default: MPC";
                break;
            }
        }

        mv = Math.Max(_spec.InnerMpc.InputMin, Math.Min(_spec.InnerMpc.InputMax, mv));

        var outputs = new ControllerVariableCollection();
        outputs.Set(_spec.Manipulated.Name, mv);

        return new ControllerResult(
            outputs,
            ControllerStatus.Success,
            [new ControllerMessage(ControllerMessageSeverity.Info, "FUZZY_MPC",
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

    /// <summary>Cria novo ControllerInput com uma variavel substituida.</summary>
    private static ControllerInput ReplaceVariable(ControllerInput original, string varName, double newValue)
    {
        var list = new List<ControllerVariable>();
        foreach (var v in original.Variables)
        {
            list.Add(string.Equals(v.Name, varName, StringComparison.OrdinalIgnoreCase)
                ? new ControllerVariable(v.Name, newValue, v.Timestamp, v.Quality)
                : v);
        }
        return new ControllerInput(list);
    }
}
