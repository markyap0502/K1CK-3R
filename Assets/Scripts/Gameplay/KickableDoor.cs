using UnityEngine;
using UnityEngine.Events;

[RequireComponent(typeof(Rigidbody))]
[DisallowMultipleComponent]
public sealed class KickableDoor : MonoBehaviour, IKickHitReceiver
{
    [Header("Launch Requirements")]
    [SerializeField] private bool requireFlyingKick;
    [SerializeField, Min(0f)] private float minPowerToLaunch = 1f;

    [Header("Launch Physics")]
    [SerializeField, Min(0f)] private float baseImpulse = 45f;
    [SerializeField, Min(0f)] private float powerMultiplier = 15f;
    [SerializeField, Range(0f, 1f)] private float upwardLift = 0.2f;
    [SerializeField, Min(0f)] private float spinTorque = 12f;
    [SerializeField, Min(0.1f)] private float launchedMass = 10f;

    [Header("Door Components")]
    [SerializeField] private bool startKinematic = true;
    [SerializeField] private bool destroyJointsOnLaunch = true;
    [SerializeField] private Behaviour[] disableOnLaunch;
    [SerializeField] private UnityEvent onDoorLaunched;

    private Rigidbody rb;
    private bool isLaunched;

    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        if (startKinematic)
            rb.isKinematic = true;
    }

    public void OnKicked(GameObject kicker, KickType kickType, float kickPower)
    {
        if (!isLaunched)
        {
            if (requireFlyingKick && kickType != KickType.Flying)
                return;

            if (kickPower < minPowerToLaunch)
                return;

            DetachDoor();
        }

        ApplyKickForce(kicker, kickPower);
    }

    private void DetachDoor()
    {
        isLaunched = true;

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

        rb.isKinematic = false;
        rb.mass = launchedMass;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

        onDoorLaunched?.Invoke();
    }

    private void ApplyKickForce(GameObject kicker, float kickPower)
    {
        Vector3 direction = kicker != null
            ? Vector3.ProjectOnPlane(kicker.transform.forward, Vector3.up).normalized
            : transform.forward;

        if (direction.sqrMagnitude < 0.001f && kicker != null)
            direction = Vector3.ProjectOnPlane(transform.position - kicker.transform.position, Vector3.up).normalized;

        Vector3 launchDir = (direction + Vector3.up * upwardLift).normalized;
        float impulse = baseImpulse + kickPower * powerMultiplier;

        rb.AddForce(launchDir * impulse, ForceMode.Impulse);

        Vector3 tumbleAxis = Vector3.Cross(Vector3.up, direction) + Random.insideUnitSphere * 0.5f;
        rb.AddTorque(tumbleAxis.normalized * (spinTorque * Mathf.Max(1f, kickPower * 0.2f)), ForceMode.Impulse);
    }
}