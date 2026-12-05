using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Kicker.Pvp
{
    public enum PvpFighterState : byte { Upright = 0, Knockback = 1, Dead = 3 }

    [RequireComponent(typeof(CharacterController), typeof(NetworkObject), typeof(NetworkTransform))]
    public sealed class PvpFighter : NetworkBehaviour, IKickHitReceiver, IDeathTriggerTarget, IPropImpactReceiver
    {
        [SerializeField] private float maximumHealth = 200f;
        [SerializeField] private float walkSpeed = 2.5f, sprintSpeed = 7f, acceleration = 18f, gravity = -20f, jumpHeight = 1.25f;
        [SerializeField] private float startingPower = 10f, powerCap = 20f, powerGain = 5f;
        [SerializeField] private float standingPower = 4f, hitRadius = 0.22f;
        [SerializeField] private float standingDuration = 1.2f, flyingDuration = 1.3f;
        [Header("PvP Ragdoll Launch")]
        [SerializeField, Min(0f)] private float standingKnockbackDistance = 1.5f;
        [SerializeField, Min(0f)] private float minimumFlyingKnockbackDistance = 3f, maximumFlyingKnockbackDistance = 6f;
        [SerializeField, Min(0f)] private float propKnockbackDistance = 4f;
        [SerializeField, Min(0.1f)] private float knockbackHeight = 0.65f;
        [SerializeField, Min(0f)] private float landingInvulnerabilityDuration = 0.5f;
        [SerializeField] private AudioSource footstepsSource, combatSource;
        [SerializeField] private AudioClip footsteps, standingSwing, flyingSwing, standingHit, flyingHit;

        public readonly NetworkVariable<int> Slot = new(-1);
        public readonly NetworkVariable<float> Health = new(200f);
        public readonly NetworkVariable<PvpFighterState> State = new();
        public readonly NetworkVariable<float> Speed = new();
        public readonly NetworkVariable<float> Power = new(10f);
        public readonly NetworkVariable<Vector3> DeathLocation = new();
        public readonly NetworkVariable<bool> Grounded = new(true);
        public readonly NetworkVariable<bool> Jumping = new();
        public readonly NetworkVariable<double> InvulnerableUntil = new();
        public readonly NetworkVariable<uint> RagdollEpoch = new();
        public static PvpFighter Local { get; private set; }
        public bool IsDead => State.Value == PvpFighterState.Dead;
        public bool IsKnockedBack => State.Value == PvpFighterState.Knockback;
        bool IDeathTriggerTarget.IsKnockedDown => IsKnockedBack;
        public bool IsInvulnerable => IsSpawned && NetworkManager.ServerTime.Time < InvulnerableUntil.Value;
        public bool CanReceiveKick => !IsDead && !IsInvulnerable &&
            (!IsKnockedBack || PvpMatch.Instance != null && PvpMatch.Instance.Phase.Value == PvpPhase.SuddenDeath);
        public float MaximumHealth => maximumHealth;
        public float PowerFraction => Mathf.InverseLerp(10f, powerCap, Power.Value);
        public Vector3 KnockbackVelocity => IsKnockedBack && hips != null ? hips.linearVelocity : Vector3.zero;
        public Vector3 FocusPosition => IsKnockedBack && hips != null ? hips.position : transform.position + Vector3.up;

        private CharacterController controller;
        private Animator animator;
        private NetworkTransform networkTransform;
        private EnemyHealthTint tint;
        private RagdollDeathEffects deathEffects;
        private Rigidbody hips;
        private Rigidbody[] bodies;
        private Collider[] ragdollColliders;
        private Transform[] bones;
        private Vector3[] restPositions;
        private Quaternion[] restRotations;
        private Vector3[] posePositions, pendingPositions;
        private Quaternion[] poseRotations, pendingRotations;
        private readonly HashSet<int> parameters = new();
        private readonly HashSet<IKickHitReceiver> hits = new();
        private Collider[] overlaps = new Collider[32];
        private Vector3 inputDirection, kickDirection, previousFoot;
        private bool sprinting, jumpRequested, kicking, flying, hitSoundPlayed;
        private float horizontalSpeed, verticalSpeed, lastInputAt, sendAt, kickAt, nextKickAt, kickPower;
        private float distanceSinceStep, nextPoseAt, ragdollStartedAt, groundContactAt = float.NegativeInfinity;
        private bool ragdollLeftGround;
        private Vector3 groundContactPoint;
        private Quaternion recoveryFacing;
        private uint poseSequence, lastPoseSequence;
        private int kickLayer, recoveryLayer;
        private Transform foot;
        private Vector3 previousAudioPosition;
        private float nextBodyImpact;
        private float movingTime, fallingTime;
        private uint inputSequence, lastInputSequence;
        private const float InputInterval = 0.05f;
        private static readonly int StandingState = Animator.StringToHash("Kicks.Standing Kick");
        private static readonly int FlyingState = Animator.StringToHash("Kicks.Flying Kick");

        private void Awake()
        {
            controller = GetComponent<CharacterController>();
            animator = GetComponent<Animator>();
            networkTransform = GetComponent<NetworkTransform>();
            tint = GetComponent<EnemyHealthTint>();
            deathEffects = GetComponent<RagdollDeathEffects>();
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            foreach (var skin in GetComponentsInChildren<SkinnedMeshRenderer>(true)) skin.updateWhenOffscreen = true;
            hips = animator.GetBoneTransform(HumanBodyBones.Hips).GetComponent<Rigidbody>();
            bodies = GetComponentsInChildren<Rigidbody>(true).Where(b => b.GetComponent<EnemyDebrisMesh>() == null).ToArray();
            // Disabled shapes may not yet report attachedRigidbody during prefab initialization.
            ragdollColliders = GetComponentsInChildren<Collider>(true).Where(c => c != controller && System.Array.IndexOf(bodies, c.GetComponentInParent<Rigidbody>(true)) >= 0).ToArray();
            bones = GetComponentsInChildren<Transform>(true).Where(t => t != transform && t.GetComponent<EnemyDebrisMesh>() == null).ToArray();
            restPositions = bones.Select(t => t.localPosition).ToArray();
            restRotations = bones.Select(t => t.localRotation).ToArray();
            posePositions = new Vector3[bodies.Length]; poseRotations = new Quaternion[bodies.Length];
            foreach (var body in bodies) body.gameObject.AddComponent<PvpRagdollContact>().Initialize(this, body);
            foreach (var parameter in animator.parameters) parameters.Add(parameter.nameHash);
            kickLayer = animator.GetLayerIndex("Kicks"); recoveryLayer = animator.GetLayerIndex("Recovery");
            RagdollPhysics.Configure(bodies);
            foreach (var source in new[] { footstepsSource, combatSource })
                if (source != null) { source.spatialBlend = 1f; source.dopplerLevel = 0f; source.playOnAwake = false; }
            SetRagdoll(false);
            controller.enabled = false;
        }

        public override void OnNetworkSpawn()
        {
            Health.OnValueChanged += HealthChanged;
            State.OnValueChanged += StateChanged;
            Slot.OnValueChanged += SlotChanged;
            RegisterSlot();
            if (IsOwner) Local = this;
            controller.enabled = IsServer && !IsDead && !IsKnockedBack;
            if (IsKnockedBack) ApplyRagdoll();
            tint.ApplyHealth(Health.Value / maximumHealth);
            previousAudioPosition = transform.position;
        }

        private void SlotChanged(int previous, int current) => RegisterSlot();
        private void RegisterSlot()
        {
            if (Slot.Value >= 0 && Slot.Value < 2 && PvpMatch.Instance != null) PvpMatch.Instance.Fighters[Slot.Value] = this;
        }

        private void Update()
        {
            if (!IsSpawned || PvpMatch.Instance == null) return;
            if (IsOwner) ReadInput();
            if (IsServer) ServerMovement();
            AnimateMovement();
            PlayFootsteps();
        }

        private void ReadInput()
        {
            bool allowed = PvpMatch.Instance.CanMove && !IsDead && !IsKnockedBack && !PvpHud.InputBlocked;
            var keyboard = Keyboard.current; var mouse = Mouse.current;
            Vector2 axis = Vector2.zero;
            if (allowed && keyboard != null)
            {
                axis = new Vector2((keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f),
                    (keyboard.wKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed ? 1f : 0f));
                axis = Vector2.ClampMagnitude(axis, 1f);
            }
            float yaw = PvpCamera.Instance != null ? PvpCamera.Instance.Yaw : transform.eulerAngles.y;
            Vector3 wish = Quaternion.Euler(0f, yaw, 0f) * new Vector3(axis.x, 0f, axis.y);
            bool sprint = allowed && mouse != null && mouse.rightButton.isPressed;
            if (Time.unscaledTime >= sendAt)
            {
                sendAt = Time.unscaledTime + InputInterval;
                InputRpc(wish, sprint, ++inputSequence);
            }
            if (!allowed) return;
            if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame) JumpRpc();
            if (mouse != null && mouse.leftButton.wasPressedThisFrame && Cursor.lockState == CursorLockMode.Locked) KickRpc(sprint);
        }

        [Rpc(SendTo.Server, Delivery = RpcDelivery.Unreliable, InvokePermission = RpcInvokePermission.Owner)]
        private void InputRpc(Vector3 direction, bool sprint, uint sequence, RpcParams rpc = default)
        {
            if (rpc.Receive.SenderClientId != OwnerClientId || !Finite(direction) || sequence <= lastInputSequence) return;
            lastInputSequence = sequence;
            if (IsDead || IsKnockedBack || PvpMatch.Instance == null || !PvpMatch.Instance.CanMove)
            {
                inputDirection = Vector3.zero; sprinting = false; jumpRequested = false;
                return;
            }
            inputDirection = Vector3.ClampMagnitude(Vector3.ProjectOnPlane(direction, Vector3.up), 1f);
            sprinting = sprint; lastInputAt = Time.unscaledTime;
        }
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void JumpRpc(RpcParams rpc = default)
        {
            if (rpc.Receive.SenderClientId == OwnerClientId && PvpMatch.Instance != null && PvpMatch.Instance.CanMove && !IsDead && !IsKnockedBack && !kicking && controller.enabled && controller.isGrounded)
                jumpRequested = true;
        }
        private static bool Finite(Vector3 value) => float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);

        private void ServerMovement()
        {
            if (IsDead || IsKnockedBack || !controller.enabled) return;
            bool canMove = PvpMatch.Instance.CanMove;
            if (!canMove) { inputDirection = Vector3.zero; horizontalSpeed = 0f; Speed.Value = 0f; return; }
            if (!canMove || Time.unscaledTime - lastInputAt > 0.35f) inputDirection = Vector3.zero;
            Vector3 direction = canMove ? kicking ? (flying ? kickDirection : Vector3.zero) : inputDirection : Vector3.zero;
            float targetSpeed = direction.sqrMagnitude > 0.001f ? (kicking ? 7.5f : sprinting ? sprintSpeed : walkSpeed) : 0f;
            horizontalSpeed = Mathf.MoveTowards(horizontalSpeed, targetSpeed, acceleration * Time.deltaTime);
            if (!kicking && direction.sqrMagnitude > 0.001f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(direction), 720f * Time.deltaTime);
            bool grounded = controller.isGrounded;
            if (grounded && jumpRequested && !kicking && canMove) verticalSpeed = Mathf.Sqrt(-2f * gravity * jumpHeight);
            else if (grounded && verticalSpeed <= 0f) verticalSpeed = -2f;
            else verticalSpeed += gravity * Time.deltaTime;
            jumpRequested = false;
            Vector3 before = transform.position;
            controller.Move((direction.normalized * horizontalSpeed + Vector3.up * verticalSpeed) * Time.deltaTime);
            Grounded.Value = controller.isGrounded;
            Jumping.Value = !controller.isGrounded && verticalSpeed > 0f;
            float speed = Vector3.ProjectOnPlane(transform.position - before, Vector3.up).magnitude / Mathf.Max(0.001f, Time.deltaTime);
            if (Mathf.Abs(Speed.Value - speed) > 0.05f) Speed.Value = speed;
            if (!kicking)
                Power.Value = grounded && sprinting && speed >= sprintSpeed - 0.1f && inputDirection.sqrMagnitude > 0.01f
                    ? Mathf.Min(powerCap, Power.Value + powerGain * Time.deltaTime) : startingPower;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void KickRpc(bool sprint, RpcParams rpc = default)
        {
            if (rpc.Receive.SenderClientId != OwnerClientId || PvpMatch.Instance == null || !PvpMatch.Instance.CanMove || IsDead || IsKnockedBack || kicking || Time.time < nextKickAt || !controller.isGrounded) return;
            flying = sprint;
            kickPower = flying ? Power.Value : standingPower;
            kickDirection = transform.forward;
            kickAt = Time.time; kicking = true; hitSoundPlayed = false; hits.Clear();
            nextKickAt = Time.time + (flying ? flyingDuration : standingDuration) + 0.12f;
            foot = animator.GetBoneTransform(flying ? HumanBodyBones.LeftToes : HumanBodyBones.RightToes);
            if (foot == null) foot = animator.GetBoneTransform(flying ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot);
            previousFoot = foot.position;
            KickAnimationRpc(flying);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void KickAnimationRpc(bool fly)
        {
            if (kickLayer < 0) return;
            animator.SetLayerWeight(kickLayer, 1f);
            animator.Play(fly ? FlyingState : StandingState, kickLayer, 0f);
            StartCoroutine(DelayedSwing(fly));
        }

        private IEnumerator DelayedSwing(bool fly)
        {
            yield return new WaitForSeconds(Mathf.Max(0f, (fly ? flyingDuration * 0.19f : standingDuration * 0.22f) - 0.08f));
            if (animator.enabled && State.Value == PvpFighterState.Upright && combatSource != null)
                combatSource.PlayOneShot(fly ? flyingSwing : standingSwing);
        }

        private void LateUpdate()
        {
            if (!IsSpawned) return;
            if (!IsServer && IsKnockedBack && pendingPositions != null)
                for (int i = 0; i < bodies.Length; i++) bodies[i].transform.SetPositionAndRotation(pendingPositions[i], pendingRotations[i]);
            if (IsServer && kicking)
            {
                float normalized = (Time.time - kickAt) / Mathf.Max(0.1f, flying ? flyingDuration : standingDuration);
                float start = flying ? 0.19f : 0.22f, end = flying ? 0.43f : 0.39f;
                if (normalized >= start && normalized <= end && foot != null)
                {
                    int count = Physics.OverlapCapsuleNonAlloc(previousFoot, foot.position, hitRadius, overlaps, ~0, QueryTriggerInteraction.Collide);
                    for (int i = 0; i < count; i++)
                    {
                        var shape = overlaps[i];
                        if (shape == null || shape.transform.IsChildOf(transform)) continue;
                        var target = shape.GetComponentInParent<IKickHitReceiver>();
                        if (target == null || target is PvpFighter other && !other.CanReceiveKick) continue;
                        if (!hits.Add(target)) continue;
                        target.OnKicked(gameObject, flying ? KickType.Flying : KickType.Standing, kickPower);
                        if (!hitSoundPlayed) { hitSoundPlayed = true; KickImpactRpc(flying); }
                    }
                }
                if (foot != null) previousFoot = foot.position;
                if (normalized >= 1f || IsDead || IsKnockedBack) { kicking = false; Power.Value = startingPower; EndKickRpc(); }
            }
        }
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void EndKickRpc() { if (kickLayer >= 0) animator.SetLayerWeight(kickLayer, 0f); }
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void KickImpactRpc(bool fly) { if (combatSource != null) combatSource.PlayOneShot(fly ? flyingHit : standingHit); }

        public void OnKicked(GameObject attacker, KickType type, float power = 5f)
        {
            if (!IsServer || PvpMatch.Instance == null || !PvpMatch.Instance.IsCombat || !CanReceiveKick) return;
            var fighter = attacker != null ? attacker.GetComponent<PvpFighter>() : null;
            if (fighter == null || fighter == this) return;
            if (PvpMatch.Instance.Phase.Value == PvpPhase.SuddenDeath) { Die(); return; }
            float powerFraction = Mathf.InverseLerp(startingPower, powerCap, power);
            float damage = type == KickType.Flying ? Mathf.Lerp(10f, 20f, powerFraction) : 0f;
            Vector3 direction = Vector3.ProjectOnPlane(transform.position - fighter.transform.position, Vector3.up).normalized;
            if (direction.sqrMagnitude < 0.01f) direction = fighter.transform.forward;
            float distance = type == KickType.Flying
                ? Mathf.Lerp(minimumFlyingKnockbackDistance, Mathf.Max(minimumFlyingKnockbackDistance, maximumFlyingKnockbackDistance), powerFraction)
                : standingKnockbackDistance;
            Damage(damage, direction, distance);
        }

        public bool Damage(float damage, Vector3 launch, float distance = -1f)
        {
            if (!IsServer || PvpMatch.Instance == null || !PvpMatch.Instance.IsCombat || IsDead || IsInvulnerable) return false;
            Health.Value = Mathf.Max(0f, Health.Value - Mathf.Max(0f, damage));
            if (Health.Value <= 0f) { Die(); return true; }
            // Props can still deal damage in flight, but no hit can restart or redirect a push.
            if (IsKnockedBack) return true;
            kicking = false; EndKickRpc();
            inputDirection = Vector3.zero; sprinting = false; jumpRequested = false;
            horizontalSpeed = 0f; Speed.Value = 0f; Power.Value = startingPower;
            Vector3 direction = Vector3.ProjectOnPlane(launch, Vector3.up).normalized;
            if (direction.sqrMagnitude < 0.001f) direction = -transform.forward;
            float fallGravity = Mathf.Min(-1f, Physics.gravity.y);
            float lift = Mathf.Sqrt(-2f * fallGravity * Mathf.Max(0.1f, knockbackHeight));
            float flightTime = 2f * lift / -fallGravity;
            float launchDistance = Mathf.Max(0f, distance < 0f ? propKnockbackDistance : distance);
            Vector3 velocity = direction * (launchDistance / flightTime) + Vector3.up * lift;
            recoveryFacing = Quaternion.Euler(0f, transform.eulerAngles.y, 0f);
            groundContactAt = float.NegativeInfinity; ragdollStartedAt = Time.fixedTime; ragdollLeftGround = false;
            poseSequence = 0; nextPoseAt = 0f;
            RagdollEpoch.Value++;
            Grounded.Value = false; Jumping.Value = true;
            State.Value = PvpFighterState.Knockback;
            foreach (var body in bodies)
            {
                body.linearVelocity = velocity;
                body.angularVelocity = Vector3.Cross(Vector3.up, direction) * 2f;
                body.WakeUp();
            }
            return true;
        }

        public bool ReceivePropImpact(GameObject prop, GameObject kicker, float damage, Vector3 velocity, float power)
        {
            return Damage(damage, velocity, propKnockbackDistance);
        }

        internal void BodyImpact(PvpFighter other, Vector3 velocity)
        {
            if (!IsServer || !IsKnockedBack || other == null || other == this || other.IsDead || other.IsKnockedBack || other.IsInvulnerable || velocity.sqrMagnitude < 16f || Time.time < nextBodyImpact) return;
            nextBodyImpact = Time.time + 0.75f;
            float damage = Mathf.Lerp(5f, 10f, Mathf.InverseLerp(4f, 20f, velocity.magnitude));
            other.Damage(damage, velocity, standingKnockbackDistance);
        }

        internal void GroundContact(Vector3 point)
        {
            if (!IsServer || !IsKnockedBack) return;
            groundContactAt = Time.fixedTime; groundContactPoint = point;
        }

        private void FixedUpdate()
        {
            if (!IsSpawned || !IsServer || !IsKnockedBack) return;
            if (Time.fixedTime >= nextPoseAt)
            {
                nextPoseAt = Time.fixedTime + 0.05f;
                for (int i = 0; i < bodies.Length; i++) { posePositions[i] = bodies[i].position; poseRotations[i] = bodies[i].rotation; }
                RagdollPoseRpc(posePositions, poseRotations, RagdollEpoch.Value, ++poseSequence);
            }
            // Ignore initial foot contact while launching; no lying-down or get-up animation delay.
            if (Time.fixedTime - ragdollStartedAt < 0.06f) return;
            bool contact = Time.fixedTime - groundContactAt <= Time.fixedDeltaTime * 2.1f;
            if (!contact) { ragdollLeftGround = true; return; }
            if (!ragdollLeftGround && hips.linearVelocity.y > 0.1f) return;
            Vector3 ground = groundContactPoint;
            float nearest = float.PositiveInfinity;
            foreach (var hit in Physics.RaycastAll(hips.worldCenterOfMass + Vector3.up * 0.2f, Vector3.down, 2f, ~0, QueryTriggerInteraction.Ignore))
                if (!hit.collider.transform.IsChildOf(transform) && hit.normal.y > 0.5f && hit.distance < nearest)
                { nearest = hit.distance; ground = hit.point; }
            float soleOffset = controller.center.y - controller.height * 0.5f;
            Vector3 preferred = ground - Vector3.up * soleOffset;
            if (!RagdollPhysics.TryFindRecoveryPosition(transform, preferred, soleOffset, CanStand, out var position)) return;
            InvulnerableUntil.Value = NetworkManager.ServerTime.Time + landingInvulnerabilityDuration;
            RecoverRpc(position, recoveryFacing);
        }

        private bool CanStand(Vector3 position)
        {
            Vector3 center = position + recoveryFacing * controller.center;
            float span = Mathf.Max(0f, controller.height * 0.5f - controller.radius);
            foreach (var shape in Physics.OverlapCapsule(center - Vector3.up * span, center + Vector3.up * span, controller.radius * 0.95f, ~0, QueryTriggerInteraction.Ignore))
                if (!shape.transform.IsChildOf(transform)) return false;
            return true;
        }

        private void ApplyRagdoll()
        {
            controller.enabled = false; animator.enabled = false;
            pendingPositions = null; pendingRotations = null; lastPoseSequence = 0;
            if (IsServer) Physics.SyncTransforms();
            SetRagdoll(true);
        }

        [Rpc(SendTo.NotServer, Delivery = RpcDelivery.Unreliable, InvokePermission = RpcInvokePermission.Server)]
        private void RagdollPoseRpc(Vector3[] positions, Quaternion[] rotations, uint epoch, uint sequence)
        {
            if (!IsKnockedBack || epoch != RagdollEpoch.Value || sequence <= lastPoseSequence || positions.Length != bodies.Length || rotations.Length != bodies.Length) return;
            lastPoseSequence = sequence; pendingPositions = positions; pendingRotations = rotations;
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void RecoverRpc(Vector3 position, Quaternion rotation)
        {
            controller.enabled = false; SetRagdoll(false); RestoreBones();
            pendingPositions = null; pendingRotations = null;
            transform.SetPositionAndRotation(position, rotation);
            animator.enabled = true; animator.speed = 1f; animator.Rebind(); animator.Update(0f);
            if (kickLayer >= 0) animator.SetLayerWeight(kickLayer, 0f);
            if (recoveryLayer >= 0) animator.SetLayerWeight(recoveryLayer, 0f);
            if (IsServer)
            {
                RagdollEpoch.Value++;
                networkTransform.Teleport(position, rotation, transform.localScale);
                Grounded.Value = true; Jumping.Value = false;
                State.Value = PvpFighterState.Upright;
                controller.enabled = true;
            }
            previousAudioPosition = position; distanceSinceStep = 0f;
        }

        public void Die()
        {
            if (!IsSpawned || !IsServer || IsDead || PvpMatch.Instance == null || !PvpMatch.Instance.IsCombat) return;
            DeathLocation.Value = hips.worldCenterOfMass;
            Health.Value = 0f;
            State.Value = PvpFighterState.Dead;
            kicking = false;
            DeathRpc(DeathLocation.Value);
            foreach (var prop in FindObjectsByType<PvpProp>(FindObjectsSortMode.None)) prop.Explosion(DeathLocation.Value, 8f, 3f);
            PvpMatch.Instance.FighterDied(this);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void DeathRpc(Vector3 location)
        {
            controller.enabled = false; animator.enabled = false; SetRagdoll(true);
            tint.ApplyHealth(0f);
            deathEffects.Explode(bodies, location, false);
            // Detached pieces are presentation only, so they cannot push either network fighter.
            foreach (var debris in FindObjectsByType<EnemyDebrisMesh>(FindObjectsSortMode.None))
                foreach (var shape in debris.GetComponents<Collider>())
                    foreach (var fighter in FindObjectsByType<PvpFighter>(FindObjectsSortMode.None))
                        foreach (var other in fighter.GetComponentsInChildren<Collider>(true)) if (shape.enabled && other.enabled) Physics.IgnoreCollision(shape, other);
        }

        public void ResetRound(Vector3 position, Quaternion rotation)
        {
            if (IsServer) ResetRoundRpc(position, rotation);
        }
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void ResetRoundRpc(Vector3 position, Quaternion rotation)
        {
            controller.enabled = false; deathEffects.ResetForPool(); SetRagdoll(false); RestoreBones();
            transform.SetPositionAndRotation(position, rotation);
            animator.enabled = true; animator.speed = 1f; animator.Rebind(); animator.Update(0f);
            if (kickLayer >= 0) animator.SetLayerWeight(kickLayer, 0f);
            if (recoveryLayer >= 0) animator.SetLayerWeight(recoveryLayer, 0f);
            tint.ApplyHealth(1f);
            horizontalSpeed = 0f; verticalSpeed = -2f; inputDirection = Vector3.zero; kicking = false; sprinting = false; jumpRequested = false;
            pendingPositions = null; pendingRotations = null; nextBodyImpact = 0f;
            groundContactAt = float.NegativeInfinity; ragdollLeftGround = false;
            previousAudioPosition = position; distanceSinceStep = 0f;
            if (IsServer)
            {
                Health.Value = maximumHealth; State.Value = PvpFighterState.Upright; Speed.Value = 0f; Power.Value = startingPower;
                RagdollEpoch.Value++; InvulnerableUntil.Value = 0d; Grounded.Value = true; Jumping.Value = false;
                networkTransform.Teleport(position, rotation, transform.localScale); controller.enabled = true;
            }
            if (IsOwner && PvpCamera.Instance != null) PvpCamera.Instance.ResetFollow();
        }

        private void HealthChanged(float previous, float current) => tint.ApplyHealth(current / maximumHealth);
        private void StateChanged(PvpFighterState previous, PvpFighterState current)
        {
            if (current == PvpFighterState.Knockback)
            {
                kicking = false; horizontalSpeed = 0f; inputDirection = Vector3.zero;
                sprinting = false; jumpRequested = false;
                if (kickLayer >= 0) animator.SetLayerWeight(kickLayer, 0f);
                if (recoveryLayer >= 0) animator.SetLayerWeight(recoveryLayer, 0f);
                ApplyRagdoll();
            }
            if (current == PvpFighterState.Upright)
            {
                SetRagdoll(false); animator.enabled = true; animator.speed = 1f;
                if (recoveryLayer >= 0) animator.SetLayerWeight(recoveryLayer, 0f);
                controller.enabled = IsServer;
                verticalSpeed = -2f; horizontalSpeed = 0f;
            }
        }
        private void RestoreBones() { for (int i = 0; i < bones.Length; i++) if (bones[i] != null) bones[i].SetLocalPositionAndRotation(restPositions[i], restRotations[i]); }
        private void SetRagdoll(bool enabled)
        {
            foreach (var body in bodies) RagdollPhysics.SetActive(body, enabled && IsServer);
            foreach (var shape in ragdollColliders) shape.enabled = enabled && IsServer;
            if (enabled && IsServer)
                for (int i = 0; i < ragdollColliders.Length; i++) for (int j = i + 1; j < ragdollColliders.Length; j++) Physics.IgnoreCollision(ragdollColliders[i], ragdollColliders[j]);
        }
        private void AnimateMovement()
        {
            if (!animator.enabled) return;
            SetFloat("MoveSpeed", Speed.Value);
            SetInteger("CurrentGait", Speed.Value < 0.05f ? 0 : Speed.Value < 1.95f ? 1 : Speed.Value < 4.75f ? 2 : 3);
            SetBool("IsWalking", Speed.Value > 0.05f && Speed.Value < 3f);
            SetBool("IsStopped", Speed.Value < 0.05f);
            bool moving = Speed.Value > 0.05f;
            movingTime = moving ? movingTime + Time.deltaTime : 0f;
            fallingTime = Grounded.Value || Jumping.Value ? 0f : fallingTime + Time.deltaTime;
            SetBool("IsGrounded", Grounded.Value);
            SetBool("IsJumping", Jumping.Value);
            SetBool("IsStarting", moving && movingTime < 0.2f);
            SetBool("MovementInputTapped", moving && movingTime <= Time.deltaTime);
            SetBool("MovementInputPressed", moving && movingTime < 0.15f);
            SetBool("MovementInputHeld", moving && movingTime >= 0.15f);
            SetFloat("FallingDuration", fallingTime);
        }
        private void SetFloat(string name, float value) { int id = Animator.StringToHash(name); if (parameters.Contains(id)) animator.SetFloat(id, value); }
        private void SetInteger(string name, int value) { int id = Animator.StringToHash(name); if (parameters.Contains(id)) animator.SetInteger(id, value); }
        private void SetBool(string name, bool value) { int id = Animator.StringToHash(name); if (parameters.Contains(id)) animator.SetBool(id, value); }
        private void PlayFootsteps()
        {
            float distance = Vector3.ProjectOnPlane(transform.position - previousAudioPosition, Vector3.up).magnitude;
            previousAudioPosition = transform.position;
            if (IsDead || IsKnockedBack || !Grounded.Value || Speed.Value < 0.1f) { distanceSinceStep = 0f; return; }
            distanceSinceStep += Mathf.Min(distance, 0.5f);
            if (distanceSinceStep >= (Speed.Value > 4f ? 1.5f : 0.9f))
            { distanceSinceStep = 0f; if (footstepsSource != null && footsteps != null) footstepsSource.PlayOneShot(footsteps); }
        }
        public override void OnNetworkDespawn()
        {
            Health.OnValueChanged -= HealthChanged; State.OnValueChanged -= StateChanged; Slot.OnValueChanged -= SlotChanged;
            if (Local == this) Local = null;
        }
    }
}
