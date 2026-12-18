
using UnityEngine;

public class StunnedState : BaseState
{
    private float timer;

    public StunnedState(EnemyBrain brain, EnemyPawn body, EnemySounds sound) : base(brain, body, sound)
    {
    }

    public override void Enter()
    {
        base.Enter();

        // Start stun countdown
        timer = body.StunDuration;

        sound.SelectGrowl(brain.CurrentStateID);

        if (body.anim != null)
        {
            // Why: the bool holds the Stunned loop; the trigger plays the get-hit once per stun.
            // Bool first, so a re-stun keeps both IsStunned writes next to each other in
            // PurrNet's network batch.
            body.anim.SetBool(EnemyAnim.IsStunned, true);
            body.anim.SetTrigger(EnemyAnim.Stun);
        }
    }

    public override void Update()
    {
        timer -= Time.deltaTime;
        // Return to idle when stun expires
        if (timer <= 0f)
            brain.ChangeState(EnemyBrain.StateID.Idle);
    }

    public override void Exit()
    {
        // Reset stun animation state
        if (body.anim != null)
        {
            // Why: drop an unused trigger so it can't replay the get-hit later.
            body.anim.ResetTrigger(EnemyAnim.Stun);
            body.anim.SetBool(EnemyAnim.IsStunned, false);
        }
    }
}