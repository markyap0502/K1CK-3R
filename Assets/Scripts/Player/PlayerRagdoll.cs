using System;
using System.Linq;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(PlayerController), typeof(CharacterController))]
[RequireComponent(typeof(RagdollDeathEffects))]
public sealed class PlayerRagdoll : MonoBehaviour, IKickHitReceiver, IDeathTriggerTarget
{
    public static event Action<PlayerRagdoll, bool> KnockdownChanged;
    public event Action<PlayerRagdoll> Died;
    [SerializeField, Min(0f)] private float recoveryDelay = 0.5f;
    [SerializeField, Min(0.1f)] private float getUpAnimationSpeed = 1.6f;
    [SerializeField, Min(0f)] private float respawnDelay = 3f;

    private const string RecoveryLayer = "Recovery";
    private static readonly int GettingUpState = Animator.StringToHash("Recovery.Getting Up");
    private static readonly int RecoveryReadyState = Animator.StringToHash("Recovery.Ready");

    private Animator animator;
    private PlayerController movement;
    private PlayerKick kick;
    private CharacterController controller;
    private Rigidbody hips;
    private Rigidbody chest;
    private Rigidbody head;
    private RagdollDeathEffects deathEffects;
    private PlayerHealth health;
    private Vector3 startingPosition;
    private Quaternion startingRotation;
    private float respawnAt;
    private Rigidbody[] bodies;
    private Collider[] colliders;
    private Transform[] bones;
    private Vector3[] bonePositions;
    private Quaternion[] boneRotations;
    private Quaternion facing;
    private float standingHipHeight;
    private float groundedTime;
    private bool restoreMovement;
    private bool restoreKick;
    private bool restoreAnimator;
    private bool restoreController;
    private AnimatorCullingMode restoreCullingMode;
    private float restoreAnimatorSpeed;
    private int recoveryLayer;
    private RaycastHit[] groundHits = new RaycastHit[8];
    private Collider[] standingHits = new Collider[8];

    public bool IsKnockedDown { get; private set; }
    public bool IsGettingUp { get; private set; }
    public bool IsDead { get; private set; }
    public int RespawnVersion { get; private set; }
    public bool AutomaticRespawn { get; set; } = true;
    public float RespawnDelay => respawnDelay;
    public Transform DeathCameraTarget { get; private set; }
    public Vector3 DeathPosition { get; private set; }
    public Vector3 DeathFocusPosition
    {
        get
        {
            if (DeathCameraTarget == null)
                return head != null ? head.worldCenterOfMass : transform.position;
            Collider shape = DeathCameraTarget.GetComponent<Collider>();
            return shape != null ? shape.bounds.center : DeathCameraTarget.position;
        }
    }
    public Vector3 FollowPosition => IsKnockedDown && !IsGettingUp && hips != null
        ? hips.position - Vector3.up * standingHipHeight : transform.position;

    private void Awake()
    {
        movement = GetComponent<PlayerController>();
        kick = GetComponent<PlayerKick>();
        controller = GetComponent<CharacterController>();
        deathEffects = GetComponent<RagdollDeathEffects>();
        health = GetComponent<PlayerHealth>();
        startingPosition = transform.position;
        startingRotation = transform.rotation;
        animator = GetComponentInChildren<Animator>();
        if (animator == null || animator.avatar == null || !animator.avatar.isValid || !animator.isHuman)
        {
            enabled = false;
            return;
        }

        // Physics can launch the skeleton far outside the imported standing-pose bounds
        // while the character root stays behind. Recompute skin bounds even when those
        // old bounds leave the camera, and never cull the player's recovery animation.
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        foreach (SkinnedMeshRenderer skin in animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            skin.updateWhenOffscreen = true;

        hips = GetBody(HumanBodyBones.Hips);
        head = GetBody(HumanBodyBones.Head);
        chest = GetBody(HumanBodyBones.UpperChest) ?? GetBody(HumanBodyBones.Chest);
        // Death effects prewarm detached copies under this root. Only drive skeleton bodies here.
        bodies = animator.GetComponentsInChildren<Rigidbody>(true)
            .Where(body => body.transform != transform && body.GetComponent<EnemyDebrisMesh>() == null).ToArray();
        if (hips == null || bodies.Length == 0)
        {
            enabled = false;
            return;
        }
        RagdollPhysics.Configure(bodies);

        colliders = animator.GetComponentsInChildren<Collider>(true)
            .Where(collider => Array.IndexOf(bodies, collider.GetComponentInParent<Rigidbody>(true)) >= 0).ToArray();
        bones = animator.GetComponentsInChildren<Transform>(true)
            .Where(bone => bone != transform && bone.GetComponent<EnemyDebrisMesh>() == null).ToArray();
        bonePositions = bones.Select(bone => bone.localPosition).ToArray();
        boneRotations = bones.Select(bone => bone.localRotation).ToArray();
        standingHipHeight = hips.position.y - transform.position.y;
        recoveryLayer = animator.GetLayerIndex(RecoveryLayer);
        SetRagdollActive(false);
    }

    public void KnockDown()
    {
        KnockDown(Vector3.zero);
    }

    public void KnockDown(Vector3 launchVelocity)
    {
        if (!isActiveAndEnabled || IsDead || IsKnockedDown || hips == null)
            return;

        facing = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
        restoreMovement = movement.enabled;
        restoreKick = kick != null && kick.enabled;
        restoreAnimator = animator.enabled;
        restoreController = controller.enabled;
        movement.enabled = false;
        if (kick != null)
            kick.enabled = false;
        animator.enabled = false;
        controller.enabled = false;
        Physics.SyncTransforms();
        SetRagdollActive(true);
        IsKnockedDown = true;
        groundedTime = 0f;

        Vector3 spin = Vector3.Cross(Vector3.up, launchVelocity.normalized) * 2.5f;
        foreach (Rigidbody body in bodies)
        {
            body.linearVelocity = launchVelocity;
            body.angularVelocity = spin;
            body.WakeUp();
        }
        KnockdownChanged?.Invoke(this, true);
    }

    public void KnockDownFromProp(Vector3 launchVelocity)
    {
        if (!isActiveAndEnabled || IsDead || hips == null) return;
        if (!IsKnockedDown)
        {
            KnockDown(launchVelocity);
            return;
        }
        if (IsGettingUp)
        {
            animator.cullingMode = restoreCullingMode;
            animator.speed = restoreAnimatorSpeed;
            if (recoveryLayer >= 0) animator.SetLayerWeight(recoveryLayer, 0f);
            animator.enabled = false;
            controller.enabled = false;
            IsGettingUp = false;
            Physics.SyncTransforms();
            SetRagdollActive(true);
        }
        groundedTime = 0f;
        foreach (Rigidbody body in bodies)
        {
            body.linearVelocity = launchVelocity;
            body.WakeUp();
        }
        KnockdownChanged?.Invoke(this, true);
    }

    public void OnKicked(GameObject attacker, KickType kickType, float power = 5f)
    {
        Vector3 direction = attacker != null ? transform.position - attacker.transform.position : -transform.forward;
        direction = Vector3.ProjectOnPlane(direction, Vector3.up);
        if (direction.sqrMagnitude < 0.0001f)
            direction = -transform.forward;
        float speed = kickType == KickType.Flying ? Mathf.Max(0f, power) : 1.5f;
        KnockDown(direction.normalized * speed + Vector3.up * (speed * 0.35f));
    }

    public void Die()
    {
        if (!isActiveAndEnabled || IsDead || hips == null)
            return;

        DeathPosition = hips.worldCenterOfMass;
        Vector3 velocity = controller.enabled ? controller.velocity : Vector3.zero;
        if (!IsKnockedDown)
        {
            restoreMovement = movement.enabled;
            restoreKick = kick != null && kick.enabled;
            restoreAnimator = animator.enabled;
            restoreController = controller.enabled;
        }
        bool wasRagdoll = IsKnockedDown && !IsGettingUp;
        if (IsGettingUp)
        {
            animator.cullingMode = restoreCullingMode;
            animator.speed = restoreAnimatorSpeed;
        }
        IsDead = true;
        IsKnockedDown = true;
        IsGettingUp = false;
        health?.MarkDead();
        movement.enabled = false;
        if (kick != null)
            kick.enabled = false;
        animator.enabled = false;
        controller.enabled = false;
        if (recoveryLayer >= 0)
            animator.SetLayerWeight(recoveryLayer, 0f);
        Physics.SyncTransforms();
        SetRagdollActive(true);
        if (!wasRagdoll)
            foreach (Rigidbody body in bodies)
                body.linearVelocity = velocity;

        deathEffects.Explode(bodies, hips.worldCenterOfMass, false);
        DeathCameraTarget = deathEffects.GetDetachedBody(head) ?? (head != null ? head.transform : hips.transform);
        respawnAt = Time.time + respawnDelay;
        KnockdownChanged?.Invoke(this, true);
        Died?.Invoke(this);
    }

    private void Update()
    {
        if (AutomaticRespawn && IsDead && Time.time >= respawnAt)
            RespawnAt(startingPosition, startingRotation);
    }

    public void RespawnAt(Vector3 position, Quaternion rotation)
    {
        if (!IsDead) return;
        controller.enabled = false;
        deathEffects.ResetForPool();
        SetRagdollActive(false);
        transform.SetPositionAndRotation(position, rotation);
        for (int i = 0; i < bones.Length; i++)
            bones[i].SetLocalPositionAndRotation(bonePositions[i], boneRotations[i]);
        animator.enabled = restoreAnimator;
        if (restoreAnimator)
            animator.Rebind();
        Physics.SyncTransforms();
        controller.enabled = restoreController;
        movement.ResetMotion();
        groundedTime = 0f;
        DeathCameraTarget = null;
        IsGettingUp = false;
        IsDead = false;
        health?.RestoreHealth();
        RespawnVersion++;
        RestoreControls();
    }

    private void OnControllerColliderHit(ControllerColliderHit hit)
    {
        if (IsDead)
            return;
        EnemyDeathTrigger trigger = hit.collider.GetComponentInParent<EnemyDeathTrigger>();
        if (trigger != null)
            trigger.TryKill(controller);
    }

    private void FixedUpdate()
    {
        if (IsDead || !IsKnockedDown || IsGettingUp)
            return;

        float reach = controller.height * Mathf.Abs(transform.lossyScale.y) * 0.35f;
        if (hips.linearVelocity.sqrMagnitude > 0.1225f || hips.angularVelocity.sqrMagnitude > 1f ||
            (!FindGround(hips.worldCenterOfMass, reach, out Vector3 ground) &&
             (chest == null || !FindGround(chest.worldCenterOfMass, reach, out ground))))
        {
            groundedTime = 0f;
            return;
        }

        groundedTime += Time.fixedDeltaTime;
        if (groundedTime < recoveryDelay)
            return;

        float bottom = (controller.center.y - controller.height * 0.5f - controller.skinWidth)
                       * Mathf.Abs(transform.lossyScale.y);
        Vector3 position = ground - Vector3.up * bottom;
        if (RagdollPhysics.TryFindRecoveryPosition(transform, position, bottom, CanStandAt, out position))
            BeginGettingUp(position);
    }

    private void LateUpdate()
    {
        if (IsDead || !IsGettingUp)
            return;

        // Read the evaluated state so controls remain locked through the final pose.
        AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(recoveryLayer);
        if (state.fullPathHash == GettingUpState && state.normalizedTime >= 1f &&
            !animator.IsInTransition(recoveryLayer))
            FinishGettingUp();
    }

    private bool FindGround(Vector3 origin, float reach, out Vector3 point)
    {
        int count;
        while ((count = Physics.RaycastNonAlloc(origin, Vector3.down, groundHits, reach,
                   Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) == groundHits.Length)
            groundHits = new RaycastHit[groundHits.Length * 2];

        point = default;
        float closest = float.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = groundHits[i];
            if (hit.collider.transform.IsChildOf(transform) || hit.normal.y < 0.5f || hit.distance >= closest)
                continue;
            closest = hit.distance;
            point = hit.point;
        }
        return closest < float.PositiveInfinity;
    }

    private bool CanStandAt(Vector3 position)
    {
        Vector3 scale = transform.lossyScale;
        float radius = controller.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        float height = Mathf.Max(controller.height * Mathf.Abs(scale.y), radius * 2f);
        Vector3 center = position + facing * Vector3.Scale(controller.center, scale);
        Vector3 offset = Vector3.up * (height * 0.5f - radius);
        float contactRadius = Mathf.Max(0.01f, radius + controller.skinWidth - 0.01f);
        int count;
        while ((count = Physics.OverlapCapsuleNonAlloc(center - offset, center + offset, contactRadius,
                   standingHits, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) == standingHits.Length)
            standingHits = new Collider[standingHits.Length * 2];

        for (int i = 0; i < count; i++)
            if (standingHits[i] != null && !standingHits[i].transform.IsChildOf(transform))
                return false;
        return true;
    }

    private void BeginGettingUp(Vector3 position)
    {
        SetRagdollActive(false);
        transform.SetPositionAndRotation(position, facing);
        for (int i = 0; i < bones.Length; i++)
            bones[i].SetLocalPositionAndRotation(bonePositions[i], boneRotations[i]);

        if (restoreAnimator)
            animator.Rebind();
        animator.enabled = restoreAnimator;
        Physics.SyncTransforms();
        controller.enabled = restoreController;
        movement.ResetMotion();

        if (!restoreAnimator || recoveryLayer < 0 || !animator.HasState(recoveryLayer, GettingUpState))
        {
            RestoreControls();
            return;
        }

        restoreCullingMode = animator.cullingMode;
        restoreAnimatorSpeed = animator.speed;
        animator.speed = restoreAnimatorSpeed * getUpAnimationSpeed;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        animator.SetLayerWeight(recoveryLayer, 1f);
        animator.Play(GettingUpState, recoveryLayer, 0f);
        animator.Update(0f);
        IsGettingUp = true;
    }

    private void FinishGettingUp()
    {
        animator.SetLayerWeight(recoveryLayer, 0f);
        animator.Play(RecoveryReadyState, recoveryLayer, 0f);
        animator.cullingMode = restoreCullingMode;
        animator.speed = restoreAnimatorSpeed;
        movement.ResetMotion();
        IsGettingUp = false;
        RestoreControls();
    }

    private void RestoreControls()
    {
        IsKnockedDown = false;
        movement.enabled = restoreMovement;
        if (kick != null)
            kick.enabled = restoreKick;
        KnockdownChanged?.Invoke(this, false);
    }

    private void SetRagdollActive(bool active)
    {
        foreach (Rigidbody body in bodies)
        {
            if (!active && !body.isKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
            RagdollPhysics.SetActive(body, active);
        }
        foreach (Collider collider in colliders)
            collider.enabled = active;

        if (active)
            for (int i = 0; i < colliders.Length; i++)
                for (int j = i + 1; j < colliders.Length; j++)
                    Physics.IgnoreCollision(colliders[i], colliders[j]);
    }

    private Rigidbody GetBody(HumanBodyBones bone)
    {
        Transform node = animator.GetBoneTransform(bone);
        return node != null ? node.GetComponent<Rigidbody>() : null;
    }
}
