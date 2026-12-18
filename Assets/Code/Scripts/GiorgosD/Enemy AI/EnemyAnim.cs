using UnityEngine;

// Why: one place for the Stalker's Animator parameter names. A typo in a string ("isRun")
// failed silently at runtime; a typo in a field name fails at compile time.
public static class EnemyAnim
{
    public static readonly int IsRun = Animator.StringToHash("IsRun");
    public static readonly int IsWalk = Animator.StringToHash("IsWalk");
    public static readonly int IsStunned = Animator.StringToHash("IsStunned");
    public static readonly int Attack = Animator.StringToHash("Attack");
    // Why: plays the get-hit once per stun; the IsStunned bool alone replayed it every second.
    public static readonly int Stun = Animator.StringToHash("Stun");
}
