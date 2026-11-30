using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(PlayerRagdoll), typeof(EnemyHealthTint))]
public sealed class PlayerHealth : MonoBehaviour, IPropImpactReceiver
{
    [SerializeField, Min(1f)] private float maximumHealth = 100f;

    public float CurrentHealth { get; private set; }
    public float MaximumHealth => maximumHealth;

    private PlayerRagdoll ragdoll;
    private EnemyHealthTint tint;

    private void Awake()
    {
        ragdoll = GetComponent<PlayerRagdoll>();
        // The existing palette tint also supports the player's Synty materials.
        tint = GetComponent<EnemyHealthTint>();
        RestoreHealth();
    }

    public bool TakePunch(float damage, Vector3 launchVelocity)
    {
        return TakeImpact(damage, launchVelocity, false);
    }

    private bool TakeImpact(float damage, Vector3 launchVelocity, bool propImpact)
    {
        if (damage <= 0f || ragdoll.IsDead || (!propImpact && ragdoll.IsKnockedDown) || !ragdoll.isActiveAndEnabled)
            return false;

        CurrentHealth = Mathf.Max(0f, CurrentHealth - damage);
        tint.ApplyHealth(CurrentHealth / maximumHealth);
        if (CurrentHealth <= 0f)
            ragdoll.Die();
        else if (propImpact)
            ragdoll.KnockDownFromProp(launchVelocity);
        else
            ragdoll.KnockDown(launchVelocity);
        return true;
    }

    public void RestoreHealth()
    {
        CurrentHealth = maximumHealth;
        tint.ApplyHealth(1f);
    }

    public bool ReceivePropImpact(GameObject projectile, GameObject kicker, float damage, Vector3 velocity, float knockdownPower)
    {
        Vector3 direction = Vector3.ProjectOnPlane(velocity, Vector3.up);
        if (direction.sqrMagnitude < 0.001f)
            direction = projectile != null ? transform.position - projectile.transform.position : -transform.forward;
        direction = Vector3.ProjectOnPlane(direction, Vector3.up).normalized;
        if (direction.sqrMagnitude < 0.001f) direction = -transform.forward;
        return TakeImpact(damage, direction * knockdownPower + Vector3.up * (knockdownPower * 0.35f), true);
    }

    internal void MarkDead()
    {
        CurrentHealth = 0f;
        tint.ApplyHealth(0f);
    }
}
