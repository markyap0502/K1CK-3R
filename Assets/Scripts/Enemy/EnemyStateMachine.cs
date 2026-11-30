using UnityEngine;
using UnityEngine.AI;
using System.Collections.Generic;

public enum EnemyState
{
    Off,
    Chase,
    KnockedDown,
    WakeUp,
    Dead,
    Idle,
    Taunt
}

[RequireComponent(typeof(NavMeshAgent))]
[RequireComponent(typeof(EnemyHealthTint))]
public abstract class EnemyStateMachine : MonoBehaviour, IKickHitReceiver, IDeathTriggerTarget, IPropImpactReceiver
{
    public event System.Action<EnemyStateMachine> Died;
    public event System.Action<EnemyStateMachine> Kicked;
    [Header("State Machine")]
    [SerializeField, Tooltip("Stay idle and recover to idle instead of chasing. Kicks still knock this enemy down.")]
    private bool dummyMode;
    [SerializeField] private Transform player;
    [SerializeField, Min(0f)] private float activationDistance = 10f;
    [SerializeField, Min(0f)] private float attackDistance = 1.5f;
    [SerializeField, Min(0f)] private float recoveryDelay = 2f;
    [SerializeField, Min(0f)] private float activationTransitionTime = 0.65f;

    [Header("Chase Spacing")]
    [SerializeField, Min(0f), Tooltip("Preferred centre-to-centre distance between upright enemies. Set to zero to disable repositioning.")]
    private float enemySpacing = 1.5f;

    [Header("Taunt Navigation")]
    [SerializeField, Min(0f)] private float unreachableDelay = 1f;
    [SerializeField, Min(0.1f)] private float pathRetryInterval = 0.5f;
    [SerializeField, Min(0.1f)] private float stuckDelay = 2f;
    [SerializeField, Min(0f)] private float tauntTurnSpeed = 540f;

    [Header("Health")]
    [SerializeField, Min(1f)] private float maximumHealth = 100f;

    [Header("Ragdoll Impact Damage")]
    [SerializeField] private Vector2 collisionDamage = new Vector2(5f, 10f);
    [SerializeField, Tooltip("Faster enemy speed for minimum and maximum collision damage, in metres per second. Slower contacts do no damage.")]
    private Vector2 collisionDamageSpeeds = new Vector2(0.5f, 20f);
    [SerializeField, Min(0.1f), Tooltip("Deduplicates the many limb contacts from one enemy-to-enemy impact.")]
    private float collisionDamageCooldown = 0.75f;
    [SerializeField, Range(0f, 1f)] private float impactKnockdownTransfer = 0.5f;

    [Header("Wall Impacts")]
    [SerializeField] private Vector2 wallImpactDamage = new Vector2(5f, 10f);
    [SerializeField, Tooltip("Speed into the wall for minimum and maximum damage. Slower contacts only use the physics material bounce.")]
    private Vector2 wallImpactSpeeds = new Vector2(2.5f, 20f);
    [SerializeField, Range(0f, 1f)] private float wallBounce = 0.65f;
    [SerializeField, Min(0.05f), Tooltip("Counts the limb contacts from one wall impact once.")]
    private float wallImpactCooldown = 0.25f;

    protected NavMeshAgent Agent { get; private set; }
    protected Transform Target => player;
    protected float AttackRange => attackDistance;
    protected virtual bool IsAttacking => false;
    protected virtual Vector3 ImpactVelocity => Agent.enabled && Agent.isOnNavMesh ? Agent.velocity : Vector3.zero;
    public EnemyState CurrentState { get; private set; } = EnemyState.Off;
    public bool IsDead => CurrentState == EnemyState.Dead;
    public bool IsKnockedDown => CurrentState == EnemyState.KnockedDown;
    public Vector3 KnockdownVelocity => IsKnockedDown ? preImpactVelocity : Vector3.zero;
    public float CurrentHealth { get; private set; }
    public float MaximumHealth => maximumHealth;
    public bool IsDeploymentProtected { get; private set; }

    private float groundedTime;
    private float nextPathUpdate;
    private float activationElapsed;
    private NavMeshPath reachabilityPath;
    private float nextReachabilityUpdate;
    private bool playerReachable;
    private float unreachableTime;
    private float stalledTime;
    private Vector3 progressPosition;
    private bool tauntingForKnockdown;
    private EnemyHealthTint healthTint;
    private float preImpactSpeed;
    private Vector3 preImpactVelocity;
    private float nextWallImpact;
    private readonly Dictionary<EnemyStateMachine, float> nextCollisionDamage = new();
    private readonly Dictionary<int, HashSet<(int, int)>> soundContacts = new();
    private readonly HashSet<int> soundedContacts = new();
    private static readonly HashSet<EnemyStateMachine> enabledEnemies = new();
    private bool hasChaseDestination;
    private Vector3 chaseOffset;
    private Vector3 chaseDestination;
    private int chaseSlot = -1;
    private NavMeshPath chasePath;
    private bool lifetimeInitialized;
    private bool hasDetectedPlayer;
    protected bool IsActivating { get; private set; }
    protected float ActivationBlend => activationTransitionTime <= 0f ? 1f :
        Mathf.SmoothStep(0f, 1f, activationElapsed / activationTransitionTime);

    protected virtual void Awake()
    {
        Agent = GetComponent<NavMeshAgent>();
        // A placed dummy may stand on a prop outside the navigation surface.
        // Navigation must not project its authored position onto another floor.
        if (dummyMode)
            Agent.enabled = false;
        reachabilityPath = new NavMeshPath();
        chasePath = new NavMeshPath();
        healthTint = GetComponent<EnemyHealthTint>();
        ResetHealth();
    }

    protected virtual void OnEnable()
    {
        PlayerRagdoll.KnockdownChanged += OnPlayerKnockdownChanged;
        enabledEnemies.Add(this);
    }

    private void OnPlayerKnockdownChanged(PlayerRagdoll source, bool knockedDown)
    {
        if (dummyMode || !isActiveAndEnabled ||
            (CurrentState is not (EnemyState.Chase or EnemyState.Taunt) && !IsActivating))
            return;

        player = source.transform;
        if (knockedDown)
        {
            if (CurrentState == EnemyState.Taunt)
                tauntingForKnockdown = true;
            else
                EnterTaunt();
        }
        else if (CurrentState == EnemyState.Taunt)
        {
            ResumeChaseFromTaunt();
        }
    }

    protected virtual void Start()
    {
        if (lifetimeInitialized)
            return;
        ResetStateForSpawn(player);
    }

    protected void ResetStateForSpawn(Transform target, bool? dummyOverride = null, bool startIdle = false)
    {
        lifetimeInitialized = true;
        IsDeploymentProtected = startIdle;
        if (dummyOverride.HasValue)
            dummyMode = dummyOverride.Value;
        player = target;
        if (player == null)
        {
            PlayerController foundPlayer = FindFirstObjectByType<PlayerController>();
            if (foundPlayer != null)
                player = foundPlayer.transform;
        }
        StopNavigation();
        CurrentState = EnemyState.Off;
        IsActivating = false;
        activationElapsed = 0f;
        hasDetectedPlayer = false;
        groundedTime = 0f;
        nextPathUpdate = 0f;
        nextReachabilityUpdate = 0f;
        playerReachable = false;
        unreachableTime = 0f;
        stalledTime = 0f;
        ResetHealth();
        preImpactSpeed = 0f;
        preImpactVelocity = Vector3.zero;
        nextWallImpact = 0f;
        foreach (EnemyStateMachine other in nextCollisionDamage.Keys)
            if (other != null)
                other.nextCollisionDamage.Remove(this);
        nextCollisionDamage.Clear();
        ClearCollisionSounds();
        tauntingForKnockdown = false;
        chaseSlot = -1;
        progressPosition = transform.position;
        if (dummyMode || startIdle)
        {
            EnterIdle();
            if (startIdle)
            {
                Agent.enabled = false;
                SetDeploymentProtection(true);
            }
        }
        else
        {
            SetOffPose(true);
            // Newly spawned or reused enemies join an alert already active in this scene.
            foreach (EnemyStateMachine ally in enabledEnemies)
                if (ally != this && ally != null && ally.isActiveAndEnabled && !ally.IsDead &&
                    !ally.dummyMode && ally.gameObject.scene == gameObject.scene && ally.hasDetectedPlayer &&
                    ally.player != null && ally.player.gameObject.activeInHierarchy)
                {
                    ReceivePlayerAlert(ally.player);
                    break;
                }
        }
    }

    protected virtual void Update()
    {
        if (PauseMenuController.GameplayBlocked) return;
        if (IsDeploymentProtected)
            return;
        if (dummyMode && CurrentState is EnemyState.Off or EnemyState.Chase or EnemyState.Taunt)
            EnterIdle();

        switch (CurrentState)
        {
            case EnemyState.Off:
                if (IsActivating)
                {
                    activationElapsed += Time.deltaTime;
                    if (activationElapsed >= activationTransitionTime)
                    {
                        IsActivating = false;
                        EnterChase();
                    }
                    break;
                }
                if (player != null && player.gameObject.activeInHierarchy &&
                    (player.position - transform.position).sqrMagnitude <= activationDistance * activationDistance)
                    Activate(player);
                break;
            case EnemyState.Chase:
                Chase();
                break;
            case EnemyState.Taunt:
                UpdateTauntState();
                break;
        }
    }

    private void FixedUpdate()
    {
        // Snapshot whole-enemy speed before the contact solver changes either participant.
        preImpactVelocity = ImpactVelocity;
        preImpactSpeed = preImpactVelocity.magnitude;
        if (CurrentState == EnemyState.KnockedDown)
        {
            if (!TryGetRecoveryPosition(out _))
            {
                groundedTime = 0f;
                return;
            }

            groundedTime += Time.fixedDeltaTime;
            if (groundedTime < recoveryDelay)
                return;
            CurrentState = EnemyState.WakeUp;
        }

        if (CurrentState == EnemyState.WakeUp && TryWakeUp())
        {
            if (dummyMode)
                EnterIdle();
            else
                EnterChase();
        }
    }

    public void Activate(Transform target)
    {
        if (IsDeploymentProtected || dummyMode || !isActiveAndEnabled || CurrentState != EnemyState.Off || IsActivating || target == null)
            return;
        AlertAllEnemies(target);
    }

    private void AlertAllEnemies(Transform target)
    {
        foreach (EnemyStateMachine enemy in enabledEnemies)
            if (enemy != null && enemy.gameObject.scene == gameObject.scene)
                enemy.ReceivePlayerAlert(target);
    }

    private void ReceivePlayerAlert(Transform target)
    {
        if (IsDeploymentProtected || dummyMode || !isActiveAndEnabled || IsDead || target == null)
            return;
        player = target;
        hasDetectedPlayer = true;
        // Recovery and attacks keep their current timing; only dormant enemies activate.
        if (CurrentState != EnemyState.Off || IsActivating || !lifetimeInitialized)
            return;
        activationElapsed = 0f;
        IsActivating = true;
        BeginActivation();
        if (activationTransitionTime <= 0f)
        {
            IsActivating = false;
            EnterChase();
        }
    }

    public void OnKicked(GameObject attacker, KickType kickType, float power = 5f)
    {
        if (IsDeploymentProtected || !isActiveAndEnabled || CurrentState is EnemyState.KnockedDown or EnemyState.WakeUp or EnemyState.Dead)
            return;

        if (attacker != null)
            player = attacker.transform;
        KnockDownFromImpact(attacker, kickType, power);
        if (!dummyMode && player != null)
            AlertAllEnemies(player);
        Kicked?.Invoke(this);
        if (kickType == KickType.Flying)
        {
            PlayerKick source = attacker != null ? attacker.GetComponentInParent<PlayerKick>() : null;
            float damage = source != null ? source.GetKickDamage(kickType, power) :
                Mathf.Lerp(10f, 20f, Mathf.InverseLerp(5f, 15f, power));
            TakeDamage(damage);
        }
    }

    public bool ReceivePropImpact(GameObject projectile, GameObject kicker, float damage, Vector3 velocity, float knockdownPower)
    {
        if (!isActiveAndEnabled || IsDeploymentProtected || IsDead)
            return false;
        if (kicker != null && kicker.GetComponent<PlayerController>() != null)
            player = kicker.transform;
        KnockDownFromImpact(projectile, KickType.Flying, knockdownPower);
        if (!dummyMode && player != null) AlertAllEnemies(player);
        TakeDamage(damage);
        return true;
    }

    private void KnockDownFromImpact(GameObject attacker, KickType kickType, float power)
    {
        IsActivating = false;
        CancelAttack();
        CancelTaunt();
        SetOffPose(false);
        CurrentState = EnemyState.KnockedDown;
        groundedTime = 0f;
        StopNavigation();
        Agent.enabled = false;
        EnterKnockedDown(attacker, kickType, power);
        preImpactVelocity = ImpactVelocity;
        preImpactSpeed = preImpactVelocity.magnitude;
    }

    private void ResetHealth()
    {
        CurrentHealth = Mathf.Max(1f, maximumHealth);
        if (healthTint != null)
            healthTint.ApplyHealth(1f);
    }

    public void TakeDamage(float damage)
    {
        if (IsDeploymentProtected || !isActiveAndEnabled || IsDead || damage <= 0f)
            return;
        CurrentHealth = Mathf.Max(0f, CurrentHealth - damage);
        healthTint?.ApplyHealth(CurrentHealth / Mathf.Max(1f, maximumHealth));
        if (CurrentHealth <= 0f)
            Die();
    }

    public void HandleRagdollImpact(GameObject strikingBody, Collision collision)
    {
        Collider contact = collision.collider;
        if (!isActiveAndEnabled || CurrentState != EnemyState.KnockedDown || contact == null)
            return;
        EnemyStateMachine other = contact.GetComponentInParent<EnemyStateMachine>();
        if (other == null)
        {
            HandleWallImpact(collision);
            return;
        }
        if (other == this || other.IsDeploymentProtected || !other.isActiveAndEnabled || other.CurrentState == EnemyState.Dead)
            return;

        if ((nextCollisionDamage.TryGetValue(other, out float next) && Time.time < next) ||
            (other.nextCollisionDamage.TryGetValue(this, out next) && Time.time < next))
            return;

        float fastestSpeed = Mathf.Max(preImpactSpeed, other.preImpactSpeed);
        if (other.CurrentState != EnemyState.KnockedDown)
        {
            // Keep collision knockdown without changing the struck enemy's player target.
            other.KnockDownFromImpact(strikingBody, KickType.Flying, fastestSpeed * impactKnockdownTransfer);
        }
        float minSpeed = Mathf.Max(0f, collisionDamageSpeeds.x);
        if (fastestSpeed < minSpeed)
            return;
        float maxSpeed = Mathf.Max(minSpeed + 0.01f, collisionDamageSpeeds.y);
        float minimum = Mathf.Max(0f, collisionDamage.x);
        float maximum = Mathf.Max(minimum, collisionDamage.y);
        float damage = Mathf.Lerp(minimum, maximum, Mathf.InverseLerp(minSpeed, maxSpeed, fastestSpeed));
        float nextTime = Time.time + Mathf.Max(0.1f, collisionDamageCooldown, other.collisionDamageCooldown);
        nextCollisionDamage[other] = nextTime;
        other.nextCollisionDamage[this] = nextTime;
        PlayCollisionSoundOnce(contact, other, collision.contactCount > 0 ? collision.GetContact(0).point : contact.bounds.center);
        TakeDamage(damage);
        other.TakeDamage(damage);
    }

    private void HandleWallImpact(Collision collision)
    {
        Collider wall = collision.collider;
        // Props have their own fixed impact damage; do not also count them as a wall.
        if (wall.GetComponentInParent<PooledRoundObject>() != null) return;
        if (Time.time < nextWallImpact || wall.transform.IsChildOf(transform) ||
            wall.GetComponentInParent<PlayerRagdoll>() != null ||
            wall.GetComponentInParent<EnemyDebrisMesh>() != null ||
            (wall.attachedRigidbody != null && !wall.attachedRigidbody.isKinematic))
            return;
        // Lethal walls and areas continue to use their death-trigger behavior.
        EnemyDeathTrigger lethal = wall.GetComponentInParent<EnemyDeathTrigger>();
        if (lethal != null && lethal.isActiveAndEnabled)
            return;

        Vector3 normal = Vector3.zero;
        Vector3 impactPoint = wall.bounds.center;
        float speed = 0f;
        for (int i = 0; i < collision.contactCount; i++)
        {
            Vector3 candidate = collision.GetContact(i).normal;
            if (Mathf.Abs(candidate.y) > 0.45f)
                continue;
            float closing = -Vector3.Dot(preImpactVelocity, candidate);
            if (closing > speed) { speed = closing; normal = candidate; impactPoint = collision.GetContact(i).point; }
        }
        float minSpeed = Mathf.Max(0.01f, wallImpactSpeeds.x);
        if (speed < minSpeed)
            return;
        nextWallImpact = Time.time + Mathf.Max(0.05f, wallImpactCooldown);
        PlayCollisionSoundOnce(wall, null, impactPoint);
        groundedTime = 0f;
        BounceOffWall(preImpactVelocity, normal, Mathf.Clamp01(wallBounce));
        float maximumSpeed = Mathf.Max(minSpeed + 0.01f, wallImpactSpeeds.y);
        float minimumDamage = Mathf.Max(0f, wallImpactDamage.x);
        float maximumDamage = Mathf.Max(minimumDamage, wallImpactDamage.y);
        TakeDamage(Mathf.Lerp(minimumDamage, maximumDamage, Mathf.InverseLerp(minSpeed, maximumSpeed, speed)));
    }

    protected virtual void BounceOffWall(Vector3 incomingVelocity, Vector3 normal, float restitution) { }

    private static int SoundContactKey(Collider contact)
    {
        EnemyStateMachine enemy = contact.GetComponentInParent<EnemyStateMachine>();
        if (enemy != null) return enemy.GetInstanceID();
        return contact.attachedRigidbody != null ? contact.attachedRigidbody.GetInstanceID() : contact.GetInstanceID();
    }

    public void RegisterSoundContact(GameObject body, Collider contact)
    {
        if (contact == null || contact.transform.IsChildOf(transform)) return;
        int key = SoundContactKey(contact);
        if (!soundContacts.TryGetValue(key, out var contacts))
        {
            EnemyStateMachine other = contact.GetComponentInParent<EnemyStateMachine>();
            bool recentImpact = other != null && nextCollisionDamage.TryGetValue(other, out float next) && Time.time < next;
            if (!recentImpact)
            {
                soundedContacts.Remove(key);
                if (other != null && !other.soundContacts.ContainsKey(GetInstanceID()))
                    other.soundedContacts.Remove(GetInstanceID());
            }
            contacts = new HashSet<(int, int)>();
            soundContacts.Add(key, contacts);
        }
        contacts.Add((body.GetInstanceID(), contact.GetInstanceID()));
    }

    public void UnregisterSoundContact(GameObject body, Collider contact)
    {
        if (contact == null) return;
        int key = SoundContactKey(contact);
        if (!soundContacts.TryGetValue(key, out var contacts)) return;
        contacts.Remove((body.GetInstanceID(), contact.GetInstanceID()));
        if (contacts.Count > 0) return;
        soundContacts.Remove(key);
        soundedContacts.Remove(key);
        EnemyStateMachine other = contact.GetComponentInParent<EnemyStateMachine>();
        if (other != null && !other.soundContacts.ContainsKey(GetInstanceID()))
            other.soundedContacts.Remove(GetInstanceID());
    }

    private void PlayCollisionSoundOnce(Collider contact, EnemyStateMachine other, Vector3 position)
    {
        if (!soundedContacts.Add(SoundContactKey(contact))) return;
        // Both enemies receive damage, but only one voice belongs to this contact.
        if (other != null && !other.soundedContacts.Add(GetInstanceID())) return;
        GetComponent<CharacterAudio>()?.PlayCollisionDamage(position);
    }

    public void PlayLethalWallCollision(Collider wall, Vector3 position)
    {
        if (IsKnockedDown && wall != null) PlayCollisionSoundOnce(wall, null, position);
    }

    protected void ClearCollisionSounds()
    {
        int ownId = GetInstanceID();
        foreach (EnemyStateMachine other in enabledEnemies)
            if (other != null && other != this)
            {
                other.soundContacts.Remove(ownId);
                other.soundedContacts.Remove(ownId);
            }
        soundContacts.Clear();
        soundedContacts.Clear();
    }

    public void Die() => Die(false);

    public void Die(bool ignoreDeploymentProtection)
    {
        if ((IsDeploymentProtected && !ignoreDeploymentProtection) || CurrentState == EnemyState.Dead)
            return;
        if (IsDeploymentProtected)
        {
            IsDeploymentProtected = false;
            SetDeploymentProtection(false);
        }
        CurrentHealth = 0f;
        healthTint?.ApplyHealth(0f);
        IsActivating = false;
        CancelAttack();
        CancelTaunt();
        SetOffPose(false);
        CurrentState = EnemyState.Dead;
        StopNavigation();
        Agent.enabled = false;
        Died?.Invoke(this);
        EnterDead();
    }

    private void EnterChase()
    {
        CurrentState = EnemyState.Chase;
        nextPathUpdate = 0f;
        nextReachabilityUpdate = 0f;
        unreachableTime = 0f;
        stalledTime = 0f;
        progressPosition = transform.position;
        Chase();
    }

    private void EnterIdle()
    {
        IsActivating = false;
        CancelAttack();
        CancelTaunt();
        SetOffPose(false);
        CurrentState = EnemyState.Idle;
        StopNavigation();
        Agent.enabled = false;
    }

    public void CompleteDeployment(Transform target)
    {
        if (!isActiveAndEnabled || !IsDeploymentProtected || IsDead)
            return;
        IsDeploymentProtected = false;
        dummyMode = false;
        player = target;
        hasDetectedPlayer = true;
        SetDeploymentProtection(false);
        EnterChase();
        if (target != null)
            AlertAllEnemies(target);
    }

    protected virtual void SetDeploymentProtection(bool active) { }

    private void Chase()
    {
        if (player == null || !player.gameObject.activeInHierarchy)
        {
            StopNavigation();
            return;
        }

        if (IsPlayerKnockedDown())
        {
            EnterTaunt();
            return;
        }

        if (IsAttacking)
        {
            StopNavigation();
            return;
        }

        unreachableTime = CanReachPlayer() ? 0f : unreachableTime + Time.deltaTime;
        if (unreachableTime >= unreachableDelay && !playerReachable)
        {
            EnterTaunt();
            return;
        }

        bool tryingToMove = Agent.enabled && Agent.isOnNavMesh && !Agent.isStopped &&
                            !Agent.pathPending && Agent.hasPath &&
                            Agent.remainingDistance > Agent.stoppingDistance + 0.15f &&
                            (player.position - transform.position).sqrMagnitude > attackDistance * attackDistance;
        if (!tryingToMove || Vector3.ProjectOnPlane(transform.position - progressPosition, Vector3.up).sqrMagnitude >= 0.01f)
        {
            progressPosition = transform.position;
            stalledTime = 0f;
        }
        else
        {
            stalledTime += Time.deltaTime;
            if (stalledTime >= stuckDelay)
            {
                EnterTaunt();
                return;
            }
        }

        if (Time.time < nextPathUpdate)
            return;
        nextPathUpdate = Time.time + 0.15f;

        if (!Agent.enabled || !Agent.isOnNavMesh)
        {
            var filter = new NavMeshQueryFilter { agentTypeID = Agent.agentTypeID, areaMask = Agent.areaMask };
            if (!NavMesh.SamplePosition(transform.position, out NavMeshHit hit, Mathf.Max(Agent.radius, 0.3f), filter))
                return;
            Agent.enabled = true;
            Agent.Warp(hit.position);
        }
        if (!Agent.isOnNavMesh)
            return;

        bool positioned = UpdateChaseDestination();
        bool canAttackFromHere = enemySpacing <= 0f ||
                                 ((!positioned || Vector3.ProjectOnPlane(chaseDestination - transform.position, Vector3.up).sqrMagnitude <= 0.16f) &&
                                  !IsCrowded(transform.position, 0.85f));
        if (canAttackFromHere && (player.position - transform.position).sqrMagnitude <= attackDistance * attackDistance)
        {
            StopNavigation();
            Attack();
            return;
        }

        // Approach separate positions around the player instead of converging on the same point.
        Agent.stoppingDistance = positioned ? 0.1f : Mathf.Max(0f, attackDistance - Agent.radius * 0.25f);
        Agent.isStopped = false;
        Agent.SetDestination(positioned ? chaseDestination : player.position);
    }

    private bool UpdateChaseDestination()
    {
        if (enemySpacing <= 0f)
        {
            hasChaseDestination = false;
            return false;
        }

        var filter = new NavMeshQueryFilter { agentTypeID = Agent.agentTypeID, areaMask = Agent.areaMask };
        float radius = Mathf.Max(0.25f, attackDistance * 0.8f);
        float bestScore = float.PositiveInfinity;
        int bestSlot = -1;
        Vector3 bestPoint = default;
        Vector3 bestOffset = default;
        const int slotsPerRing = 12;
        for (int ring = 0; ring < 2; ring++)
        {
            float ringRadius = radius + ring * enemySpacing;
            for (int slot = 0; slot < slotsPerRing; slot++)
            {
                float angle = (slot + ring * 0.5f) * Mathf.PI * 2f / slotsPerRing;
                Vector3 offset = new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * ringRadius;
                if (!NavMesh.SamplePosition(player.position + offset, out NavMeshHit hit, Mathf.Max(0.25f, Agent.radius), filter))
                    continue;

                int index = ring * slotsPerRing + slot;
                float score = Vector3.Distance(transform.position, hit.position) * 0.25f + ring * 3f;
                if (hasChaseDestination && index == chaseSlot)
                    score -= 0.5f;
                foreach (EnemyStateMachine other in enabledEnemies)
                {
                    if (!IsSpacingPeer(other))
                        continue;
                    float spacing = Mathf.Max(enemySpacing, other.enemySpacing, Agent.radius + other.Agent.radius);
                    float distance = Vector3.ProjectOnPlane(hit.position - other.transform.position, Vector3.up).magnitude;
                    score += Mathf.Pow(Mathf.Max(0f, spacing - distance), 2f) * 15f;
                    if (other.CurrentState == EnemyState.Chase && other.hasChaseDestination && other.player == player)
                    {
                        Vector3 reservation = player.position + other.chaseOffset;
                        float reservedDistance = Vector3.ProjectOnPlane(hit.position - reservation, Vector3.up).magnitude;
                        score += Mathf.Pow(Mathf.Max(0f, spacing - reservedDistance), 2f) * 25f;
                    }
                }
                if (score >= bestScore)
                    continue;
                // Reject destinations without a complete route.
                if (!NavMesh.CalculatePath(transform.position, hit.position, filter, chasePath) ||
                    chasePath.status != NavMeshPathStatus.PathComplete)
                    continue;
                bestScore = score;
                bestSlot = index;
                bestPoint = hit.position;
                bestOffset = hit.position - player.position;
            }
        }

        hasChaseDestination = bestSlot >= 0;
        if (hasChaseDestination)
        {
            chaseSlot = bestSlot;
            chaseDestination = bestPoint;
            chaseOffset = bestOffset;
        }
        return hasChaseDestination;
    }

    private bool IsSpacingPeer(EnemyStateMachine other)
    {
        return other != null && other != this && other.isActiveAndEnabled && other.Agent != null &&
               other.CurrentState is not (EnemyState.KnockedDown or EnemyState.Dead) &&
               Mathf.Abs(other.transform.position.y - transform.position.y) <= Agent.height;
    }

    private bool IsCrowded(Vector3 position, float tolerance)
    {
        foreach (EnemyStateMachine other in enabledEnemies)
        {
            if (!IsSpacingPeer(other))
                continue;
            float spacing = Mathf.Max(enemySpacing, other.enemySpacing, Agent.radius + other.Agent.radius) * tolerance;
            if (Vector3.ProjectOnPlane(position - other.transform.position, Vector3.up).sqrMagnitude < spacing * spacing)
                return true;
        }
        return false;
    }

    private bool IsPlayerKnockedDown()
    {
        PlayerRagdoll ragdoll = player != null ? player.GetComponentInParent<PlayerRagdoll>() : null;
        return ragdoll != null && ragdoll.IsKnockedDown;
    }

    private bool CanReachPlayer()
    {
        if (Time.time < nextReachabilityUpdate)
            return playerReachable;
        nextReachabilityUpdate = Time.time + pathRetryInterval;
        if (player == null || !player.gameObject.activeInHierarchy)
            return playerReachable = false;

        var filter = new NavMeshQueryFilter { agentTypeID = Agent.agentTypeID, areaMask = Agent.areaMask };
        float snapDistance = Mathf.Max(0.3f, Agent.radius);
        playerReachable = NavMesh.SamplePosition(transform.position, out NavMeshHit origin, snapDistance, filter) &&
                          NavMesh.SamplePosition(player.position, out NavMeshHit target, snapDistance, filter) &&
                          NavMesh.CalculatePath(origin.position, target.position, filter, reachabilityPath) &&
                          reachabilityPath.status == NavMeshPathStatus.PathComplete;
        return playerReachable;
    }

    private void EnterTaunt()
    {
        IsActivating = false;
        CancelAttack();
        CancelTaunt();
        SetOffPose(false);
        StopNavigation();
        CurrentState = EnemyState.Taunt;
        tauntingForKnockdown = IsPlayerKnockedDown();
        nextReachabilityUpdate = 0f;
        FacePlayerForTaunt();
        BeginTaunt();
    }

    private void UpdateTauntState()
    {
        bool hasTarget = player != null && player.gameObject.activeInHierarchy;
        bool knockedDown = hasTarget && IsPlayerKnockedDown();
        if (tauntingForKnockdown && !knockedDown)
        {
            ResumeChaseFromTaunt();
            return;
        }
        if (hasTarget && (knockedDown || !CanReachPlayer()))
        {
            tauntingForKnockdown |= knockedDown;
            FacePlayerForTaunt();
            TickTaunt();
            return;
        }

        ResumeChaseFromTaunt();
    }

    private void FacePlayerForTaunt()
    {
        if (player == null)
            return;
        PlayerRagdoll ragdoll = player.GetComponentInParent<PlayerRagdoll>();
        Vector3 position = ragdoll != null ? (ragdoll.IsDead ? ragdoll.DeathFocusPosition : ragdoll.FollowPosition) : player.position;
        Vector3 direction = Vector3.ProjectOnPlane(position - transform.position, Vector3.up);
        if (direction.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(direction),
                tauntTurnSpeed * Time.deltaTime);
    }

    private void ResumeChaseFromTaunt()
    {
        tauntingForKnockdown = false;
        InterruptTaunt();
        EnterChase();
    }

    private void StopNavigation()
    {
        hasChaseDestination = false;
        if (Agent != null && Agent.enabled && Agent.isOnNavMesh)
        {
            Agent.isStopped = true;
            Agent.ResetPath();
        }
    }

    protected virtual void OnDisable()
    {
        ClearCollisionSounds();
        enabledEnemies.Remove(this);
        PlayerRagdoll.KnockdownChanged -= OnPlayerKnockdownChanged;
        CancelAttack();
        CancelTaunt();
        StopNavigation();
    }

    protected virtual void Attack()
    {
    }

    protected virtual void CancelAttack() { }
    protected virtual void BeginTaunt() { }
    protected virtual void TickTaunt() { }
    protected virtual void InterruptTaunt() => CancelTaunt();
    protected virtual void CancelTaunt() { }

    protected virtual void BeginActivation()
    {
        SetOffPose(false);
    }

    protected abstract void SetOffPose(bool off);
    protected abstract void EnterKnockedDown(GameObject attacker, KickType kickType, float power);
    protected abstract bool TryGetRecoveryPosition(out Vector3 position);
    protected abstract bool TryWakeUp();
    protected abstract void EnterDead();
}
