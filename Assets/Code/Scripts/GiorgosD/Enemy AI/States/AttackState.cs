using UnityEngine;

public class AttackState : BaseState
{
    private Transform target;
    // Why: the attacked player's own PlayerBody, for chalk checks.
    private PlayerBody targetPlayer;
    private bool hasHitTarget;
    private bool shouldAttack;
    // Why: counts down to a forced Outcome() if the AttackEnd event never fires.
    private float attackTimeout;

    public AttackState(EnemyBrain brain, EnemyPawn body, EnemySounds sound) : base(brain, body, sound)
    {
    }

    public override void Enter()
    {
        base.Enter();

        // Why: clear flags an interrupted swing may have left, so every attack has its wind-up.
        shouldAttack = false;
        hasHitTarget = false;

        target = brain.TargetPos;
        targetPlayer = target != null ? target.GetComponent<PlayerBody>() : null;

        if (body.IsAttackCooldown)
        {
            brain.ChangeState(EnemyBrain.StateID.Chase, target);
            return;
        }
        
        body.agent.ResetPath();
        body.agent.velocity = Vector3.zero;
        body.agent.isStopped = true;
      
        body.ActivateAttackCooldown();
        
        
        sound.SelectGrowl(brain.CurrentStateID);
        
        // Why: start the fallback clock for this swing.
        attackTimeout = body.AttackFallbackTime;
        
        body.OnStartAttack.AddListener(ActivateAttack);
        body.OnEndAttack.AddListener(Outcome);

        body.anim.SetTrigger(EnemyAnim.Attack);
    }

    public override void Update()
    {
        // Why: leave Attack even if the AttackEnd event is lost (interrupted clip).
        attackTimeout -= Time.deltaTime;
        if (attackTimeout <= 0f)
        {
            Outcome();
            return;
        }

        // Why: a despawned target ends the attack instead of freezing the Stalker here.
        if (target == null)
        {
            brain.ChangeState(EnemyBrain.StateID.Idle);
            return;
        }

        // Why: don't track a chalked player. RotateTowards no longer checks this itself.
        if (targetPlayer == null || !targetPlayer.Invis.IsInvis) body.RotateTowards(target.position);

        if (shouldAttack)
        {
            DoAttack();
        }
    }

    private void ActivateAttack()
    {
        shouldAttack = true;
    }    
    
    /// <summary>
    /// Picks random respawn and does attack and sends you to it.
    /// </summary>
    private void DoAttack()
    {
        if (target == null) return;
        
        PlayerBody player = target.GetComponent<PlayerBody>();
        if (player != null && player.Invis.IsInvis)
        {
            hasHitTarget = false;
            return; 
        }
        
        if (body.IsHitSuccess(target))
        {
            int randomIndex = Random.Range(0, brain.RespawnPoints.Count);
            Transform targetPoint = brain.RespawnPoints[randomIndex];
            
            hasHitTarget = true;

            body.TeleportToSpawn(targetPoint.position, player);

            Debug.Log("Player Attacked");
        
            body.InvokeAttacked(target.GetComponent<PlayerBody>());

            shouldAttack = false;
        }
        else
        {
            hasHitTarget = false;
        }
    }

    private void Outcome()
    {
        shouldAttack = false;
        // Why: check chalk on the attacked player. CachedPlayer is already null here once
        // chalk is used (LostTimer clears it), or it can be another player, so the old check
        // never fired and the Stalker went back to Chase.
        bool playerInvis = targetPlayer != null && targetPlayer.Invis.IsInvis;

        if (playerInvis || hasHitTarget)
        {
            brain.ChangeState(EnemyBrain.StateID.Idle);
        }
        else
        {
            brain.ChangeState(EnemyBrain.StateID.Chase, target);
        }
    }

    public override void Exit()
    {
        // Why: an interrupted swing (stun, state change) must not carry into the next Attack.
        shouldAttack = false;
        hasHitTarget = false;

        body.anim.ResetTrigger(EnemyAnim.Attack);
        
        body.OnStartAttack.RemoveListener(ActivateAttack);
        body.OnEndAttack.RemoveListener(Outcome);
        
        body.agent.isStopped = false;
    }
}
