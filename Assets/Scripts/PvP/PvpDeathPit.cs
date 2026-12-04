using UnityEngine;

namespace Kicker.Pvp
{
    public sealed class PvpDeathPit : MonoBehaviour
    {
        private void OnTriggerEnter(Collider other) => Kill(other);
        private void OnTriggerStay(Collider other) => Kill(other);
        private void Kill(Collider shape)
        {
            var fighter = shape.GetComponentInParent<PvpFighter>();
            if (fighter != null && fighter.IsServer) fighter.Die();
        }
    }
}
