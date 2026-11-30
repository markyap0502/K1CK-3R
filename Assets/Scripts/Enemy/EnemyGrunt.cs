using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(CapsuleCollider))]
public sealed class EnemyGrunt : EnemyStateMachine
{
    public static event Action<EnemyGrunt> InstanceEnabled;
    [Header("Kick Response")]
    [SerializeField, Min(0f)] private float standingKickSpeed = 1.6f;
    [SerializeField] private PhysicsMaterial ragdollBounceMaterial;

    [Header("Attack")]
    [SerializeField, Min(0f)] private float punchDamage = 25f;
    [SerializeField, Min(0f)] private float attackLaunchSpeed = 10f;
    [SerializeField, Min(0f)] private float attackUpwardSpeed = 4f;
    [SerializeField, Min(0f)] private float attackCooldown = 1f;
    [SerializeField, Range(0f, 1f), Tooltip("Impact point as a fraction of the punch clip. Timing follows the animation playback speed.")]
    private float attackImpactTime = 0.52f;

    [Header("Taunt")]
    [SerializeField] private AnimationClip[] angryTaunts = Array.Empty<AnimationClip>();
    [SerializeField, Min(0f)] private float tauntTransitionTime = 0.2f;

    [Header("Animation Transitions")]
    [SerializeField, Min(0f)] private float punchTransitionTime = 0.18f;
    [SerializeField, Min(0f)] private float wakeUpTransitionTime = 0.3f;
    [SerializeField, Range(0.1f, 1f), Tooltip("Fraction of the get-up clip to play before blending back to chase.")]
    private float wakeUpEndTime = 0.8f;
    [SerializeField, Min(0f)] private float actionExitTransitionTime = 0.18f;

    private static readonly int AttackState = Animator.StringToHash("Actions.Attack");
    private static readonly int GettingUpState = Animator.StringToHash("Actions.Getting Up");
    private static readonly int ActionReadyState = Animator.StringToHash("Actions.Ready");

    private const float StandingLift = 0.4f;
    private const float FlyingLiftRatio = 0.35f;
    private const float SettleSpeed = 0.35f;
    private const float Clearance = 0.015f;

    private Animator animator;
    private CapsuleCollider uprightCollider;
    private Rigidbody hips;
    private Rigidbody chest;
    private Rigidbody[] bodies;
    private Collider[] ragdollColliders;
    private BonePose[] uprightPose;
    private Quaternion facing;
    private bool ragdolled;
    private bool restoreAnimator;
    private bool offPose;
    private bool animatorEnabledBeforeOff;
    private BonePose[] offPoseBones;
    private BonePose[] activationPose;
    private RaycastHit[] groundHits = new RaycastHit[8];
    private Collider[] standHits = new Collider[8];
    private readonly Dictionary<int, AnimatorControllerParameterType> animationParameters = new();
    private float movementDuration;
    private float startDirection;
    private int actionLayer;
    private bool attacking;
    private bool attackImpactProcessed;
    private bool attackSwingSoundPlayed;
    private CharacterAudio characterAudio;
    private bool wakingUp;
    private float nextAttackTime;
    private PlayerRagdoll attackTarget;
    private AnimatorCullingMode previousCullingMode;
    private bool actionPlaying;
    private bool actionFadingOut;
    private float actionBlendElapsed;
    private float actionBlendDuration;
    private float actionExitWeight;
    private BonePose[] actionEntryPose;
    private RaycastHit[] attackObstacles = new RaycastHit[8];
    private int[] tauntStateHashes;
    private int lastTauntIndex = -1;
    private int activeTauntState;
    private bool taunting;
    private BonePose[] spawnPose;
    private bool spawnAnimatorEnabled;
    private bool spawnColliderEnabled;
    public EnemyPool PoolOwner { get; internal set; }

    protected override bool IsAttacking => attacking;
    protected override Vector3 ImpactVelocity
    {
        get
        {
            if (!ragdolled || bodies == null)
                return base.ImpactVelocity;
            Vector3 momentum = Vector3.zero;
            float mass = 0f;
            foreach (Rigidbody body in bodies)
                if (!body.isKinematic)
                {
                    momentum += body.linearVelocity * body.mass;
                    mass += body.mass;
                }
            return mass > 0f ? momentum / mass : Vector3.zero;
        }
    }

    protected override void BounceOffWall(Vector3 incomingVelocity, Vector3 normal, float restitution)
    {
        Vector3 desired = incomingVelocity - normal * ((1f + restitution) * Vector3.Dot(incomingVelocity, normal));
        Vector3 change = desired - ImpactVelocity;
        foreach (Rigidbody body in bodies)
            if (!body.isKinematic)
            {
                body.linearVelocity += change;
                body.WakeUp();
            }
    }

    protected override void Awake()
    {
        base.Awake();
        characterAudio = GetComponent<CharacterAudio>();
        animator = GetComponentInChildren<Animator>();
        uprightCollider = GetComponent<CapsuleCollider>();
        if (animator == null || animator.avatar == null || !animator.avatar.isValid || !animator.isHuman)
        {
            enabled = false;
            return;
        }

        hips = GetBoneBody(HumanBodyBones.Hips);
        chest = GetBoneBody(HumanBodyBones.UpperChest) ?? GetBoneBody(HumanBodyBones.Chest) ?? GetBoneBody(HumanBodyBones.Spine);
        if (hips == null)
        {
            enabled = false;
            return;
        }

        bodies = animator.GetComponentsInChildren<Rigidbody>(true)
            .Where(body => body.transform != transform).ToArray();
        RagdollPhysics.Configure(bodies);
        foreach (Rigidbody body in bodies)
        {
            EnemyRagdollImpactRelay relay = body.GetComponent<EnemyRagdollImpactRelay>();
            if (relay == null)
                relay = body.gameObject.AddComponent<EnemyRagdollImpactRelay>();
            relay.Initialize(this);
        }
        // Disabled colliders have no physics attachment yet; find their owning component in the hierarchy.
        ragdollColliders = animator.GetComponentsInChildren<Collider>(true)
            .Where(collider => Array.IndexOf(bodies, collider.GetComponentInParent<Rigidbody>(true)) >= 0).ToArray();
        if (ragdollBounceMaterial != null)
            foreach (Collider collider in ragdollColliders)
                collider.sharedMaterial = ragdollBounceMaterial;
        uprightPose = bodies.Select(body => new BonePose(body.transform)).ToArray();
        animator.applyRootMotion = false;
        actionLayer = animator.GetLayerIndex("Actions");
        tauntStateHashes = angryTaunts.Where(clip => clip != null)
            .Select(clip => Animator.StringToHash("Actions." + clip.name))
            .Where(hash => actionLayer >= 0 && animator.HasState(actionLayer, hash)).ToArray();
        if (animator.runtimeAnimatorController != null)
            foreach (AnimatorControllerParameter parameter in animator.parameters)
                animationParameters[parameter.nameHash] = parameter.type;
        SetRagdollActive(false);
        spawnPose = CapturePose();
        spawnAnimatorEnabled = animator.enabled;
        spawnColliderEnabled = uprightCollider.enabled;
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        InstanceEnabled?.Invoke(this);
    }

    public void ReturnToPool()
    {
        if (PoolOwner != null)
            PoolOwner.ReturnEnemy(this);
    }

    internal void PrepareForPoolReturn()
    {
        CancelAttack();
        CancelTaunt();
        EndAction();
        wakingUp = false;
        Agent.enabled = false;
        SetRagdollActive(false);
        GetComponent<EnemyDeathEffects>()?.ResetForPool();
        animator.enabled = false;
        uprightCollider.enabled = false;
    }

    internal void ResetForPoolSpawn(Transform target, bool dummyMode, bool startIdle = false)
    {
        SetOffPose(false);
        PrepareForPoolReturn();
        foreach (BonePose pose in spawnPose)
            pose.Restore();
        ragdolled = false;
        offPose = false;
        activationPose = null;
        actionEntryPose = null;
        attacking = false;
        taunting = false;
        attackImpactProcessed = false;
        attackTarget = null;
        lastTauntIndex = -1;
        nextAttackTime = 0f;
        movementDuration = 0f;
        startDirection = 0f;
        animator.enabled = spawnAnimatorEnabled;
        if (spawnAnimatorEnabled)
            animator.Rebind();
        uprightCollider.enabled = spawnColliderEnabled;
        ResetStateForSpawn(target, dummyMode, startIdle);
    }

    protected override void SetDeploymentProtection(bool active)
    {
        uprightCollider.enabled = !active && spawnColliderEnabled;
    }

    protected override void Update()
    {
        if (PauseMenuController.GameplayBlocked) return;
        base.Update();
        if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null)
        {
            movementDuration = 0f;
            return;
        }

        bool navigating = CurrentState == EnemyState.Chase && Agent.enabled && Agent.isOnNavMesh;
        Vector3 velocity = navigating ? Vector3.ProjectOnPlane(Agent.velocity, Vector3.up) : Vector3.zero;
        float speed = velocity.magnitude;
        bool moving = navigating && !Agent.isStopped && Agent.desiredVelocity.sqrMagnitude > 0.01f;
        if (moving && movementDuration == 0f)
            startDirection = Vector3.SignedAngle(transform.forward, Agent.desiredVelocity, Vector3.up);

        SetAnimationFloat("MoveSpeed", speed);
        SetAnimationInteger("CurrentGait", speed < 0.05f ? 0 : speed < 1.95f ? 1 : speed < 4.75f ? 2 : 3);
        SetAnimationBool("IsWalking", moving && Agent.speed < 1.95f);
        SetAnimationBool("IsStopped", !moving && speed < 0.5f);
        SetAnimationBool("IsStarting", moving && movementDuration < 0.2f);
        SetAnimationBool("MovementInputTapped", moving && movementDuration == 0f);
        SetAnimationBool("MovementInputPressed", moving && movementDuration > 0f && movementDuration < 0.15f);
        SetAnimationBool("MovementInputHeld", moving && movementDuration >= 0.15f);
        SetAnimationFloat("LocomotionStartDirection", startDirection);
        SetAnimationBool("IsGrounded", !ragdolled && CurrentState != EnemyState.Dead);
        SetAnimationBool("IsJumping", false);
        SetAnimationFloat("FallingDuration", 0f);
        movementDuration = moving ? movementDuration + Time.deltaTime : 0f;
    }

    protected override void BeginActivation()
    {
        activationPose = animator.GetComponentsInChildren<Transform>(true)
            .Where(bone => bone != transform).Select(bone => new BonePose(bone)).ToArray();
        base.BeginActivation();
    }

    private void LateUpdate()
    {
        if (PauseMenuController.GameplayBlocked) return;
        if (IsActivating && activationPose != null)
        {
            // Let the Animator evaluate its idle pose, then fade in from the stored Off pose.
            float blend = ActivationBlend;
            foreach (BonePose pose in activationPose)
                pose.BlendToCurrent(blend);
        }

        UpdateActionBlend();
        UpdateAttack();
        UpdateTauntAnimation();
    }

    protected override void BeginTaunt()
    {
        TickTaunt();
    }

    protected override void TickTaunt()
    {
        if ((taunting && actionPlaying) || tauntStateHashes.Length == 0 || !animator.isActiveAndEnabled)
            return;

        int index;
        if (tauntStateHashes.Length > 1 && lastTauntIndex >= 0)
        {
            index = UnityEngine.Random.Range(0, tauntStateHashes.Length - 1);
            if (index >= lastTauntIndex)
                index++;
        }
        else
        {
            index = UnityEngine.Random.Range(0, tauntStateHashes.Length);
        }
        lastTauntIndex = index;
        activeTauntState = tauntStateHashes[index];
        taunting = true;
        PlayAction(activeTauntState, tauntTransitionTime);
    }

    private void UpdateTauntAnimation()
    {
        if (!taunting || !actionPlaying || actionFadingOut || !animator.isActiveAndEnabled)
            return;
        AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(actionLayer);
        if (state.fullPathHash == activeTauntState && state.normalizedTime >= 1f && !animator.IsInTransition(actionLayer))
            BeginActionExit();
    }

    protected override void InterruptTaunt()
    {
        if (taunting)
            BeginActionExit();
    }

    protected override void CancelTaunt()
    {
        if (!taunting)
            return;
        taunting = false;
        EndAction();
    }

    protected override void Attack()
    {
        if (attacking || Time.time < nextAttackTime || Target == null ||
            !animator.isActiveAndEnabled || actionLayer < 0 || !animator.HasState(actionLayer, AttackState))
            return;

        PlayerRagdoll target = Target.GetComponentInParent<PlayerRagdoll>();
        if (target == null || !target.isActiveAndEnabled || target.IsKnockedDown)
            return;

        Vector3 direction = Vector3.ProjectOnPlane(target.transform.position - transform.position, Vector3.up);
        if (direction.sqrMagnitude > 0.001f)
            transform.rotation = Quaternion.LookRotation(direction);
        attackTarget = target;
        taunting = false;
        attackImpactProcessed = false;
        attacking = true;
        attackSwingSoundPlayed = false;
        PlayAction(AttackState, punchTransitionTime);
    }

    private void UpdateAttack()
    {
        if (!attacking)
            return;
        if (CurrentState != EnemyState.Chase || !animator.isActiveAndEnabled)
        {
            CancelAttack();
            return;
        }

        if (!actionPlaying)
        {
            CancelAttack();
            return;
        }
        if (actionFadingOut)
            return;

        AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(actionLayer);
        if (state.fullPathHash != AttackState)
            return;
        float time = state.normalizedTime;
        float impact = Mathf.Clamp01(attackImpactTime);
        if (!attackSwingSoundPlayed && time >= Mathf.Max(0f, impact -
                (characterAudio != null ? characterAudio.SwingLead : 0.08f)))
        {
            attackSwingSoundPlayed = true;
            characterAudio?.PlayPunchSwing();
        }
        if (!attackImpactProcessed && time >= impact)
        {
            TryHitPlayer();
            // A missed punch stays a miss; it cannot land later during the follow-through.
            attackImpactProcessed = true;
            if (!attacking)
                return;
        }
        if (time >= 1f && !animator.IsInTransition(actionLayer))
            BeginActionExit();
    }

    private void TryHitPlayer()
    {
        if (attackTarget == null || !attackTarget.isActiveAndEnabled || attackTarget.IsKnockedDown)
            return;

        Vector3 toTarget = attackTarget.transform.position - transform.position;
        Vector3 horizontal = Vector3.ProjectOnPlane(toTarget, Vector3.up);
        float height = uprightCollider.height * Mathf.Abs(transform.lossyScale.y);
        if (horizontal.sqrMagnitude > AttackRange * AttackRange || Mathf.Abs(toTarget.y) > height * 0.6f ||
            (horizontal.sqrMagnitude > 0.001f && Vector3.Dot(transform.forward, horizontal.normalized) < 0.5f))
            return;

        Vector3 origin = transform.position + Vector3.up * (height * 0.6f);
        CharacterController targetCollider = attackTarget.GetComponent<CharacterController>();
        Vector3 targetCenter = attackTarget.transform.TransformPoint(targetCollider.center);
        Vector3 line = targetCenter - origin;
        int count;
        while ((count = Physics.RaycastNonAlloc(origin, line.normalized, attackObstacles, line.magnitude,
                   Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) == attackObstacles.Length)
            attackObstacles = new RaycastHit[attackObstacles.Length * 2];
        for (int i = 0; i < count; i++)
        {
            Transform obstacle = attackObstacles[i].collider.transform;
            if (!obstacle.IsChildOf(transform) && !obstacle.IsChildOf(attackTarget.transform))
                return;
        }

        Vector3 direction = horizontal.sqrMagnitude > 0.001f ? horizontal.normalized : transform.forward;
        PlayerHealth health = attackTarget.GetComponent<PlayerHealth>();
        Vector3 launch = direction * attackLaunchSpeed + Vector3.up * attackUpwardSpeed;
        if (health != null)
        {
            if (health.TakePunch(punchDamage, launch))
                characterAudio?.PlayPunchHit();
        }
        else
        {
            characterAudio?.PlayPunchHit();
            attackTarget.KnockDown(launch);
        }
    }

    protected override void CancelAttack()
    {
        if (!attacking)
            return;
        attacking = false;
        attackTarget = null;
        nextAttackTime = Time.time + attackCooldown;
        EndAction();
    }

    private BonePose[] CapturePose()
    {
        return animator.GetComponentsInChildren<Transform>(true)
            .Where(bone => bone != transform).Select(bone => new BonePose(bone)).ToArray();
    }

    private void PlayAction(int state, float transitionTime, BonePose[] entryPose = null)
    {
        if (!actionPlaying)
            previousCullingMode = animator.cullingMode;
        actionPlaying = true;
        actionFadingOut = false;
        actionEntryPose = entryPose ?? CapturePose();
        actionBlendElapsed = 0f;
        actionBlendDuration = transitionTime;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        animator.SetLayerWeight(actionLayer, 1f);
        animator.Play(state, actionLayer, 0f);
        animator.Update(0f);
    }

    private void UpdateActionBlend()
    {
        if (!actionPlaying)
            return;

        actionBlendElapsed += Time.deltaTime;
        float blend = actionBlendDuration <= 0f ? 1f :
            Mathf.SmoothStep(0f, 1f, actionBlendElapsed / actionBlendDuration);
        if (actionFadingOut)
        {
            animator.SetLayerWeight(actionLayer, Mathf.Lerp(actionExitWeight, 0f, blend));
            if (blend >= 1f)
            {
                EndAction();
                if (CurrentState != EnemyState.Taunt)
                    taunting = false;
            }
        }
        else if (actionEntryPose != null)
        {
            foreach (BonePose pose in actionEntryPose)
                pose.BlendToCurrent(blend);
            if (blend >= 1f)
                actionEntryPose = null;
        }
    }

    private void BeginActionExit()
    {
        if (!actionPlaying || actionFadingOut)
            return;
        actionFadingOut = true;
        actionEntryPose = null;
        actionBlendElapsed = 0f;
        actionBlendDuration = actionExitTransitionTime;
        actionExitWeight = animator.GetLayerWeight(actionLayer);
        if (actionBlendDuration <= 0f)
            EndAction();
    }

    private void EndAction()
    {
        if (!actionPlaying)
            return;
        animator.SetLayerWeight(actionLayer, 0f);
        animator.Play(ActionReadyState, actionLayer, 0f);
        animator.cullingMode = previousCullingMode;
        actionPlaying = false;
        actionFadingOut = false;
        actionEntryPose = null;
    }

    private void SetAnimationFloat(string parameter, float value)
    {
        int hash = Animator.StringToHash(parameter);
        if (animationParameters.TryGetValue(hash, out var type) && type == AnimatorControllerParameterType.Float)
            animator.SetFloat(hash, value);
    }

    private void SetAnimationInteger(string parameter, int value)
    {
        int hash = Animator.StringToHash(parameter);
        if (animationParameters.TryGetValue(hash, out var type) && type == AnimatorControllerParameterType.Int)
            animator.SetInteger(hash, value);
    }

    private void SetAnimationBool(string parameter, bool value)
    {
        int hash = Animator.StringToHash(parameter);
        if (animationParameters.TryGetValue(hash, out var type) && type == AnimatorControllerParameterType.Bool)
            animator.SetBool(hash, value);
    }

    protected override void SetOffPose(bool off)
    {
        if (animator == null || hips == null || offPose == off)
            return;

        offPose = off;
        if (off)
        {
            animatorEnabledBeforeOff = animator.enabled;
            animator.enabled = false;
            offPoseBones = animator.GetComponentsInChildren<Transform>(true)
                .Where(bone => bone != transform).Select(bone => new BonePose(bone)).ToArray();
            // Slump the upper body, head, and arms while the unit is deactivated.
            Transform upperBody = chest != null ? chest.transform : hips.transform;
            upperBody.rotation = Quaternion.AngleAxis(18f, transform.right) * upperBody.rotation;
            Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
            if (head != null)
                head.rotation = Quaternion.AngleAxis(30f, transform.right) * head.rotation;
            SlumpArm(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, -1f);
            SlumpArm(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, 1f);
        }
        else
        {
            foreach (BonePose pose in offPoseBones)
                pose.Restore();
            animator.enabled = animatorEnabledBeforeOff;
        }
    }

    private void SlumpArm(HumanBodyBones upperBone, HumanBodyBones lowerBone, HumanBodyBones handBone, float side)
    {
        Transform upper = animator.GetBoneTransform(upperBone);
        Transform lower = animator.GetBoneTransform(lowerBone);
        Transform hand = animator.GetBoneTransform(handBone);
        if (upper == null || lower == null || hand == null)
            return;

        Vector3 upperDirection = -transform.up + transform.right * (side * 0.12f);
        upper.rotation = Quaternion.FromToRotation(lower.position - upper.position, upperDirection) * upper.rotation;
        Vector3 lowerDirection = -transform.up + transform.forward * 0.15f;
        lower.rotation = Quaternion.FromToRotation(hand.position - lower.position, lowerDirection) * lower.rotation;
    }

    private void EnableRagdoll()
    {
        if (!ragdolled)
        {
            facing = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
            restoreAnimator = animator.enabled;
            animator.enabled = false;
            uprightCollider.enabled = false;

            // Use the current animated bone positions as the start of the fall.
            Physics.SyncTransforms();
            SetRagdollActive(true);
            ragdolled = true;
        }
    }

    protected override void EnterKnockedDown(GameObject attacker, KickType kickType, float power)
    {
        wakingUp = false;
        EndAction();
        EnableRagdoll();
        Vector3 away = attacker != null ? hips.position - attacker.transform.position : -transform.forward;
        away = Vector3.ProjectOnPlane(away, Vector3.up);
        if (away.sqrMagnitude < 0.0001f)
            away = attacker != null ? Vector3.ProjectOnPlane(attacker.transform.forward, Vector3.up) : -transform.forward;
        away.Normalize();

        bool flying = kickType == KickType.Flying;
        float launchSpeed = flying ? Mathf.Max(0f, power) : standingKickSpeed;
        Vector3 launch = away * launchSpeed
                         + Vector3.up * (flying ? launchSpeed * FlyingLiftRatio : StandingLift);
        Vector3 spin = Vector3.Cross(Vector3.up, away) * (flying ? 4f : 2.8f);
        Vector3 pivot = hips.worldCenterOfMass;
        foreach (Rigidbody body in bodies)
        {
            body.linearVelocity = launch + Vector3.Cross(spin, body.worldCenterOfMass - pivot);
            body.angularVelocity = spin;
            body.WakeUp();
        }
    }

    protected override bool TryGetRecoveryPosition(out Vector3 position)
    {
        position = default;
        if (!ragdolled)
            return false;

        float groundReach = uprightCollider.height * Mathf.Abs(transform.lossyScale.y) * 0.26f;
        if (hips.linearVelocity.sqrMagnitude > SettleSpeed * SettleSpeed || hips.angularVelocity.sqrMagnitude > 1f ||
            (!FindGround(hips.worldCenterOfMass, groundReach, out Vector3 ground) &&
             (chest == null || !FindGround(chest.worldCenterOfMass, groundReach, out ground))))
        {
            return false;
        }

        float soleOffset = (uprightCollider.center.y - uprightCollider.height * 0.5f) * Mathf.Abs(transform.lossyScale.y);
        position = ground - Vector3.up * soleOffset;
        return true;
    }

    private bool FindGround(Vector3 origin, float distance, out Vector3 point)
    {
        int count;
        while ((count = Physics.RaycastNonAlloc(origin, Vector3.down, groundHits, distance,
                   Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) == groundHits.Length)
            groundHits = new RaycastHit[groundHits.Length * 2];

        point = default;
        float closest = float.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = groundHits[i];
            if (hit.distance >= closest || hit.normal.y < 0.5f || hit.collider.transform.IsChildOf(transform))
                continue;
            closest = hit.distance;
            point = hit.point;
        }

        return closest < float.PositiveInfinity;
    }

    private bool CanStandAt(Vector3 destination)
    {
        Vector3 scale = transform.lossyScale;
        float radius = uprightCollider.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        float halfSpan = Mathf.Max(0f, uprightCollider.height * Mathf.Abs(scale.y) * 0.5f - radius);
        Vector3 center = destination + facing * Vector3.Scale(uprightCollider.center, scale);
        Vector3 endOffset = Vector3.up * halfSpan;
        int count;
        while ((count = Physics.OverlapCapsuleNonAlloc(center - endOffset, center + endOffset,
                   Mathf.Max(radius - Clearance, 0.01f), standHits, Physics.DefaultRaycastLayers,
                   QueryTriggerInteraction.Ignore)) == standHits.Length)
            standHits = new Collider[standHits.Length * 2];

        for (int i = 0; i < count; i++)
            if (standHits[i] != null && !standHits[i].transform.IsChildOf(transform))
                return false;
        return true;
    }

    protected override bool TryWakeUp()
    {
        if (wakingUp)
        {
            if (!actionPlaying)
            {
                wakingUp = false;
                return true;
            }
            if (actionFadingOut)
                return false;
            AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(actionLayer);
            if (state.fullPathHash != GettingUpState || state.normalizedTime < Mathf.Clamp(wakeUpEndTime, 0.1f, 1f) || animator.IsInTransition(actionLayer))
                return false;
            BeginActionExit();
            return false;
        }

        if (!TryGetRecoveryPosition(out Vector3 position))
            return false;
        float soleOffset = (uprightCollider.center.y - uprightCollider.height * 0.5f) * Mathf.Abs(transform.lossyScale.y);
        if (!RagdollPhysics.TryFindRecoveryPosition(transform, position, soleOffset, CanStandAt, out position))
            return false;
        BonePose[] fallenPose = CapturePose();
        SetRagdollActive(false);
        transform.SetPositionAndRotation(position, facing);
        // Preserve the fallen body's world pose while relocating the navigation root.
        foreach (BonePose pose in fallenPose)
            pose.RestoreWorld();
        BonePose[] recoveryPose = CapturePose();
        foreach (BonePose pose in uprightPose)
            pose.Restore();

        uprightCollider.enabled = true;
        if (restoreAnimator)
            animator.Rebind();
        animator.enabled = restoreAnimator;
        ragdolled = false;
        SetAnimationBool("IsGrounded", true);
        SetAnimationFloat("MoveSpeed", 0f);
        SetAnimationInteger("CurrentGait", 0);
        SetAnimationBool("IsStopped", true);
        movementDuration = 0f;
        if (!restoreAnimator || actionLayer < 0 || !animator.HasState(actionLayer, GettingUpState))
            return true;

        wakingUp = true;
        PlayAction(GettingUpState, wakeUpTransitionTime, recoveryPose);
        return false;
    }

    protected override void EnterDead()
    {
        wakingUp = false;
        EndAction();
        EnableRagdoll();
        EnemyDeathEffects deathEffects = GetComponent<EnemyDeathEffects>();
        if (deathEffects != null)
            deathEffects.Explode(bodies, hips.worldCenterOfMass);
    }

    private void SetRagdollActive(bool active)
    {
        ClearCollisionSounds();
        foreach (Rigidbody body in bodies)
        {
            if (!active && !body.isKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
            RagdollPhysics.SetActive(body, active);
        }
        foreach (Collider collider in ragdollColliders)
            collider.enabled = active;

        if (active)
        {
            // Adjacent body parts can start overlapped as the model leaves its standing pose.
            for (int i = 0; i < ragdollColliders.Length; i++)
                for (int j = i + 1; j < ragdollColliders.Length; j++)
                    Physics.IgnoreCollision(ragdollColliders[i], ragdollColliders[j]);
        }
    }

    private Rigidbody GetBoneBody(HumanBodyBones bone)
    {
        Transform boneTransform = animator.GetBoneTransform(bone);
        return boneTransform != null ? boneTransform.GetComponent<Rigidbody>() : null;
    }

    private readonly struct BonePose
    {
        private readonly Transform bone;
        private readonly Vector3 position;
        private readonly Quaternion rotation;
        private readonly Vector3 worldPosition;
        private readonly Quaternion worldRotation;

        public BonePose(Transform bone)
        {
            this.bone = bone;
            position = bone.localPosition;
            rotation = bone.localRotation;
            worldPosition = bone.position;
            worldRotation = bone.rotation;
        }

        public void Restore()
        {
            bone.SetLocalPositionAndRotation(position, rotation);
        }

        public void RestoreWorld()
        {
            bone.SetPositionAndRotation(worldPosition, worldRotation);
        }

        public void BlendToCurrent(float blend)
        {
            bone.SetLocalPositionAndRotation(Vector3.Lerp(position, bone.localPosition, blend),
                Quaternion.Slerp(rotation, bone.localRotation, blend));
        }
    }
}
