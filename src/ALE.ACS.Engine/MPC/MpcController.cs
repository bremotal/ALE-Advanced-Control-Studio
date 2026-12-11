using ALE.ACS.Engine.Abstractions;
using ALE.ACS.Engine.Core;
using ALE.ACS.Engine.Optimization;

namespace ALE.ACS.Engine.Mpc;

/// <summary>
/// Controlador MPC que resolve o QP a cada scan. Existe para validação offline e debug.
/// Em produção no PLC, usa-se a matriz de ganho K pré-computada em <see cref="MpcDesign"/>
/// (não resolve QP no PLC — apenas multiplica K pela diferença x̂ - x_ref).
/// </summary>
public sealed class MpcController : ControllerBase
{
    private readonly MpcSpec _spec;
    private readonly QpSolver _qp = new();
    private readonly Matrix? _S;
    private Matrix? _H;
    private readonly double[]? _uPrev;
    private double _outputWeight;

    public MpcController(MpcSpec spec)
    {
        _spec = spec ?? throw new ArgumentNullException(nameof(spec));

        var design = (MpcDesign)spec.Design();
        if (!design.IsValid)
            throw new InvalidOperationException($"MPC spec inválida: {design.Summary}");

        _S = design.S;

        // Pré-monta H = 2 * (S' Q S + R + ΔR)
        var Hp = spec.PredictionHorizon;
        var Hu = spec.ControlHorizon;
        var StS = _S!.Transpose().Multiply(_S);
        _H = StS.Scale(2.0 * spec.OutputWeight);
        for (int i = 0; i < Hu; i++)
            _H[i, i] += 2.0 * (spec.InputWeight + spec.InputRateWeight);
        _uPrev = new double[Hu];
        _outputWeight = spec.OutputWeight;
    }

    /// <summary>
    /// Reinicia o histórico de MV (_uPrev) para o bias informado. Necessário quando o
    /// controlador é usado num sweep de PV (cada ponto é independente, não uma sequência
    /// temporal): sem isto, _uPrev persiste entre pontos e o MPC parte sempre do histórico
    /// do ponto anterior, distorcendo a curva. Inicializar com o MvBias (ex.: 40%) centra
    /// a MV no ponto de operação, evitando saturação artificial no limite inferior.
    /// Preserva a Hessian H e os pesos (não chama UpdateWeights).
    /// </summary>
    public void Reset(double bias = 0.0)
    {
        for (int i = 0; i < _uPrev!.Length; i++)
            _uPrev[i] = bias;
    }

    public MpcSpec Spec => _spec;
    public Matrix? GainMatrix => ((MpcDesign)_spec.Design()).K;

    protected override ControllerResult ExecuteCore(ControllerExecutionContext context)
    {
        var sp = context.Input.TryGet(_spec.Setpoint.Name, out var spVal) ? spVal : 0.0;
        var pv = context.Input.TryGet(_spec.Controlled.Name, out var pvVal) ? pvVal : 0.0;

        // Estado estimado (simplificado: assume que o modelo está sincronizado com a planta)
        // Em produção, usaria observador (Kalman/Luenberger).
        var ypred = new double[_spec.PredictionHorizon];
        for (int i = 0; i < _spec.PredictionHorizon; i++)
        {
            ypred[i] = pv;  // predição livre (sem dinâmica — simplificação para validação)
        }

        // Vetor de referência: SP constante durante todo o horizonte
        var refVec = Enumerable.Repeat(sp, _spec.PredictionHorizon).ToArray();

        // Erro de predição
        var err = new double[_spec.PredictionHorizon];
        for (int i = 0; i < _spec.PredictionHorizon; i++)
            err[i] = refVec[i] - ypred[i];

        // Gradiente: g = -2 S' Q err  (Q = q*I)
        var g = new double[_spec.ControlHorizon];
        for (int j = 0; j < _spec.ControlHorizon; j++)
        {
            double s = 0;
            for (int i = 0; i < _spec.PredictionHorizon; i++)
                s += _S![i, j] * err[i];
            g[j] = -2.0 * _outputWeight * s;
        }

        // Limites de Δu (Fase 4 v4 - correcao): os limites da TAXA de variacao (Δu) sao
        // APENAS InputRateMin/Max. A versao anterior misturava InputMin/Max - uPrev aqui,
        // o que e incorreto: com uPrev=0 e InputMin=15, forcaria lb[Δu]=15, impedindo Δu
        // negativo e saturando o MPC no limite inferior. Os limites absolutos InputMin/Max
        // da MV ja sao aplicados no clamp final (Math.Max(InputMin, Math.Min(InputMax, u))),
        // como restricao de u, nao de Δu. Isto permite que o MPC reduza a MV quando o PV
        // esta acima do SP (Δu negativo) e aumente quando abaixo (Δu positivo). UpdateWeights
        // e _uPrev readonly preservados intactos.
        var lb = new double[_spec.ControlHorizon];
        var ub = new double[_spec.ControlHorizon];
        for (int i = 0; i < _spec.ControlHorizon; i++)
        {
            lb[i] = _spec.InputRateMin;
            ub[i] = _spec.InputRateMax;
        }

        // Resolve QP
        var sol = _qp.Solve(_H!, g, lb, ub);
        var du = sol.X;

        // Aplica apenas o primeiro Δu (receding horizon)
        var u = _uPrev![0] + du[0];
        // Atualiza histórico (shift)
        for (int i = 0; i < _spec.ControlHorizon - 1; i++)
            _uPrev[i] = _uPrev[i + 1] + du[i + 1];
        _uPrev[^1] = u;

        // Satura
        u = Math.Max(_spec.InputMin, Math.Min(_spec.InputMax, u));

        var outputs = new ControllerVariableCollection();
        outputs.Set(_spec.Manipulated.Name, u);

        var severity = sol.Optimal ? ControllerMessageSeverity.Info : ControllerMessageSeverity.Warning;
        return new ControllerResult(
            outputs,
            sol.Optimal ? ControllerStatus.Success : ControllerStatus.Warning,
            [new ControllerMessage(severity, "MPC_STEP",
                $"SP={sp:F3} PV={pv:F3} MV={u:F3} Δu={du[0]:F4} obj={sol.Objective:F4} opt={sol.Optimal}",
                DateTime.UtcNow)],
            TimeSpan.Zero, true);
    }

    /// <summary>
    /// Updates QP weights at runtime and recomputes the Hessian.
    /// Preserves control history. Used by combination controllers.
    /// </summary>
    public void UpdateWeights(double outputWeight, double inputWeight, double inputRateWeight)
    {
        _outputWeight = outputWeight;
        var StS = _S!.Transpose().Multiply(_S);
        _H = StS.Scale(2.0 * outputWeight);
        var Hu = _spec.ControlHorizon;
        for (int i = 0; i < Hu; i++)
            _H![i, i] += 2.0 * (inputWeight + inputRateWeight);
    }
}
