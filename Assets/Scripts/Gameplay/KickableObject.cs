using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

[RequireComponent(typeof(Rigidbody))]
[DisallowMultipleComponent]
public sealed class KickableObject : MonoBehaviour, IKickHitReceiver
{
    public event System.Action Kicked;
    [Header("Kick Requirements")]
    [SerializeField] private bool requireFlyingKick;
    [SerializeField, Min(0f), Tooltip("Minimum kickPower needed to launch (standing = 4, flying = 5+).")]
    private float minPowerToLaunch = 1f;
    [SerializeField, Tooltip("Allow kicking this object again after it has already been launched.")]
    private bool allowSubsequentKicks = true;
    [SerializeField, Min(0f)] private float subsequentKickMultiplier = 1f;

    [Header("Launch Physics")]
    [SerializeField, Tooltip("Apply direct velocity changes so launch strength is consistent regardless of Rigidbody mass.")]
    private bool ignoreMass = true;
    [SerializeField, Min(0f), Tooltip("Base launch speed (m/s when Ignore Mass is enabled, or impulse N·s when disabled).")]
    private float baseLaunchSpeed = 10f;
    [SerializeField, Min(0f), Tooltip("Additional launch speed gained per point of kickPower.")]
    private float powerMultiplier = 2.5f;
    [SerializeField, Min(0f), Tooltip("Maximum launch speed cap to prevent tunneling through thin walls.")]
    private float maxLaunchSpeed = 55f;
    [SerializeField, Range(0f, 1f), Tooltip("Upward angle bias so doors and props clear floor/frame friction on impact.")]
    private float upwardLift = 0.35f;

    [Header("Spin & Tumble")]
    [SerializeField, Min(0f), Tooltip("Base rotational velocity (rad/s when Ignore Mass is enabled).")]
    private float baseSpin = 10f;
    [SerializeField, Min(0f), Tooltip("Additional rotational velocity per point of kickPower.")]
    private float spinPowerMultiplier = 1.5f;
    [SerializeField, Range(0f, 1f), Tooltip("0 = clean end-over-end tumble, 1 = chaotic spin.")]
    private float randomSpin = 0.35f;

    [Header("Character Impacts")]
    [SerializeField, InspectorName("Enable Character Impacts")] private bool knockDownEnemiesOnHit = true;
    [SerializeField, Min(0f), InspectorName("Minimum Impact Speed"), Tooltip("Minimum object speed (m/s) required to damage or knock down a character.")]
    private float minEnemyImpactSpeed = 4f;
    [SerializeField, Min(0f), Tooltip("Converts impact speed into knockdown power passed to the enemy.")]
    private float impactPowerMultiplier = 0.75f;
    [SerializeField, Min(0f)] private float minKnockdownPower = 6f;
    [SerializeField, Min(0f)] private float maxKnockdownPower = 18f;

    [Header("Prop Impact Damage")]
    [SerializeField, Tooltip("Use a fixed prop damage value instead of the legacy flying-kick damage response.")]
    private bool usePropImpactDamage;
    [SerializeField, Min(0f)] private float propImpactDamage = 30f;
    [SerializeField, Min(0.05f)] private float characterImpactCooldown = 0.5f;

    [Header("Attachment & Collider Setup")]
    [SerializeField, Tooltip("Keep frozen in place until kicked (useful for doors, signs, and mounted panels).")]
    private bool startKinematic = true;
    [SerializeField] private bool unparentOnLaunch;
    [SerializeField] private bool destroyJointsOnLaunch = true;
    [SerializeField, Tooltip("Force non-trigger colliders to stay enabled and convert MeshColliders to convex on launch.")]
    private bool enforceDynamicColliders = true;
    [SerializeField] private bool overrideMassOnLaunch;
    [SerializeField, Min(0.1f)] private float launchedMass = 10f;
    [SerializeField] private bool useContinuousCollision = true;
    [SerializeField, Tooltip("Scripts or Animators to disable on first launch (e.g., door open/close controllers).")]
    private Behaviour[] disableOnLaunch;

    [Header("Events")]
    [SerializeField] private UnityEvent onFirstLaunched;
    [SerializeField] private UnityEvent onKicked;

    private Rigidbody rb;
    private bool hasLaunched;
    private Vector3 preCollisionVelocity;
    private readonly HashSet<EnemyStateMachine> knockedEnemies = new();
    private readonly Dictionary<Component, float> nextCharacterImpact = new();
    private GameObject lastKicker;

    public bool HasLaunched => hasLaunched;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        if (startKinematic)
            rb.isKinematic = true;
    }

    private void FixedUpdate()
    {
        preCollisionVelocity = rb.isKinematic ? Vector3.zero : rb.linearVelocity;
    }

    public void OnKicked(GameObject kicker, KickType kickType, float kickPower)
    {
        bool isFirstKick = !hasLaunched;
        if (isFirstKick)
        {
            if (requireFlyingKick && kickType != KickType.Flying)
                return;

            if (kickPower < minPowerToLaunch)
                return;

            DetachAndActivate();
        }
        else if (!allowSubsequentKicks)
        {
            return;
        }

        knockedEnemies.Clear();
        nextCharacterImpact.Clear();
        lastKicker = kicker;
        float scale = isFirstKick ? 1f : subsequentKickMultiplier;
        ApplyKickForce(kicker, kickPower, scale);
        preCollisionVelocity = rb.linearVelocity;
        onKicked?.Invoke();
        Kicked?.Invoke();
    }

    public void ResetKickState()
    {
        hasLaunched = false;
        preCollisionVelocity = Vector3.zero;
        knockedEnemies.Clear();
        nextCharacterImpact.Clear();
        lastKicker = null;
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (!isActiveAndEnabled || !knockDownEnemiesOnHit || rb.isKinematic)
            return;

        if (usePropImpactDamage)
        {
            TryPropImpact(collision.collider, Mathf.Max(preCollisionVelocity.magnitude, rb.linearVelocity.magnitude));
        }
        else if (hasLaunched)
            TryKnockDownEnemy(collision.collider, Mathf.Max(preCollisionVelocity.magnitude, collision.relativeVelocity.magnitude));
    }

    private void OnTriggerEnter(Collider other)
    {
        if (!isActiveAndEnabled || !knockDownEnemiesOnHit || rb.isKinematic)
            return;

        float impactSpeed = Mathf.Max(preCollisionVelocity.magnitude, rb.linearVelocity.magnitude);
        if (usePropImpactDamage) TryPropImpact(other, impactSpeed);
        else if (hasLaunched) TryKnockDownEnemy(other, impactSpeed);
    }

    private void OnTriggerStay(Collider other)
    {
        if (isActiveAndEnabled && usePropImpactDamage && knockDownEnemiesOnHit && !rb.isKinematic)
            TryPropImpact(other, Mathf.Max(preCollisionVelocity.magnitude, rb.linearVelocity.magnitude));
    }

    private void TryPropImpact(Collider contact, float impactSpeed)
    {
        if (contact == null || impactSpeed < minEnemyImpactSpeed) return;
        IPropImpactReceiver receiver = contact.GetComponentInParent<IPropImpactReceiver>();
        if (receiver is not Component target || receiver is Behaviour { isActiveAndEnabled: false }) return;
        if (nextCharacterImpact.TryGetValue(target, out float nextTime) && Time.time < nextTime) return;

        float power = Mathf.Clamp(impactSpeed * impactPowerMultiplier, minKnockdownPower, maxKnockdownPower);
        Vector3 velocity = preCollisionVelocity.sqrMagnitude > 0.01f ? preCollisionVelocity : rb.linearVelocity;
        // Do not hit a character behind a prop which is already travelling away from them.
        if (Vector3.Dot(velocity, contact.bounds.center - rb.worldCenterOfMass) <= 0f) return;
        Vector3 hitPoint = contact.bounds.center;
        // Reserve this hit before damage can end the round and return this prop to its pool.
        nextCharacterImpact[target] = Time.time + characterImpactCooldown;
        if (receiver.ReceivePropImpact(gameObject, lastKicker, propImpactDamage, velocity, power))
            target.GetComponent<CharacterAudio>()?.PlayCollisionDamage(hitPoint);
    }

    private void TryKnockDownEnemy(Collider hitCollider, float impactSpeed)
    {
        if (hitCollider == null || impactSpeed < minEnemyImpactSpeed)
            return;

        EnemyStateMachine enemy = hitCollider.GetComponentInParent<EnemyStateMachine>();
        if (enemy == null || !enemy.isActiveAndEnabled || !knockedEnemies.Add(enemy))
            return;

        if (enemy is IKickHitReceiver receiver)
        {
            float power = Mathf.Clamp(impactSpeed * impactPowerMultiplier, minKnockdownPower, maxKnockdownPower);
            receiver.OnKicked(gameObject, KickType.Flying, power);
        }
    }

    private void DetachAndActivate()
    {
        hasLaunched = true;

        if (unparentOnLaunch)
            transform.SetParent(null, true);

        if (disableOnLaunch != null)
        {
            for (int i = 0; i < disableOnLaunch.Length; i++)
            {
                if (disableOnLaunch[i] != null)
                    disableOnLaunch[i].enabled = false;
            }
        }

        if (destroyJointsOnLaunch)
        {
            Joint[] joints = GetComponents<Joint>();
            for (int i = 0; i < joints.Length; i++)
                Destroy(joints[i]);
        }

        if (enforceDynamicColliders)
            PrepareCollidersForDynamicBody();

        rb.isKinematic = false;

        if (overrideMassOnLaunch)
            rb.mass = launchedMass;

        rb.ResetCenterOfMass();
        rb.ResetInertiaTensor();

        if (useContinuousCollision)
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

        rb.WakeUp();
        onFirstLaunched?.Invoke();
    }

    private void PrepareCollidersForDynamicBody()
    {
        MeshCollider[] meshColliders = GetComponentsInChildren<MeshCollider>(true);
        for (int i = 0; i < meshColliders.Length; i++)
        {
            MeshCollider mc = meshColliders[i];
            if (mc != null && !mc.convex)
                mc.convex = true;
        }

        Collider[] colliders = GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
        {
            Collider col = colliders[i];
            if (col != null && !col.isTrigger)
                col.enabled = true;
        }
    }

    private void ApplyKickForce(GameObject kicker, float kickPower, float scale)
    {
        ForceMode mode = ignoreMass ? ForceMode.VelocityChange : ForceMode.Impulse;

        Vector3 direction = ResolveLaunchDirection(kicker);
        Vector3 launchDir = (direction + Vector3.up * upwardLift).normalized;
        float speed = Mathf.Min(maxLaunchSpeed, (baseLaunchSpeed + kickPower * powerMultiplier) * scale);

        rb.AddForce(launchDir * speed, mode);

        float spinSpeed = (baseSpin + kickPower * spinPowerMultiplier) * scale;
        if (spinSpeed > 0f)
        {
            Vector3 tumbleAxis = Vector3.Cross(Vector3.up, direction);
            if (randomSpin > 0f)
                tumbleAxis += Random.insideUnitSphere * randomSpin;

            if (tumbleAxis.sqrMagnitude > 0.0001f)
                rb.AddTorque(tumbleAxis.normalized * spinSpeed, mode);
        }
    }

    private Vector3 ResolveLaunchDirection(GameObject kicker)
    {
        if (kicker != null)
        {
            Vector3 forward = Vector3.ProjectOnPlane(kicker.transform.forward, Vector3.up);
            if (forward.sqrMagnitude >= 0.001f)
                return forward.normalized;

            Vector3 fromKicker = Vector3.ProjectOnPlane(rb.worldCenterOfMass - kicker.transform.position, Vector3.up);
            if (fromKicker.sqrMagnitude >= 0.001f)
                return fromKicker.normalized;
        }

        Vector3 fallback = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
        return fallback.sqrMagnitude >= 0.001f ? fallback.normalized : Vector3.forward;
    }
}
