using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(Camera))]
[DisallowMultipleComponent]
[DefaultExecutionOrder(-10)]
public class ThirdPersonCamera : MonoBehaviour
{
    [Header("Target")]
    [SerializeField] private Transform target;
    [SerializeField, Min(0.1f)] private float distance = 4f;
    [SerializeField] private float targetHeight = 1.5f;

    [Header("Follow Smoothing")]
    [SerializeField, Min(0f)] private float horizontalSmoothTime = 0.08f;
    [SerializeField, Min(0f)] private float verticalSmoothTime = 0.22f;

    [Header("Obstacle Avoidance")]
    [SerializeField] private bool avoidObstacles = true;
    [SerializeField] private LayerMask obstacleLayers = Physics.DefaultRaycastLayers;
    [SerializeField, Min(0.01f)] private float collisionRadius = 0.25f;
    [SerializeField, Min(0f)] private float obstaclePadding = 0.05f;
    [SerializeField, Min(0f)] private float distanceReturnSmoothTime = 0.25f;
    [SerializeField, Tooltip("Ignore enemies, other characters, and detached limbs so combat does not jerk the camera around.")]
    private bool ignoreCharacters = true;

    [Header("Mouse Look")]
    [SerializeField, Min(0f)] private float sensitivity = 0.15f;
    [SerializeField] private float minimumPitch = 0f;
    [SerializeField] private float maximumPitch = 70f;
    [SerializeField] private float initialPitch = 15f;

    private float yaw;
    private float pitch;
    private Transform trackedTarget;
    private PlayerRagdoll targetRagdoll;
    private int trackedRespawnVersion;
    private bool trackingDeath;
    private Vector3 deathCameraPosition;
    private Quaternion deathCameraRotation;
    private Vector2 horizontalPivot;
    private Vector2 horizontalVelocity;
    private float verticalPivot;
    private float verticalVelocity;
    private Camera viewCamera;
    private Transform targetOwner;
    private float currentDistance;
    private float distanceVelocity;
    private SphereCollider collisionProbe;
    private RaycastHit[] obstacleHits = new RaycastHit[16];
    private Collider[] overlaps = new Collider[16];

    public bool ConsumedLeftClick { get; private set; }

    private void Awake()
    {
        viewCamera = GetComponent<Camera>();
        var probe = new GameObject("Camera Collision Query") { hideFlags = HideFlags.HideAndDontSave };
        collisionProbe = probe.AddComponent<SphereCollider>();
        collisionProbe.enabled = false;
        if (target == null)
        {
            GameObject player = GameObject.Find("Player");
            if (player != null)
                target = player.transform;
        }

        yaw = target != null ? target.eulerAngles.y : transform.eulerAngles.y;
        pitch = Mathf.Clamp(initialPitch, minimumPitch, maximumPitch);
        transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
    }

    private void OnEnable()
    {
        trackedTarget = null;
        currentDistance = distance;
        distanceVelocity = 0f;
        LockCursor();
    }

    private void Update()
    {
        ConsumedLeftClick = false;
        if (PauseMenuController.GameplayBlocked)
        {
            ConsumedLeftClick = true;
            return;
        }
        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;

        if (!PauseMenuController.HasMenu && keyboard != null && keyboard.escapeKey.wasPressedThisFrame)
        {
            UnlockCursor();
            return;
        }

        if (targetRagdoll != null && targetRagdoll.IsDead)
        {
            ConsumedLeftClick = true;
            return;
        }

        if (mouse == null)
            return;

        if (Cursor.lockState != CursorLockMode.Locked)
        {
            if (mouse.leftButton.wasPressedThisFrame)
            {
                ConsumedLeftClick = true;
                LockCursor();
            }
            return;
        }

        Vector2 delta = mouse.delta.ReadValue();
        yaw += delta.x * sensitivity;
        pitch = Mathf.Clamp(pitch - delta.y * sensitivity, minimumPitch, maximumPitch);
        transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
    }

    private void LateUpdate()
    {
        if (PauseMenuController.GameplayBlocked) return;
        if (target == null)
            return;

        bool targetChanged = trackedTarget != target;
        if (targetChanged)
        {
            targetRagdoll = target.GetComponentInParent<PlayerRagdoll>();
            PlayerController owner = target.GetComponentInParent<PlayerController>();
            targetOwner = owner != null ? owner.transform : target;
        }
        bool dead = targetRagdoll != null && targetRagdoll.IsDead;
        bool respawned = !targetChanged && targetRagdoll != null && trackedRespawnVersion != targetRagdoll.RespawnVersion;
        trackedRespawnVersion = targetRagdoll != null ? targetRagdoll.RespawnVersion : 0;
        if (dead)
        {
            if (targetChanged || !trackingDeath || respawned)
            {
                // Hold the last living camera position and aim once at the death site.
                // Detached limbs, mouse input and obstacle movement cannot change this shot.
                deathCameraPosition = transform.position;
                Vector3 direction = targetRagdoll.DeathPosition - deathCameraPosition;
                deathCameraRotation = direction.sqrMagnitude > 0.0001f
                    ? Quaternion.LookRotation(direction, Vector3.up) : transform.rotation;
            }
            trackedTarget = target;
            trackingDeath = true;
            transform.SetPositionAndRotation(deathCameraPosition, deathCameraRotation);
            return;
        }

        bool focusChanged = targetChanged || trackingDeath || respawned;
        if (respawned)
        {
            yaw = targetOwner.eulerAngles.y;
            pitch = Mathf.Clamp(initialPitch, minimumPitch, maximumPitch);
            distanceVelocity = 0f;
        }
        trackingDeath = false;
        Vector3 followPosition = targetRagdoll != null ? targetRagdoll.FollowPosition : target.position;
        Vector3 targetPivot = followPosition + Vector3.up * targetHeight;
        float desiredDistance = distance;
        if (focusChanged)
        {
            trackedTarget = target;
            horizontalPivot = new Vector2(targetPivot.x, targetPivot.z);
            verticalPivot = targetPivot.y;
            horizontalVelocity = Vector2.zero;
            verticalVelocity = 0f;
        }

        if (Time.deltaTime > 0f)
        {
            // Dampen the animated root's takeoff and landing before building the camera orbit.
            horizontalPivot = Vector2.SmoothDamp(horizontalPivot, new Vector2(targetPivot.x, targetPivot.z),
                ref horizontalVelocity, horizontalSmoothTime, Mathf.Infinity, Time.deltaTime);
            verticalPivot = Mathf.SmoothDamp(verticalPivot, targetPivot.y,
                ref verticalVelocity, verticalSmoothTime, Mathf.Infinity, Time.deltaTime);
        }

        Vector3 pivot = new Vector3(horizontalPivot.x, verticalPivot, horizontalPivot.y);
        Quaternion orbitRotation = Quaternion.Euler(pitch, yaw, 0f);
        Vector3 away = -(orbitRotation * Vector3.forward);
        if (!avoidObstacles)
        {
            currentDistance = desiredDistance;
            distanceVelocity = 0f;
            Vector3 unobstructed = pivot + away * desiredDistance;
            transform.SetPositionAndRotation(unobstructed, orbitRotation);
            return;
        }

        float radius = GetCollisionRadius();
        // Keep follow smoothing from placing the orbit pivot through a corner or wall.
        // The player can stand closer to a wall than the camera's near-plane sphere.
        // Keep that overlap from pushing the orbit pivot through the player.
        Vector3 anchor = targetPivot;
        Vector3 followOffset = pivot - anchor;
        if (followOffset.sqrMagnitude > 0.0001f)
            pivot = anchor + followOffset.normalized * GetClearDistance(anchor, followOffset.normalized, followOffset.magnitude, radius);

        float allowedDistance = GetClearDistance(pivot, away, desiredDistance, radius);
        if (focusChanged || currentDistance > allowedDistance || distanceReturnSmoothTime <= 0f)
        {
            // Pull in immediately to avoid rendering a frame from inside an obstacle.
            currentDistance = allowedDistance;
            distanceVelocity = 0f;
        }
        else if (Time.deltaTime > 0f)
        {
            currentDistance = Mathf.SmoothDamp(currentDistance, allowedDistance, ref distanceVelocity,
                distanceReturnSmoothTime, Mathf.Infinity, Time.deltaTime);
            currentDistance = Mathf.Min(currentDistance, allowedDistance);
        }

        Vector3 position = ResolveOverlaps(pivot + away * currentDistance, radius);
        transform.SetPositionAndRotation(position, orbitRotation);
    }

    private float GetCollisionRadius()
    {
        if (viewCamera.orthographic)
            return collisionRadius;
        float near = viewCamera.nearClipPlane;
        float halfHeight = Mathf.Tan(viewCamera.fieldOfView * Mathf.Deg2Rad * 0.5f) * near;
        float halfWidth = halfHeight * viewCamera.aspect;
        return Mathf.Max(collisionRadius, Mathf.Sqrt(near * near + halfHeight * halfHeight + halfWidth * halfWidth));
    }

    private float GetClearDistance(Vector3 origin, Vector3 direction, float length, float radius)
    {
        float clear = length;
        collisionProbe.radius = radius;
        int count;
        while ((count = Physics.SphereCastNonAlloc(origin, radius, direction, obstacleHits, length,
                   obstacleLayers, QueryTriggerInteraction.Ignore)) == obstacleHits.Length)
            obstacleHits = new RaycastHit[obstacleHits.Length * 2];
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = obstacleHits[i];
            if (!IsObstacle(hit.collider))
                continue;
            if (hit.distance <= 0.001f)
            {
                // Starting overlap is harmless when the camera travels away from that wall.
                if (!Physics.ComputePenetration(collisionProbe, origin, Quaternion.identity,
                        hit.collider, hit.collider.transform.position, hit.collider.transform.rotation,
                        out Vector3 separation, out _) || Vector3.Dot(direction, separation) >= -0.001f)
                    continue;
            }
            clear = Mathf.Min(clear, Mathf.Max(0f, hit.distance - obstaclePadding));
        }

        // Also protect the view line when the cast sphere begins overlapping a thin surface.
        while ((count = Physics.RaycastNonAlloc(origin, direction, obstacleHits, length,
                   obstacleLayers, QueryTriggerInteraction.Ignore)) == obstacleHits.Length)
            obstacleHits = new RaycastHit[obstacleHits.Length * 2];
        for (int i = 0; i < count; i++)
            if (IsObstacle(obstacleHits[i].collider))
                clear = Mathf.Min(clear, Mathf.Max(0f, obstacleHits[i].distance - radius - obstaclePadding));
        return clear;
    }

    private Vector3 ResolveOverlaps(Vector3 position, float radius)
    {
        collisionProbe.radius = radius;
        for (int iteration = 0; iteration < 4; iteration++)
        {
            int count;
            while ((count = Physics.OverlapSphereNonAlloc(position, radius, overlaps, obstacleLayers,
                       QueryTriggerInteraction.Ignore)) == overlaps.Length)
                overlaps = new Collider[overlaps.Length * 2];
            bool moved = false;
            for (int i = 0; i < count; i++)
            {
                Collider obstacle = overlaps[i];
                if (!IsObstacle(obstacle))
                    continue;
                if (Physics.ComputePenetration(collisionProbe, position, Quaternion.identity,
                        obstacle, obstacle.transform.position, obstacle.transform.rotation,
                        out Vector3 direction, out float penetration))
                {
                    position += direction * (penetration + obstaclePadding);
                    moved = true;
                }
            }
            if (!moved)
                break;
        }
        return position;
    }

    private bool IsObstacle(Collider collider)
    {
        if (collider == null || collider == collisionProbe || collider.transform.IsChildOf(transform) ||
            (targetOwner != null && collider.transform.IsChildOf(targetOwner)))
            return false;
        return !ignoreCharacters || (collider.GetComponentInParent<EnemyStateMachine>() == null &&
                                     collider.GetComponentInParent<PlayerRagdoll>() == null &&
                                     collider.GetComponentInParent<EnemyDebrisMesh>() == null);
    }

    private void OnDestroy()
    {
        if (collisionProbe != null)
            Destroy(collisionProbe.gameObject);
    }

    private void OnDisable()
    {
        UnlockCursor();
    }

    private static void LockCursor()
    {
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    private static void UnlockCursor()
    {
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }
}
