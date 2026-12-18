using PurrNet;
using System;
using System.Collections;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Events;

public class EnemyPawn : NetworkBehaviour
{
    #region Enemy Settings
    [Header("Movement")]
    [SerializeField] private float walkSpeed;
    [SerializeField] private float runSpeed;
    public NavMeshAgent agent { get; private set; }
    public NavMeshPath path { get; private set; }
    public NetworkAnimator anim { get; private set; }

    private EnemyBrain brain;

    [Header("Sight")]
    [SerializeField, Tooltip("How far in front of it can see")] private float sightRange;
    [SerializeField, Tooltip("How close the player need to be for the AI to cinsider him 'touch' distance")] private float autoDetectRange;
    [SerializeField, Range(0, 180), Tooltip("Gives the designer te ability to set the how wide the AIs sight is in rad")] private float sightAngle;
    [SerializeField, Range(0, 180), Tooltip("How wide the AIs sight is when searching for the player. (Idle uses it to mock a looking around with its head anim)")] private float sightAngleSearch;
    private float sightAngleNormal;

    [SerializeField, Tooltip("The offset point (Y) where the raycast start (preferably its head)")] private Transform eyePos;
    private Collider[] playersInSight = new Collider[4]; 
    [SerializeField] private LayerMask playerLayer;
    [SerializeField] private LayerMask obstacleLayer;
    private PlayerBody cachedPlayer;

    public PlayerBody CachedPlayer => cachedPlayer;

    // Why: states ask "who do I see right now" here instead of reading CachedPlayer,
    // which can be null or a different player than the one being chased.
    // It is also null during the unreachable cooldown: InvestigateState polls this
    // instead of listening to the spotted event, and the cooldown must cover it too.
    public PlayerBody VisiblePlayer =>
        hasPlayer && cachedPlayer != null && !cachedPlayer.Invis.IsInvis && Time.time >= spotCooldownEnd
            ? cachedPlayer : null;

    [Header("Lost Player Timer")]
    [SerializeField, Tooltip("How much time does it take for the ai to lose you and enter investigate after the olayer moves out of sight.")]private float timeToLost = 2.0f;
    private bool hasPlayer = false;
    private float timer;

    // Why: ChaseState uses the same lost-sight time for its own timer.
    public float TimeToLost => timeToLost;

    [Header("Unreachable Target")]
    [SerializeField, Tooltip("Seconds to ignore sightings after a chase stops because the target is unreachable.")]
    private float unreachableCooldown = 1.5f;
    // Why: Time.time until which sightings are not reported (see StartUnreachableCooldown).
    private float spotCooldownEnd;

    // Aggression will be revised later.
    [Header("Aggression Settings")]
    [SerializeField, Tooltip("Controls how much each aggression level increases the run speed")] private float runMultiplier;
    [SerializeField, Tooltip("Controls how much each aggression level increases the auto Detection")] private float autoDetectMultiplier;
    [SerializeField, Tooltip("Controls how much each aggression level increases the Sight Range")] private float sightRangeMultiplier;
    [SerializeField, Tooltip("Controls the current aggression level of the enemy")] private int aggressionLevel;
    [SerializeField, Tooltip("Controls the maximum aggression level the enemy can reach")] private int maxAggressionLevel;

    [Header("Attack")] 
    [SerializeField, Tooltip("Controls size of the hitbox")] private Vector3 attackHitBox;
    [SerializeField, Tooltip("Controls how far in front the hitbox will be")] private float attackOffset;
    private bool isAttackCooldown;
    [SerializeField] private float attackTimer = 3.0f;
    private float attackTimerReset;
    [SerializeField] private GameObject attackRayPos;

    public bool IsAttackCooldown => isAttackCooldown;

    // Why: safety exit from AttackState if the AttackEnd animation event never arrives.
    // attack2 lasts about 2.3 s (2.79 s clip at speed 1.2); keep this a little longer.
    [SerializeField, Tooltip("Seconds after which AttackState ends even without the AttackEnd event.")]
    private float attackFallbackTime = 3.0f;

    public float AttackFallbackTime => attackFallbackTime;

    [Header("Stuck Settings")] 
    [SerializeField] private float stuckDistThres = 0.2f;
    [SerializeField] private float stuckTimer = 2.0f;
    private float stuckTimerReset;
    private Vector3 lastTrackedPos;
    [SerializeField] private GameObject shadowParticles;
    [SerializeField] private GameObject bodyVisuals;
    [SerializeField] private float startUnstuckTimer = 0.5f;

    // Why: true while StartUnStuck runs. CheckStuck uses it so it does not start a second
    // routine every frame while the first one is still running (off-navmesh case).
    private bool isUnsticking;

    // Why: true while StartUnStuck has the body hidden. If a state change kills the routine
    // before ToggleShadow(true), StopAll uses it to show the body again.
    private bool isHiddenByUnstuck;

    // Why: UnStuck uses it to snap observers to the new spot right after a server-side Warp.
    private NetworkTransform networkTransform;
    #endregion
    
    #region Events
    public UnityEvent<PlayerBody> OnPlayerSpotted;
    public UnityEvent OnLostPlayer;
    public UnityEvent OnStartAttack;
    public UnityEvent OnEndAttack;
    public UnityEvent<PlayerBody> OnPlayerAttacked;
    #endregion

    #region Body Set up
    private void Awake()
    {
        anim = GetComponentInChildren<NetworkAnimator>();
        agent = GetComponent<NavMeshAgent>();
        // Why: on the Enemy root, next to the agent.
        networkTransform = GetComponent<NetworkTransform>();
        brain = GetComponent<EnemyBrain>();
        path = new();
        sightAngleNormal = sightAngle;
        attackTimerReset = attackTimer;
        stuckTimerReset = stuckTimer;
    }

    // Why: clients only show the position the server sends through the NetworkTransform.
    // An enabled agent there pulls that position onto the client's own navmesh, so after an
    // unstuck Warp to another room or floor the client's copy can stay somewhere else.
    // On the host OnSpawned runs twice, the second time with asServer == false, and isServer
    // keeps the host's agent on then; asServer covers the server call on its own.
    protected override void OnSpawned(bool asServer)
    {
        base.OnSpawned(asServer);

        if (asServer || isServer) return;

        if (agent != null) agent.enabled = false;
    }
    
    private void Update()
    {
        if (!isServer) return;

        Sight();

        AttackCooldown();
        
        if (!hasPlayer)
        {
            LostTimer();
        }
    }
    #endregion
    
    #region Movement
    /// <summary>
    /// Tells the enemy to move to the target possition.
    /// </summary>
    /// <param name="target"> either the player or the point whatever the brain thinks </param>
    public void MoveToTarget(Vector3 target, bool forcePath)
    {
        if (!isServer) return;

        // Why: no LostTimer() call here. Sight/LostTimer already run every frame in Update,
        // and ChaseState checks chalk on its own target.
        if (forcePath || Vector3.Distance(agent.destination, target) > 0.9f) agent.SetDestination(target);
    }

    /// <summary>
    /// Sets speed of enemy depending on the state of the enemy. (true = running, false = walking)
    /// </summary>
    /// <param name="isRunning"></param>
    public void SetMoveSpeed(bool isRunning)
    {
        agent.speed = isRunning ? runSpeed : walkSpeed;
    }

    #endregion

    #region Attack
    /// <summary>
    /// Tells attack state to fire attack
    /// </summary>
    public void StartAttack()
    {
        InvokeStartAttack();
    }

    /// <summary>
    /// Tells attack state to fire change state
    /// </summary>
    public void EndAttack()
    {
        InvokeEndAttack();
    }
    
    /// <summary>
    /// Checks if player is in attack range.
    /// </summary>
    /// <param name="player"></param>
    /// <returns></returns>
    public bool IsHitSuccess(Transform player)
    {
        Vector3 hitboxCenter = transform.position + (transform.forward * attackOffset);

        Collider[] hitColliders = Physics.OverlapBox(hitboxCenter, attackHitBox / 2, transform.rotation, playerLayer);

        isAttackCooldown = true;
        attackTimer = attackTimerReset;

        bool isInBox = Array.Exists(hitColliders, c => c.transform == player);

        if (!isInBox) return false;
        
        Vector3 playerDir = (player.position + Vector3.up * 1.0f) - attackRayPos.transform.position;
        float playerDist = playerDir.magnitude;
        
        if (Physics.Raycast(attackRayPos.transform.position, playerDir.normalized, playerDist, obstacleLayer)) return false;

        return true;
    }

    /// <summary>
    /// It teleports the player to a random spawn point when attacked by the enemy.
    /// </summary>
    /// <param name="spawn"></param>
    /// <param name="player"></param>
    [ObserversRpc]
    public void TeleportToSpawn(Vector3 spawn, PlayerBody player)
    {
        if (player == null) return;
        
        if (player.Invis.IsInvis) return;
        
        var controller = player.GetComponent<CharacterController>();

        if (controller != null) controller.enabled = false;

        player.transform.position = spawn;

        if (controller != null) controller.enabled = true;

        cachedPlayer = null;
    }

    public void ActivateAttackCooldown()
    {
        if (!isServer) return;

        isAttackCooldown = true;
        attackTimer = attackTimerReset;
    }
    
    private void AttackCooldown()
    {
        if (!isAttackCooldown) return;
        
        attackTimer -= Time.deltaTime;

        if (attackTimer <= 0.0f)
        {
            isAttackCooldown = false;
            attackTimer = attackTimerReset;
        }
    }
    #endregion

    #region Stuck Teleport
    /// <summary>
    /// Checks if the enemy needs an unstuck.
    /// </summary>
    /// <returns></returns>
    public void CheckStuck(Transform target, bool stuckOverride)
    {
        if (!isServer) return;

        // Why: an unstuck routine is already running. Without this, the off-navmesh branch
        // below starts a new coroutine on every frame until the warp happens.
        if (isUnsticking) return;

        if (stuckOverride)
        {
            StartCoroutine(StartUnStuck(target));
            return;
        }
        
        if (!agent.isOnNavMesh)
        {
            StartCoroutine(StartUnStuck(target));
            return;
        }

        if (!agent.hasPath || agent.remainingDistance <= agent.stoppingDistance || agent.isStopped) return;
        
        
        stuckTimer -= Time.deltaTime;
        if (stuckTimer <= 0f)
        {
            float distMoved = Vector3.Distance(transform.position, lastTrackedPos);
            
            if (distMoved < stuckDistThres)
            {
                lastTrackedPos = transform.position;
                stuckTimer = stuckTimerReset;
                StartCoroutine(StartUnStuck(target));
                return;
            }
            
            lastTrackedPos = transform.position;
            stuckTimer = stuckTimerReset;
        }
    }

    /// <summary>
    /// Starts Unstuck process
    /// </summary>
    /// <param name="target"></param>
    /// <returns></returns>
    private IEnumerator StartUnStuck(Transform target)
    {
        if (!isServer) yield break;

        // Why: set before the first yield, so CheckStuck ignores calls from now on.
        isUnsticking = true;

        anim.SetBool(EnemyAnim.IsWalk, false);
        ToggleShadow(isVisible: false);
        // Why: from here the body is hidden on every client, and StopAll must know it.
        isHiddenByUnstuck = true;

        yield return new WaitForSeconds(startUnstuckTimer);
        UnStuck(target);

        yield return new WaitForSeconds(startUnstuckTimer);
        ToggleShadow(isVisible: true);
        // Why: clear both flags before ChangeState. ChangeState runs BaseState.Enter, which
        // calls StopAll, and StopAll must not show the body a second time.
        isHiddenByUnstuck = false;
        isUnsticking = false;
        brain.ChangeState(EnemyBrain.StateID.Idle);
    }
    
    /// <summary>
    /// UnStucks the enemy.
    /// </summary>
    /// <param name="target"></param>
    private void UnStuck(Transform target)
    {
        if (!isServer) return;
        
        Vector3 destPos = target.position;
        
        if (NavMesh.SamplePosition(target.position, out NavMeshHit hit, 6f, NavMesh.AllAreas)) destPos = hit.position;
        
        if (agent.hasPath) agent.ResetPath();
        
        agent.Warp(destPos);
        // Why: snap observers to the new spot (TargetRpc teleport, no interpolation) instead of
        // sliding the client copy, and its collider, through walls or floors from the old one.
        if (networkTransform != null) networkTransform.ForceSync();
        lastTrackedPos = destPos;
        stuckTimer = stuckTimerReset;
    }
    
    //Enables/Disables Shadow Particles.
    [ObserversRpc(bufferLast: true)]
    private void ToggleShadow(bool isVisible)
    {
        bodyVisuals.SetActive(isVisible);
        Instantiate(shadowParticles, transform.position + Vector3.down, transform.rotation);
    }
    #endregion

    #region Aggression
    /// <summary>
    /// Increasses the aggression level of the enemy by 1 and updates all the stats accordingly. (Later will change to listen to event)
    /// </summary>
    public void IncreaseAggression()
    {
        if (aggressionLevel < maxAggressionLevel)
        {
            aggressionLevel++;
            runSpeed *= runMultiplier;
            autoDetectRange *= autoDetectMultiplier;
            sightRange *= sightRangeMultiplier;
            //checkFrequency -= checkFrequencyReduction;

            Debug.Log($"Aggression increased to level {aggressionLevel}");
            return;
        }

        Debug.LogWarning("Aggression level is already at maximum!");
    }

    /// <summary>
    /// Does the opposite of IncreaseAggression.
    /// </summary>
    public void DecreaseAggression()
    {
        if (aggressionLevel > 0)
        {
            aggressionLevel--;
            runSpeed /= runMultiplier;
            autoDetectRange /= autoDetectMultiplier;
            sightRange /= sightRangeMultiplier;
            //checkFrequency += checkFrequencyReduction;
            Debug.Log($"Aggression decreased to level {aggressionLevel}");
            return;
        }
        Debug.LogWarning("Aggression level is already at minimum!");
    }
    #endregion

    #region Turning
    /// <summary>
    /// Makes the enemy always face the player.
    /// Needed cause sometimes the player can outmaneuver the enemy and stay behind it without the enemy being able to turn around to get him putting them in a stalemate.
    /// </summary>
    /// <param name="targetPos"></param>
    /// <returns></returns>
    public void RotateTowards(Vector3 targetPos)
    {
        // Why: the chalk check moved to AttackState, on the attacked player.
        // CachedPlayer here could be null or another player.
        if (!isServer) return;

        Vector3 direction = (targetPos - transform.position);
        direction.y = 0;
        
        if (direction.sqrMagnitude < 0.001f) return;
        
        Quaternion targetRot = Quaternion.LookRotation(direction);
        transform.rotation = targetRot;
    }

    /// <summary>
    /// Check for if enemy is facing target.
    /// </summary>
    /// <param name="targetPos"></param>
    /// <returns></returns>
    public bool IsFacingTarget(Vector3 targetPos)
    {
        Vector3 directionToTarget = (targetPos - transform.position).normalized;

        directionToTarget.y = 0;

        float dotProduct = Vector3.Dot(transform.forward.normalized, directionToTarget.normalized);

        return dotProduct >= 0.95f;
    }
    #endregion
    
    #region Sight Lost Timer
    /// <summary>
    /// A timer that checks when the ai actually should lose the player and stop following his live pos
    /// </summary>
    private void LostTimer()
    {
        if (!isServer) return;
        
        if (cachedPlayer == null) return;

        if (cachedPlayer.Invis.IsInvis)
        {
            // Why: no StopAll() here. ChaseState handles chalk itself, and StopAll() wiped
            // the path the next state had just set (and the unstuck routine).
            hasPlayer = false;
            cachedPlayer = null;
            timer = 0f;
            InvokeOnLost();
            return;
        }
        
        timer += Time.deltaTime;

        if (timer >= timeToLost)
        {
            hasPlayer = false;
            cachedPlayer = null;
            timer = 0f;
            InvokeOnLost();
        }
    }
    #endregion

    #region Target Reachability Check
    /// <summary>
    /// Checks if it can reach the player
    /// </summary>
    /// <param name="targetPos"></param>
    /// <returns></returns>
    public bool IsTargetReachable(Vector3 targetPos)
    {
        if (!NavMesh.SamplePosition(targetPos, out NavMeshHit hit, 5f, NavMesh.AllAreas))
            return false;

        if (!agent.CalculatePath(hit.position, path))
            return false;

        return path.status == NavMeshPathStatus.PathComplete;
    }

    /// <summary>
    /// Ignores sightings for unreachableCooldown seconds.
    /// </summary>
    // Why: called by ChaseState when the target is cut off, so the spotted event can't pull
    // the Stalker straight back into Chase while reachability flickers.
    public void StartUnreachableCooldown()
    {
        spotCooldownEnd = Time.time + unreachableCooldown;
    }
    #endregion
    
    #region Sight
    /// <summary>
    /// Checks for players in sight and if it finds any.
    /// </summary>
    private void Sight()
    {
        if (!isServer) return;
        
        if (cachedPlayer != null)
        {
            if (IsTargetVisible(cachedPlayer.transform) && IsTargetReachable(cachedPlayer.transform.position) && !cachedPlayer.Invis.IsInvis)
            {
                hasPlayer = true;
                timer = 0f;
                ReportSpotted(cachedPlayer);
                return;
            }

            // Why: no close-range check here any more (autodetect distance + raycast, without
            // reachability). IsTargetVisible above already covers autodetect, so that copy only
            // added sightings of unreachable players, e.g. behind cell bars, and pulled the
            // Stalker back into Chase every frame. With hasPlayer false, LostTimer drops them.
            hasPlayer = false;
            return;
        }
        
        int count = Physics.OverlapSphereNonAlloc(transform.position, sightRange, playersInSight, playerLayer);
        
        for (int i = 0; i < count; i++)
        {
            PlayerBody player = playersInSight[i].GetComponent<PlayerBody>();

            if (IsTargetVisible(player.transform) && IsTargetReachable(player.transform.position) && !player.Invis.IsInvis)
            {
                cachedPlayer = player;
                hasPlayer = true;
                timer = 0f;
                ReportSpotted(cachedPlayer);
                break;
            }
        }
    }

    /// <summary>
    /// Checks if player is visible in the view cone or autodetect range
    /// </summary>
    /// <param name="target"></param>
    /// <returns></returns>
    // Why: public so ChaseState can check sight on its own target.
    public bool IsTargetVisible(Transform target)
    {
        Vector3 targetDestination = target.position;
        if (target.TryGetComponent<Collider>(out Collider col))
        {
            targetDestination = col.bounds.center;
        }

        float distanceToTarget = Vector3.Distance(eyePos.position, targetDestination);
        
        if (distanceToTarget <= autoDetectRange)
        {
            if (!Physics.Raycast(eyePos.position, (targetDestination - eyePos.position).normalized, distanceToTarget, obstacleLayer))
            {
                return true; 
            }
        }
        
        Vector3 directionToTarget = (targetDestination - eyePos.position).normalized;
        
        Vector3 flatForward = transform.forward;
        flatForward.y = 0;
        flatForward.Normalize();

        Vector3 flatDirection = directionToTarget;
        flatDirection.y = 0;
        flatDirection.Normalize();
        
        if (Vector3.Angle(flatForward, flatDirection) < sightAngle / 2f)
        {
            if (!Physics.Raycast(eyePos.position, directionToTarget, distanceToTarget, obstacleLayer)) return true;
        }

        return false;
    }
    
    /// <summary>
    /// This func increases and decreases the Sight angle to mimic the enemy looking around for the player when it loses sight.
    /// </summary>
    [ObserversRpc]
    public void Search(bool isSearching)
    {
        if (isSearching)
        {
            sightAngle = sightAngleSearch;
        }
        else
        {
            sightAngle = sightAngleNormal;
        }
    }
    #endregion

    #region Stop All
    /// <summary>
    /// Safty stops evrything gives brain more control.
    /// </summary>
    public void StopAll()
    {
        if (!isServer) return;

        StopAllCoroutines();
        if (agent.hasPath) agent.ResetPath();

        // Why: StopAllCoroutines may have killed StartUnStuck between ToggleShadow(false) and
        // ToggleShadow(true). Show the body again, or the Stalker stays invisible for the rest
        // of the session. ToggleShadow is bufferLast, so this also fixes what players who
        // join later receive.
        if (isHiddenByUnstuck)
        {
            ToggleShadow(isVisible: true);
            isHiddenByUnstuck = false;
        }

        // Why: the routine is gone, so CheckStuck may start a new one when needed.
        isUnsticking = false;
    }
    #endregion

    #region Gizmos
    private void OnDrawGizmosSelected()
    {
        // Autodetect range (yellow)
        Gizmos.color = Color.yellow;
        Gizmos.DrawWireSphere(transform.position, autoDetectRange);

        // Max sight range (blue)
        Gizmos.color = Color.blue;
        Gizmos.DrawWireSphere(transform.position, sightRange);

        // Sight angle (red lines)
        Vector3 rightLimit = Quaternion.AngleAxis(sightAngle * 0.5f, Vector3.up) * transform.forward;
        Vector3 leftLimit = Quaternion.AngleAxis(-sightAngle * 0.5f, Vector3.up) * transform.forward;

        Gizmos.color = Color.red;
        Gizmos.DrawRay(transform.position, rightLimit * sightRange);
        Gizmos.DrawRay(transform.position, leftLimit * sightRange);
        
        // Attack hitbox (green box)
        Gizmos.color = Color.green;
        Vector3 hitboxCenter = transform.position + (transform.forward * attackOffset);
        Gizmos.matrix = Matrix4x4.TRS(hitboxCenter, transform.rotation, Vector3.one);
        Gizmos.DrawWireCube(Vector3.zero, attackHitBox);
    }
    #endregion
    
    #region Event Helpers
    /// <summary>
    /// Raises the spotted event, unless the unreachable cooldown is running.
    /// </summary>
    // Why: the one place that raises "spotted", so the cooldown covers every listening state.
    private void ReportSpotted(PlayerBody player)
    {
        if (Time.time < spotCooldownEnd) return;

        InvokeSpotted(player);
    }

    /// <summary>
    /// Invokes Spotted Helper
    /// </summary>
    [ObserversRpc]
    private void InvokeSpotted(PlayerBody player)
    {
        OnPlayerSpotted?.Invoke(player);
    }
    
    /// <summary>
    /// Invokes OnLost Helper
    /// </summary>
    [ObserversRpc]
    private void InvokeOnLost()
    {
        OnLostPlayer?.Invoke();
    }

    /// <summary>
    /// Invokes Start Attack
    /// </summary>
    /// <param name="player"></param>
    [ObserversRpc]
    private void InvokeStartAttack()
    {
        OnStartAttack?.Invoke();
    }

    /// <summary>
    /// Invokes End Attack
    /// </summary>
    [ObserversRpc]
    private void InvokeEndAttack()
    {
        OnEndAttack?.Invoke();
    }
    
    /// <summary>
    /// Invokes Attack Helper
    /// </summary>
    [ObserversRpc]
    public void InvokeAttacked(PlayerBody player)
    { 
        OnPlayerAttacked?.Invoke(player);
        AchievementTracker.StalkerCaught(player);
    }
    #endregion
    
    #region Stun
    public float StunDuration { get; private set; }

    public void SetStunDuration(float durationSeconds)
    {
        StunDuration = durationSeconds;
    }
    #endregion
}
