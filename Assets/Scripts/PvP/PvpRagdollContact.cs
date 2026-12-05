using UnityEngine;

namespace Kicker.Pvp
{
    public sealed class PvpRagdollContact : MonoBehaviour
    {
        private PvpFighter owner;
        private Rigidbody body;
        private Vector3 incoming;
        public void Initialize(PvpFighter fighter, Rigidbody rigidbody) { owner = fighter; body = rigidbody; }
        private void FixedUpdate() { if (owner != null && owner.IsServer && !body.isKinematic) incoming = body.linearVelocity; }
        private void OnCollisionEnter(Collision collision)
        {
            RecordGround(collision);
            if (owner != null && owner.IsServer) owner.BodyImpact(collision.collider.GetComponentInParent<PvpFighter>(), incoming);
        }
        private void OnCollisionStay(Collision collision) => RecordGround(collision);
        private void RecordGround(Collision collision)
        {
            if (owner == null || !owner.IsServer || !owner.IsKnockedBack || collision.collider.GetComponentInParent<PvpFighter>() != null) return;
            foreach (var contact in collision.contacts)
                if (contact.normal.y > 0.5f) { owner.GroundContact(contact.point); return; }
        }
    }
}
