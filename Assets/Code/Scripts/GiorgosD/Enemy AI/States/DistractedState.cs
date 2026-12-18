public class DistractedState : BaseState
{
    // Why: IsRun goes false once on arrival, not every frame.
    private bool hasArrived;

    public DistractedState(EnemyBrain brain, EnemyPawn body, EnemySounds sound) : base(brain, body, sound)
    {
    }

    public override void Enter()
    {
        base.Enter();

        // Why: the lure can already be gone (it destroys itself); same fallback as ChaseState.
        if (brain.TargetPos == null)
        {
            brain.ChangeState(EnemyBrain.StateID.Idle);
            return;
        }

        hasArrived = false;
        body.SetMoveSpeed(true);

        // Why: the parameter is IsRun; "isRun" did not exist, so the Stalker slid in idle pose.
        body.anim.SetBool(EnemyAnim.IsRun, true);

        body.MoveToTarget(brain.TargetPos.position, true);
    }

    public override void Update()
    {
        brain.ReduceTimer();

        // Why: remainingDistance is not valid while the path is still being calculated.
        if (body.agent.pathPending || body.agent.remainingDistance > body.agent.stoppingDistance) return;

        // Why: one write on arrival instead of a write (and a warning) every frame.
        if (!hasArrived)
        {
            hasArrived = true;
            body.anim.SetBool(EnemyAnim.IsRun, false);
        }

        if (brain.TargetPos == null)
        {
            brain.ChangeState(EnemyBrain.StateID.Patrol);
        }
    }

    // Why: leave the run pose even if the state ends before arrival (stun).
    public override void Exit()
    {
        body.anim.SetBool(EnemyAnim.IsRun, false);
    }
}
