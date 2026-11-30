using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(PlayerController))]
[DisallowMultipleComponent]
public sealed class PlayerKick : MonoBehaviour
{
    private const float EnterBlendTime = 0.08f;
    private const float ExitBlendTime = 0.18f;
    private const float EmptyMeterPower = 10f;
    private static readonly int StandingKickState = Animator.StringToHash("Kicks.Standing Kick");
    private static readonly int FlyingKickState = Animator.StringToHash("Kicks.Flying Kick");

    [SerializeField] private Animator animator;

    [Header("Kick Power")]
    [SerializeField, Min(0f), Tooltip("Power applied when performing a standing kick.")]
    private float standingKickPower = 4f;
    [SerializeField, Min(0f), Tooltip("Flying kick power before charging at maximum running speed.")]
    private float startingPower = 5f;
    [SerializeField, Min(0f), Tooltip("Power gained per second while grounded and moving at maximum running speed.")]
    private float powerGainPerSecond = 5f;
    [SerializeField, Min(0f), Tooltip("Tolerance below maximum running speed, in metres per second, to allow for movement precision.")]
    private float maximumSpeedTolerance = 0.1f;
    [SerializeField, Min(0f), Tooltip("Maximum flying kick power. Must be at least Starting Power.")]
    private float powerCap = 15f;

    [Header("Kick Damage")]
    [SerializeField, Tooltip("Flying kick damage at Starting Power and Power Cap. Standing kicks deal zero damage.")]
    private Vector2 flyingKickDamage = new Vector2(10f, 20f);

    [Header("Kick Hitbox")]
    [SerializeField, Min(0.01f)] private float hitRadius = 0.17f;
    [SerializeField] private LayerMask hitLayers = ~0;
    [SerializeField, Tooltip("Start and end of the hit window, as a fraction of the clip.")]
    private Vector2 standingHitWindow = new Vector2(0.22f, 0.39f);
    [SerializeField, Tooltip("Start and end of the hit window, as a fraction of the clip.")]
    private Vector2 flyingHitWindow = new Vector2(0.19f, 0.43f);

    private int activeState;
    private int kickLayer = -1;
    private float timeAwaitingState;
    private AnimatorCullingMode previousCullingMode;
    private Transform strikingFoot;
    private Vector2 activeHitWindow;
    private float previousKickTime;
    private Vector3 previousFootPosition;
    private Collider[] overlaps = new Collider[16];
    private readonly HashSet<IKickHitReceiver> targetsHit = new();
    private float chargedPower;
    private float activeKickPower;
    private CharacterAudio characterAudio;
    private bool swingSoundPlayed;
    private bool hitSoundPlayed;

    public bool IsKicking => activeState != 0;
    public bool IsFlyingKick => activeState == FlyingKickState;
    public float StandingKickPower => standingKickPower;
    public float FlyingKickPower => Mathf.Min(powerCap, startingPower + chargedPower);
    public float DisplayedFlyingKickPower => IsFlyingKick ? activeKickPower : FlyingKickPower;
    public float FlyingKickPowerFraction => powerCap > EmptyMeterPower ?
        Mathf.InverseLerp(EmptyMeterPower, powerCap, DisplayedFlyingKickPower) : 0f;

    public float GetKickDamage(KickType kickType, float power)
    {
        if (kickType == KickType.Standing)
            return 0f;
        float minimum = Mathf.Max(0f, flyingKickDamage.x);
        float maximum = Mathf.Max(minimum, flyingKickDamage.y);
        return Mathf.Lerp(minimum, maximum, Mathf.InverseLerp(startingPower, powerCap, power));
    }

    private void OnValidate()
    {
        standingKickPower = Mathf.Max(0f, standingKickPower);
        startingPower = Mathf.Max(0f, startingPower);
        powerGainPerSecond = Mathf.Max(0f, powerGainPerSecond);
        maximumSpeedTolerance = Mathf.Max(0f, maximumSpeedTolerance);
        powerCap = Mathf.Max(startingPower, powerCap);
    }

    private void Awake()
    {
        characterAudio = GetComponent<CharacterAudio>();
        if (animator == null)
            animator = GetComponentInChildren<Animator>();
        if (animator != null && animator.runtimeAnimatorController != null)
            kickLayer = animator.GetLayerIndex("Kicks");
    }

    internal bool TryStartKick(bool sprinting, bool grounded, bool clickConsumed)
    {
        Mouse mouse = Mouse.current;
        if (IsKicking || !grounded || clickConsumed || Cursor.lockState != CursorLockMode.Locked ||
            mouse == null || !mouse.leftButton.wasPressedThisFrame || Time.deltaTime <= 0f ||
            kickLayer < 0 || animator == null || !animator.isActiveAndEnabled)
            return false;

        bool flying = sprinting;
        int state = flying ? FlyingKickState : StandingKickState;
        if (!animator.HasState(kickLayer, state))
            return false;

        activeState = state;
        activeKickPower = flying ? FlyingKickPower : standingKickPower;
        chargedPower = 0f;
        timeAwaitingState = 0f;
        BeginHitbox(flying);
        animator.Play(state, kickLayer, 0f);
        animator.SetLayerWeight(kickLayer, Mathf.Clamp01(Time.deltaTime / EnterBlendTime));
        return true;
    }

    internal void UpdatePowerCharge(Vector3 velocity, float maximumSpeed, bool grounded)
    {
        if (IsKicking) return;
        float speed = Vector3.ProjectOnPlane(velocity, Vector3.up).magnitude;
        float threshold = Mathf.Max(0f, maximumSpeed - Mathf.Min(maximumSpeedTolerance, maximumSpeed * 0.05f));
        if (!grounded || maximumSpeed <= 0f || speed < threshold)
        {
            chargedPower = 0f;
            return;
        }
        chargedPower = Mathf.Min(Mathf.Max(0f, powerCap - startingPower),
            chargedPower + powerGainPerSecond * Time.deltaTime);
    }

    private void LateUpdate()
    {
        if (PauseMenuController.GameplayBlocked) return;
        if (!IsKicking)
            return;
        if (animator == null || !animator.isActiveAndEnabled)
        {
            EndKick();
            return;
        }

        AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(kickLayer);
        if (state.fullPathHash != activeState)
        {
            timeAwaitingState += Time.deltaTime;
            if (timeAwaitingState >= EnterBlendTime * 2f)
                EndKick();
            return;
        }

        if (!swingSoundPlayed && state.normalizedTime >= Mathf.Max(0f, activeHitWindow.x -
                (characterAudio != null ? characterAudio.SwingLead : 0.08f)))
        {
            swingSoundPlayed = true;
            characterAudio?.PlayKickSwing(IsFlyingKick ? KickType.Flying : KickType.Standing);
        }
        SampleHitbox(state.normalizedTime);
        if (!IsKicking)
            return;

        if (state.normalizedTime >= 1f)
        {
            EndKick();
            return;
        }

        float blendIn = state.normalizedTime * state.length / EnterBlendTime;
        float blendOut = (1f - state.normalizedTime) * state.length / ExitBlendTime;
        animator.SetLayerWeight(kickLayer, Mathf.Clamp(Mathf.Min(blendIn, blendOut), 0.01f, 1f));
    }

    private void OnDisable()
    {
        chargedPower = 0f;
        if (IsKicking)
            EndKick();
    }

    private void EndKick()
    {
        activeState = 0;
        strikingFoot = null;
        targetsHit.Clear();
        if (animator != null)
        {
            animator.cullingMode = previousCullingMode;
            animator.SetLayerWeight(kickLayer, 0f);
        }
    }

    private void BeginHitbox(bool flying)
    {
        swingSoundPlayed = false;
        hitSoundPlayed = false;
        strikingFoot = FindStrikingFoot(animator, flying);
        Vector2 window = flying ? flyingHitWindow : standingHitWindow;
        float start = Mathf.Clamp01(window.x);
        activeHitWindow = new Vector2(start, Mathf.Clamp(window.y, start, 1f));
        previousKickTime = 0f;
        if (strikingFoot != null)
            previousFootPosition = strikingFoot.position;

        previousCullingMode = animator.cullingMode;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
    }

    private void SampleHitbox(float kickTime)
    {
        if (strikingFoot == null)
            return;

        Vector3 footPosition = strikingFoot.position;
        if (kickTime >= activeHitWindow.x && previousKickTime <= activeHitWindow.y)
        {
            // Sweep between poses, using only the portion inside the strike window.
            float start = Mathf.InverseLerp(previousKickTime, kickTime, activeHitWindow.x);
            float end = Mathf.InverseLerp(previousKickTime, kickTime, activeHitWindow.y);
            Vector3 from = Vector3.Lerp(previousFootPosition, footPosition, start);
            Vector3 to = Vector3.Lerp(previousFootPosition, footPosition, end);
            ReportHits(from, to);
        }

        previousKickTime = kickTime;
        previousFootPosition = footPosition;
    }

    private void ReportHits(Vector3 from, Vector3 to)
    {
        int count;
        while (true)
        {
            count = (to - from).sqrMagnitude < 0.000001f
                ? Physics.OverlapSphereNonAlloc(to, hitRadius, overlaps, hitLayers, QueryTriggerInteraction.Collide)
                : Physics.OverlapCapsuleNonAlloc(from, to, hitRadius, overlaps, hitLayers, QueryTriggerInteraction.Collide);
            if (count < overlaps.Length)
                break;
            overlaps = new Collider[overlaps.Length * 2];
        }

        KickType kickType = IsFlyingKick ? KickType.Flying : KickType.Standing;
        float kickPower = activeKickPower;
        bool impact = false;
        for (int i = 0; i < count && IsKicking; i++)
        {
            Collider contact = overlaps[i];
            if (contact == null || contact.transform.IsChildOf(transform))
                continue;

            IKickHitReceiver target = contact.GetComponentInParent<IKickHitReceiver>();
            if (target == null || target is Behaviour { isActiveAndEnabled: false })
            {
                // Physical walls/props can make an impact sound; floor and area triggers cannot.
                if (target == null && !contact.isTrigger && contact.bounds.ClosestPoint(to).y > transform.position.y + 0.2f)
                    impact = true;
                continue;
            }

            if (target is EnemyStateMachine { IsDeploymentProtected: true })
                continue;

            if (targetsHit.Add(target))
            {
                impact = true;
                target.OnKicked(gameObject, kickType, kickPower);
            }
        }

        if (impact) PlayImpactSound(kickType);
        System.Array.Clear(overlaps, 0, count);
    }

    private void PlayImpactSound(KickType type)
    {
        if (hitSoundPlayed) return;
        hitSoundPlayed = true;
        characterAudio?.PlayKickHit(type);
    }

    private static Transform FindStrikingFoot(Animator rig, bool flying)
    {
        if (rig == null || rig.avatar == null || !rig.avatar.isValid || !rig.isHuman)
            return null;

        Transform toes = rig.GetBoneTransform(flying ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes);
        return toes != null ? toes : rig.GetBoneTransform(flying ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
    }

    private void OnDrawGizmosSelected()
    {
        Animator rig = animator != null ? animator : GetComponentInChildren<Animator>();
        Transform standingFoot = FindStrikingFoot(rig, false);
        Transform flyingFoot = FindStrikingFoot(rig, true);

        Color previousColor = Gizmos.color;
        Gizmos.color = Color.yellow;
        if (standingFoot != null)
            Gizmos.DrawWireSphere(standingFoot.position, hitRadius);
        if (flyingFoot != null)
            Gizmos.DrawWireSphere(flyingFoot.position, hitRadius);
        Gizmos.color = previousColor;
    }
}
