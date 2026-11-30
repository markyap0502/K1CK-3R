using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(Rigidbody), typeof(KickableObject))]
public sealed class PooledRoundObject : MonoBehaviour
{
    [Header("Allowed Movement")]
    [SerializeField, Min(0f)] private float minimumRagdollSpeed = 4f;
    [SerializeField, Range(0f, 1f)] private float ragdollVelocityTransfer = 0.65f;
    [SerializeField, Min(0f)] private float restingSpeed = 0.4f;
    [SerializeField, Min(0f)] private float restingAngularSpeed = 1f;
    [SerializeField, Min(0f)] private float settleDelay = 0.3f;

    [Header("Wall And Character Bounce")]
    [SerializeField, Range(0f, 1f)] private float impactBounce = 0.5f;

    private static readonly HashSet<PooledRoundObject> activeObjects = new();
    private Rigidbody body;
    private KickableObject kickable;
    private float recycleBelowY;
    private bool motionActivated;
    private float settledTime;
    private float lastGroundContact = float.NegativeInfinity;
    private Vector3 incomingVelocity;
    private Collider[] solidColliders;
    private RaycastHit[] supportHits = new RaycastHit[8];

    internal RoundObjectPool PoolOwner { get; set; }
    internal int PrefabIndex { get; set; }

    private void CacheComponents()
    {
        if (body == null) body = GetComponent<Rigidbody>();
        if (kickable == null) kickable = GetComponent<KickableObject>();
        if (solidColliders == null)
        {
            var solids = new List<Collider>();
            foreach (Collider shape in GetComponentsInChildren<Collider>(true))
                if (!shape.isTrigger) solids.Add(shape);
            solidColliders = solids.ToArray();
        }
    }

    private void Awake() => CacheComponents();
    private void OnEnable()
    {
        CacheComponents();
        activeObjects.Add(this);
        kickable.Kicked += ActivateMotion;
    }

    private void OnDisable()
    {
        activeObjects.Remove(this);
        if (kickable != null) kickable.Kicked -= ActivateMotion;
    }

    internal void BeginDrop(float minimumY)
    {
        CacheComponents();
        recycleBelowY = minimumY;
        motionActivated = false;
        settledTime = 0f;
        lastGroundContact = float.NegativeInfinity;
        incomingVelocity = Vector3.zero;
        kickable.ResetKickState();
        body.interpolation = RigidbodyInterpolation.None;
        body.position = transform.position;
        body.rotation = transform.rotation;
        body.isKinematic = false;
        body.useGravity = true;
        body.detectCollisions = true;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        body.WakeUp();
    }

    internal void PrepareForReturn()
    {
        CacheComponents();
        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }
        body.collisionDetectionMode = CollisionDetectionMode.Discrete;
        body.interpolation = RigidbodyInterpolation.None;
        body.isKinematic = true;
        motionActivated = false;
        settledTime = 0f;
        incomingVelocity = Vector3.zero;
        kickable.ResetKickState();
    }

    private void FixedUpdate()
    {
        if (PoolOwner != null && body.position.y < recycleBelowY)
        {
            PoolOwner.ReturnObject(this);
            return;
        }
        if (body.isKinematic)
        {
            // A missing support (for example an opened hatch) still allows natural falling.
            if (!HasSupport())
            {
                EnablePhysics();
                lastGroundContact = float.NegativeInfinity;
            }
            incomingVelocity = Vector3.zero;
            return;
        }
        incomingVelocity = body.linearVelocity;
        bool grounded = Time.fixedTime - lastGroundContact <= Time.fixedDeltaTime * 2.1f;
        if (grounded && body.linearVelocity.sqrMagnitude <= restingSpeed * restingSpeed &&
            body.angularVelocity.sqrMagnitude <= restingAngularSpeed * restingAngularSpeed)
        {
            settledTime += Time.fixedDeltaTime;
            if (settledTime >= settleDelay) LockAtRest();
        }
        else settledTime = 0f;
    }

    private void EnablePhysics()
    {
        body.isKinematic = false;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        body.useGravity = true;
        body.WakeUp();
    }

    private void ActivateMotion()
    {
        EnablePhysics();
        motionActivated = true;
        settledTime = 0f;
    }

    private void LockAtRest()
    {
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        body.collisionDetectionMode = CollisionDetectionMode.Discrete;
        body.isKinematic = true;
        motionActivated = false;
        settledTime = 0f;
        incomingVelocity = Vector3.zero;
        kickable.ResetKickState();
    }

    private bool HasSupport()
    {
        foreach (Collider shape in solidColliders)
        {
            if (shape == null || !shape.enabled) continue;
            Bounds bounds = shape.bounds;
            int count;
            while ((count = Physics.RaycastNonAlloc(bounds.center, Vector3.down, supportHits,
                       bounds.extents.y + 0.1f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) == supportHits.Length)
                supportHits = new RaycastHit[supportHits.Length * 2];
            for (int i = 0; i < count; i++)
                if (!supportHits[i].collider.transform.IsChildOf(transform) && supportHits[i].normal.y >= 0.5f &&
                    supportHits[i].collider.GetComponentInParent<IPropImpactReceiver>() == null)
                    return true;
        }
        return false;
    }

    private bool ActivateFromRagdoll(Collider other)
    {
        if (!body.isKinematic && motionActivated) return false;
        EnemyStateMachine enemy = other.GetComponentInParent<EnemyStateMachine>();
        if (enemy == null || !enemy.IsKnockedDown) return false;
        Vector3 velocity = enemy.KnockdownVelocity;
        if (velocity.sqrMagnitude < minimumRagdollSpeed * minimumRagdollSpeed) return false;
        if (Vector3.Dot(velocity, body.worldCenterOfMass - other.bounds.center) <= 0f) return false;
        ActivateMotion();
        body.linearVelocity = velocity * ragdollVelocityTransfer;
        incomingVelocity = body.linearVelocity;
        return true;
    }

    private void OnTriggerEnter(Collider other)
    {
        if (isActiveAndEnabled) ActivateFromRagdoll(other);
    }

    private void OnTriggerStay(Collider other)
    {
        if (isActiveAndEnabled) ActivateFromRagdoll(other);
    }

    private void OnCollisionEnter(Collision collision)
    {
        HandleContact(collision, true);
    }

    private void OnCollisionStay(Collision collision)
    {
        HandleContact(collision, false);
    }

    private void HandleContact(Collision collision, bool newContact)
    {
        if (!isActiveAndEnabled || ActivateFromRagdoll(collision.collider) || body.isKinematic) return;
        bool character = collision.collider.GetComponentInParent<IPropImpactReceiver>() != null;
        EnemyStateMachine contactedEnemy = character ? collision.collider.GetComponentInParent<EnemyStateMachine>() : null;
        PlayerRagdoll contactedPlayer = character ? collision.collider.GetComponentInParent<PlayerRagdoll>() : null;
        bool uprightCharacter = character && (contactedEnemy == null || !contactedEnemy.IsKnockedDown) &&
                                (contactedPlayer == null || !contactedPlayer.IsKnockedDown);
        bool otherProp = collision.collider.GetComponentInParent<PooledRoundObject>() != null;
        bool wall = !character && !otherProp && (collision.rigidbody == null || collision.rigidbody.isKinematic);
        Vector3 incoming = incomingVelocity;
        if (incoming.sqrMagnitude < 0.01f) incoming = collision.relativeVelocity;
        Vector3 bounceNormal = Vector3.zero;
        float closingSpeed = 0f;
        bool floor = false;
        for (int i = 0; i < collision.contactCount; i++)
        {
            Vector3 normal = collision.GetContact(i).normal;
            if (contactedEnemy != null && Vector3.Dot(incoming, normal) < 0f)
            {
                // Ragdoll materials can add restitution too. Transfer the hit to the enemy without rebounding the prop.
                float outward = Vector3.Dot(body.linearVelocity, normal);
                if (outward > 0f) body.linearVelocity -= normal * outward;
            }
            if (uprightCharacter)
            {
                float originalNormalSpeed = Vector3.Dot(incoming, normal);
                float pushedNormalSpeed = Vector3.Dot(body.linearVelocity, normal);
                // Walking into the back of an already moving prop must not add momentum.
                if (originalNormalSpeed >= 0f && pushedNormalSpeed > originalNormalSpeed)
                    body.linearVelocity -= normal * (pushedNormalSpeed - originalNormalSpeed);
            }
            if (!character && normal.y >= 0.5f)
            {
                floor = true;
                lastGroundContact = Time.fixedTime;
                // Cancel any upward restitution from the other surface's material.
                if (newContact && Vector3.Dot(incoming, normal) < -0.1f)
                {
                    float outward = Vector3.Dot(body.linearVelocity, normal);
                    if (outward > 0f) body.linearVelocity -= normal * outward;
                }
            }
            if (newContact && ((character && contactedEnemy == null) || (wall && Mathf.Abs(normal.y) < 0.5f)))
            {
                float closing = -Vector3.Dot(incoming, normal);
                if (closing > closingSpeed) { closingSpeed = closing; bounceNormal = normal; }
            }
        }
        if (floor && !motionActivated)
        {
            LockAtRest();
            return;
        }
        if (closingSpeed > 0.1f && impactBounce > 0f)
        {
            body.linearVelocity = Vector3.ProjectOnPlane(incoming, bounceNormal) + bounceNormal * (closingSpeed * impactBounce);
            incomingVelocity = body.linearVelocity;
        }
    }

    public static void ApplyDeathExplosion(Vector3 position, float force, float radius)
    {
        if (force <= 0f || radius <= 0f) return;
        foreach (PooledRoundObject prop in activeObjects)
        {
            if (prop == null || prop.body == null ||
                (prop.body.worldCenterOfMass - position).sqrMagnitude > radius * radius)
                continue;
            prop.ActivateMotion();
            prop.body.AddExplosionForce(force, position, radius, 0.35f, ForceMode.VelocityChange);
        }
    }
}
