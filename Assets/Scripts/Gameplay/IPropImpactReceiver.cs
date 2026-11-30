using UnityEngine;

public interface IPropImpactReceiver
{
    bool ReceivePropImpact(GameObject projectile, GameObject kicker, float damage, Vector3 velocity, float knockdownPower);
}
