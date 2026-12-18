using UnityEngine;

public class AlertState : BaseState
{
    private Transform target;
    public AlertState(EnemyBrain brain, EnemyPawn body, EnemySounds sound) : base(brain, body, sound)
    {

    }

    public override void Enter()
    {
        base.Enter();

        target = brain.TargetPos;

        // Why: AI-M7. The target can already be gone here (a player who left or was despawned);
        // EnemyBrain keeps the last transform even after it is destroyed. Return before the growl
        // and the listener, so nothing stays attached after the switch to Idle.
        if (target == null)
        {
            brain.ChangeState(EnemyBrain.StateID.Idle);
            return;
        }
        
        sound.SelectGrowl(brain.CurrentStateID);
        
        body.OnPlayerSpotted.AddListener(PlayerFound);
    }

    public override void Update()
    {
        // Why: AI-M7. A target destroyed while the Stalker turns threw MissingReferenceException
        // here on every frame and left it stuck in Alert. Idle, as ChaseState does without a target.
        if (target == null)
        {
            brain.ChangeState(EnemyBrain.StateID.Idle);
            return;
        }

        body.RotateTowards(target.position);

        if (body.IsFacingTarget(target.position))
        {
            brain.ChangeState(EnemyBrain.StateID.Investigate, target);
        }
    }

    private void PlayerFound(PlayerBody player)
    {
        brain.ChangeState(EnemyBrain.StateID.Chase, player.transform);
    }

    public override void Exit()
    {
        body.OnPlayerSpotted.RemoveListener(PlayerFound);
    }
}
