using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Kicker.Pvp
{
    [RequireComponent(typeof(Rigidbody), typeof(NetworkObject))]
    public sealed class PvpProp : NetworkBehaviour, IKickHitReceiver
    {
        [SerializeField] private float damage = 30f, wallBounce = 0.5f, minimumDamageSpeed = 2.5f;
        [SerializeField] private AudioSource collisionAudio;
        [SerializeField] private AudioClip collisionSound;
        private Rigidbody body;
        private readonly Dictionary<PvpFighter, float> nextDamage = new();
        private Vector3 incoming;
        private float floorAt = -100f, motionUntil, settleTime;
        private void Awake() => body = GetComponent<Rigidbody>();
        public override void OnNetworkSpawn()
        {
            body.isKinematic = !IsServer;
            body.interpolation = IsServer ? RigidbodyInterpolation.Interpolate : RigidbodyInterpolation.None;
            if (IsServer) body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        }
        private void FixedUpdate()
        {
            if (!IsSpawned || !IsServer) return;
            incoming = body.isKinematic ? Vector3.zero : body.linearVelocity;
            if (transform.position.y < -2.5f) { NetworkObject.Despawn(); return; }
            if (body.isKinematic)
            {
                var shape = GetComponent<Collider>();
                float reach = shape != null ? shape.bounds.extents.y + 0.2f : 1f;
                if (!Physics.Raycast(body.worldCenterOfMass, Vector3.down, reach, ~0, QueryTriggerInteraction.Ignore)) Activate();
                else return;
            }
            if (Time.time - floorAt < 0.1f && incoming.sqrMagnitude < 0.1f && Time.time >= motionUntil)
            {
                settleTime += Time.fixedDeltaTime;
                if (settleTime > 0.3f) { body.linearVelocity = Vector3.zero; body.angularVelocity = Vector3.zero; body.collisionDetectionMode = CollisionDetectionMode.Discrete; body.isKinematic = true; }
            }
            else settleTime = 0f;
        }
        public void OnKicked(GameObject attacker, KickType type, float power = 5f)
        {
            if (!IsServer || PvpMatch.Instance == null || !PvpMatch.Instance.IsCombat || Time.time - floorAt > 0.15f) return;
            var fighter = attacker.GetComponent<PvpFighter>();
            if (fighter == null || fighter.IsDead || fighter.IsKnockedBack) return;
            Activate();
            Vector3 direction = Vector3.ProjectOnPlane(transform.position - attacker.transform.position, Vector3.up).normalized;
            if (direction.sqrMagnitude < 0.01f) direction = attacker.transform.forward;
            body.linearVelocity = direction * Mathf.Clamp(6f + power, 8f, 30f) + Vector3.up * 1.5f;
            body.angularVelocity = Vector3.Cross(Vector3.up, direction) * 5f;
        }
        public void Explosion(Vector3 position, float power, float radius)
        {
            if (!IsServer || (body.worldCenterOfMass - position).sqrMagnitude > radius * radius) return;
            Activate(); body.AddExplosionForce(power, position, radius, 0.35f, ForceMode.VelocityChange);
        }
        public void ReceiveFighterImpact(PvpFighter fighter)
        {
            if (!IsSpawned || !IsServer || !body.isKinematic || fighter == null || !fighter.IsKnockedBack || fighter.KnockbackVelocity.sqrMagnitude < 16f) return;
            Activate(); body.linearVelocity = fighter.KnockbackVelocity * 0.65f;
        }
        private void Activate() { body.isKinematic = false; body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic; body.WakeUp(); motionUntil = Time.time + 0.25f; }
        private void OnCollisionStay(Collision collision) => RecordGround(collision);
        private void RecordGround(Collision collision)
        {
            if (!IsServer) return;
            foreach (var contact in collision.contacts) if (contact.normal.y > 0.55f) floorAt = Time.time;
        }
        private void OnCollisionEnter(Collision collision)
        {
            if (!IsSpawned || !IsServer) return;
            RecordGround(collision);
            var fighter = collision.collider.GetComponentInParent<PvpFighter>();
            if (fighter != null)
            {
                ReceiveFighterImpact(fighter);
                if (incoming.magnitude >= minimumDamageSpeed && (!nextDamage.TryGetValue(fighter, out float next) || Time.time >= next))
                {
                    nextDamage[fighter] = Time.time + 0.5f;
                    if (fighter.ReceivePropImpact(gameObject, null, damage, incoming, Mathf.Clamp(incoming.magnitude * 0.75f, 6f, 18f)))
                        CollisionSoundRpc();
                }
                // Characters receive the knockback; the prop has no character restitution.
                return;
            }
            if (collision.contactCount > 0)
            {
                Vector3 normal = collision.GetContact(0).normal;
                float into = Vector3.Dot(incoming, normal);
                if (Mathf.Abs(normal.y) < 0.5f && into < -1f)
                { body.linearVelocity = incoming - normal * ((1f + wallBounce) * into); CollisionSoundRpc(); }
            }
        }
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void CollisionSoundRpc() { if (collisionAudio != null && collisionSound != null) collisionAudio.PlayOneShot(collisionSound); }
    }
}
