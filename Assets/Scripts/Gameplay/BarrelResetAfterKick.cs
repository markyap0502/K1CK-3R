using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(KickableObject), typeof(Rigidbody))]
[DefaultExecutionOrder(10)]
public sealed class BarrelResetAfterKick : MonoBehaviour
{
    [SerializeField, Min(0f), Tooltip("Seconds after the most recent accepted kick before returning to the starting pose.")]
    private float resetDelay = 5f;

    private KickableObject kickable;
    private Rigidbody body;
    private Transform startingParent;
    private Vector3 startingPosition;
    private Quaternion startingRotation;
    private Vector3 startingScale;
    private bool startingKinematic;
    private bool startingCollisions;
    private float startingMass;
    private CollisionDetectionMode startingCollisionMode;
    private bool resetPending;
    private float resetAt;

    private void Awake()
    {
        kickable = GetComponent<KickableObject>();
        body = GetComponent<Rigidbody>();
        startingParent = transform.parent;
        startingPosition = transform.position;
        startingRotation = transform.rotation;
        startingScale = transform.localScale;
        // Run after KickableObject.Awake has applied its starting physics settings.
        startingKinematic = body.isKinematic;
        startingCollisions = body.detectCollisions;
        startingMass = body.mass;
        startingCollisionMode = body.collisionDetectionMode;
    }

    private void OnEnable()
    {
        if (kickable == null)
            kickable = GetComponent<KickableObject>();
        kickable.Kicked += ScheduleReset;
    }

    private void ScheduleReset()
    {
        resetAt = Time.time + resetDelay;
        resetPending = true;
    }

    private void Update()
    {
        if (resetPending && Time.time >= resetAt)
            ReturnToStart();
    }

    public void ReturnToStart()
    {
        resetPending = false;
        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }
        RigidbodyInterpolation interpolation = body.interpolation;
        body.interpolation = RigidbodyInterpolation.None;
        body.collisionDetectionMode = CollisionDetectionMode.Discrete;
        body.isKinematic = true;
        body.detectCollisions = false;
        transform.SetParent(startingParent, true);
        transform.localScale = startingScale;
        body.position = startingPosition;
        body.rotation = startingRotation;
        transform.SetPositionAndRotation(startingPosition, startingRotation);
        body.mass = startingMass;
        kickable.ResetKickState();
        body.isKinematic = startingKinematic;
        body.collisionDetectionMode = startingCollisionMode;
        body.detectCollisions = startingCollisions;
        Physics.SyncTransforms();
        body.interpolation = interpolation;
        if (!startingKinematic)
            body.Sleep();
    }

    private void OnDisable()
    {
        if (kickable != null)
            kickable.Kicked -= ScheduleReset;
    }
}
