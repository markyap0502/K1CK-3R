using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(Rigidbody))]
public sealed class EnemyRagdollImpactRelay : MonoBehaviour
{
    [SerializeField, HideInInspector] private EnemyStateMachine enemy;

    public void Initialize(EnemyStateMachine owner)
    {
        enemy = owner;
    }

    private void Awake()
    {
        if (enemy == null)
            enemy = GetComponentInParent<EnemyStateMachine>();
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (isActiveAndEnabled && enemy != null)
        {
            enemy.RegisterSoundContact(gameObject, collision.collider);
            enemy.HandleRagdollImpact(gameObject, collision);
        }
    }

    private void OnCollisionExit(Collision collision)
    {
        if (enemy != null) enemy.UnregisterSoundContact(gameObject, collision.collider);
    }
}
