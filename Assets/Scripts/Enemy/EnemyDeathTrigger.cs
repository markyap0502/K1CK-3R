using UnityEngine;

[DisallowMultipleComponent]
public sealed class EnemyDeathTrigger : MonoBehaviour
{
    public event System.Action<IDeathTriggerTarget> KillableContact;
    [SerializeField, Tooltip("Enable to kill only knocked-down characters. Disable for pitfalls and other lethal areas. Applies to players and enemies.")]
    private bool requireKnockedDown;

    private void Awake()
    {
        // A kinematic body lets trigger areas detect upright character colliders too.
        if (GetComponent<Rigidbody>() == null)
        {
            Rigidbody body = gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
        }
    }

    private void OnCollisionEnter(Collision collision)
    {
        EnemyStateMachine enemy = collision.collider.GetComponentInParent<EnemyStateMachine>();
        if (enemy != null && enemy.IsKnockedDown)
            for (int i = 0; i < collision.contactCount; i++)
            {
                ContactPoint contact = collision.GetContact(i);
                if (Mathf.Abs(contact.normal.y) > 0.45f) continue;
                enemy.PlayLethalWallCollision(contact.thisCollider, contact.point);
                break;
            }
        TryKill(collision.collider);
    }

    private void OnTriggerEnter(Collider other)
    {
        TryKill(other);
    }

    public void TryKill(Collider contact)
    {
        if (!isActiveAndEnabled || contact == null)
            return;

        IDeathTriggerTarget victim = contact.GetComponentInParent<IDeathTriggerTarget>();
        if (victim == null || victim.IsDead || victim is Behaviour { isActiveAndEnabled: false } ||
            (requireKnockedDown && !victim.IsKnockedDown))
            return;
        KillableContact?.Invoke(victim);
        victim.Die();
    }
}
