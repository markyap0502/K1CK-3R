using UnityEngine;
using UnityEngine.InputSystem;

namespace Kicker.Pvp
{
    [RequireComponent(typeof(Camera))]
    public sealed class PvpCamera : MonoBehaviour
    {
        public static PvpCamera Instance { get; private set; }
        [SerializeField] private float distance = 4f, sensitivity = 0.15f;
        public float Yaw { get; private set; }
        private float pitch = 15f;
        private PvpFighter target;
        private Vector3 pivot, velocity, heldPosition;
        private Quaternion heldRotation;
        private bool held;
        private readonly RaycastHit[] obstacles = new RaycastHit[32];
        private void Awake() => Instance = this;
        public void ResetFollow() { target = null; held = false; velocity = Vector3.zero; }
        private void LateUpdate()
        {
            var player = PvpFighter.Local;
            if (player == null) return;
            if (target != player) { target = player; Yaw = player.transform.eulerAngles.y; pitch = 15f; pivot = player.FocusPosition + Vector3.up * 0.5f; }
            if (player.IsDead)
            {
                if (!held) { held = true; heldPosition = transform.position; Vector3 direction = player.DeathLocation.Value - heldPosition; heldRotation = direction.sqrMagnitude > 0.001f ? Quaternion.LookRotation(direction) : transform.rotation; }
                transform.SetPositionAndRotation(heldPosition, heldRotation); return;
            }
            held = false;
            if (!PvpHud.InputBlocked && Mouse.current != null && Cursor.lockState == CursorLockMode.Locked)
            { Vector2 delta = Mouse.current.delta.ReadValue(); Yaw += delta.x * sensitivity; pitch = Mathf.Clamp(pitch - delta.y * sensitivity, 0f, 70f); }
            Vector3 focus = player.FocusPosition + Vector3.up * 0.5f;
            pivot = Vector3.SmoothDamp(pivot, focus, ref velocity, 0.08f);
            Quaternion rotation = Quaternion.Euler(pitch, Yaw, 0f);
            Vector3 away = -(rotation * Vector3.forward);
            float clear = distance;
            int count = Physics.SphereCastNonAlloc(pivot, 0.25f, away, obstacles, distance, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var shape = obstacles[i].collider;
                if (shape.GetComponentInParent<PvpFighter>() != null || shape.GetComponentInParent<EnemyDebrisMesh>() != null || shape.GetComponentInParent<PvpProp>() != null) continue;
                if (obstacles[i].distance > 0.01f) clear = Mathf.Min(clear, Mathf.Max(0.1f, obstacles[i].distance - 0.05f));
            }
            transform.SetPositionAndRotation(pivot + away * clear, rotation);
        }
        private void OnDestroy() { if (Instance == this) Instance = null; }
    }
}
