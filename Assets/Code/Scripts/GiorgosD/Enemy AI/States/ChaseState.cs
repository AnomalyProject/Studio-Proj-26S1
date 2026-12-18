using UnityEngine;

public class ChaseState : BaseState
{
    private Transform target;
    // Why: the chased player's own PlayerBody; CachedPlayer may be null or another player.
    private PlayerBody targetPlayer;
    private float lostSightTimer;

    public ChaseState(EnemyBrain brain, EnemyPawn body, EnemySounds sound) : base(brain, body, sound)
    {
        
    }

    public override void Enter()
    {
        base.Enter();

        body.SetMoveSpeed(true);

        // Why: IsRun must be the first animator write here. PurrNet 1.19.1 sends one batch per
        // tick and, when a parameter is written twice with another action between, keeps the
        // first write and drops the later one. Written first, IsRun = true sits right after the
        // previous state's IsRun = false, the two merge, and clients get true. Before, clients
        // saw an Investigate -> Chase in idle pose.
        body.anim.SetBool(EnemyAnim.IsRun, true);

        if (body.anim != null) body.anim.ResetTrigger(EnemyAnim.Attack);

        // Why: resolve the target once per chase and start the lost-sight timer at zero.
        target = brain.TargetPos;
        targetPlayer = target != null ? target.GetComponent<PlayerBody>() : null;
        lostSightTimer = 0f;

        body.OnLostPlayer.AddListener(LostPlayer);
    }

    /// <summary>
    /// Updates the players pos can find a way to not use ifs on this one.
    /// </summary>
    public override void Update()
    {
        brain.ReduceTimer();
        
        target = brain.TargetPos;

        if (target == null)
        {
            brain.ChangeState(EnemyBrain.StateID.Idle);
            return;
        }

        // Why: chalk ends the chase even when CachedPlayer is null. Investigate then
        // walks to the spot where the player vanished.
        if (targetPlayer != null && targetPlayer.Invis.IsInvis)
        {
            brain.ChangeState(EnemyBrain.StateID.Investigate, target);
            return;
        }

        // Why: own lost-sight timer. The pawn's lost event fires only while CachedPlayer
        // is set, so a chase that began without a sighting never ended.
        if (body.IsTargetVisible(target)) lostSightTimer = 0f;
        else lostSightTimer += Time.deltaTime;

        if (lostSightTimer >= body.TimeToLost)
        {
            brain.ChangeState(EnemyBrain.StateID.Investigate, target);
            return;
        }

        if (!body.IsTargetReachable(target.position))
        {
            // Why: the target is near but cut off (cell door, furniture island). Pause sightings
            // so Chase and Investigate can't swap every frame; Investigate's partial path stops
            // at the closest reachable point.
            body.StartUnreachableCooldown();
            brain.ChangeState(EnemyBrain.StateID.Investigate, target);
            return;
        }
        
        body.MoveToTarget(target.position, false);

        if (Vector3.Distance(body.transform.position, target.position) <= 3.0f && !body.IsAttackCooldown)
        {
            body.agent.ResetPath();
            body.agent.velocity = Vector3.zero;
            body.agent.isStopped = true;
            
            brain.ChangeState(EnemyBrain.StateID.Attack, target);
        }
    }

    /// <summary>
    /// gives the last known position of the player and starts searching for him.
    /// </summary>
    private void LostPlayer()
    {
        brain.ChangeState(EnemyBrain.StateID.Investigate, target);
    }

    public override void Exit()
    {
        body.anim.SetBool(EnemyAnim.IsRun, false);
        body.OnLostPlayer.RemoveListener(LostPlayer);
    }
}
