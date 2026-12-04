using UnityEngine;

namespace Kicker.Pvp
{
    public sealed class PvpReadyButton : MonoBehaviour, IKickHitReceiver
    {
        [SerializeField, Range(0, 1)] private int slot;
        public void OnKicked(GameObject attacker, KickType type, float power = 5f)
        {
            var fighter = attacker != null ? attacker.GetComponent<PvpFighter>() : null;
            if (fighter != null && fighter.IsServer && fighter.Slot.Value == slot && PvpMatch.Instance != null)
                PvpMatch.Instance.Ready(fighter, slot);
        }
    }
}
