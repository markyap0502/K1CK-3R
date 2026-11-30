using UnityEngine;

public enum KickType
{
    Standing,
    Flying
}

/// <summary>Receives kick hits from a collider on this object or one of its children.</summary>
public interface IKickHitReceiver
{
    void OnKicked(GameObject attacker, KickType kickType, float power = 5f);
}
