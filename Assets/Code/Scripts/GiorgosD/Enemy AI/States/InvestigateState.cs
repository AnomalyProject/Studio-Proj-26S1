using UnityEngine;

public class InvestigateState : BaseState
{
    private Vector3 lastKnownPos;

    public InvestigateState(EnemyBrain brain, EnemyPawn body, EnemySounds sound) : base(brain, body, sound)
    {

    }

    public override void Enter()
    {
        base.Enter();

        // Why: AI-M7. TargetPos can be a destroyed transform (a player who left); reading its
        // position threw here, after IsRun was already set. Idle, like Alert and Chase without a target.
        if (brain.TargetPos == null)
        {
            brain.ChangeState(EnemyBrain.StateID.Idle);
            return;
        }

        body.SetMoveSpeed(true);
        body.anim.SetBool(EnemyAnim.IsRun, true);

        lastKnownPos = brain.TargetPos.position;
        
        body.MoveToTarget(lastKnownPos, true);

        body.OnPlayerSpotted.AddListener(PlayerFound);
    }

    public override void Update()
    {
        if (body.agent.pathPending) return;

        // Why: chase only a player the pawn sees right now (visible, reachable, no chalk).
        // The old 3 m check also chased players heard through walls or hidden by chalk.
        // This still covers its purpose: a player it reaches and sees is chased, not left in Idle.
        PlayerBody seen = body.VisiblePlayer;
        if (seen != null)
        {
            brain.ChangeState(EnemyBrain.StateID.Chase, seen.transform);
            return;
        }

        if (body.agent.remainingDistance <= body.agent.stoppingDistance && body.agent.hasPath)
        {
            brain.ChangeState(EnemyBrain.StateID.Idle);
        }
        else if (!body.agent.hasPath)
        {
            brain.ChangeState(EnemyBrain.StateID.Idle);
        }
    }

    private void PlayerFound(PlayerBody player)
    {
        brain.ChangeState(EnemyBrain.StateID.Chase, player.transform);
    }

    public override void Exit()
    {
        body.anim.SetBool(EnemyAnim.IsRun, false);
        body.OnPlayerSpotted.RemoveListener(PlayerFound);
    }
}
