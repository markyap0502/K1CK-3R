using UnityEngine;

[DisallowMultipleComponent]
public sealed class EnemyDeathEffects : RagdollDeathEffects
{
    protected override bool DetachHeadOnly => true;
    protected override EnemyPool ExplosionPool => GetComponent<EnemyGrunt>()?.PoolOwner ?? base.ExplosionPool;

    protected override void OnLifetimeExpired()
    {
        EnemyGrunt enemy = GetComponent<EnemyGrunt>();
        if (enemy != null && enemy.PoolOwner != null)
            enemy.ReturnToPool();
        else
            Destroy(gameObject);
    }
}
