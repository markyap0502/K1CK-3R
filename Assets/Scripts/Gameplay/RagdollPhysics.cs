using System;
using UnityEngine;

public static class RagdollPhysics
{
    private static RaycastHit[] hits = new RaycastHit[32];

    public static void Configure(Rigidbody[] bodies)
    {
        foreach (Rigidbody body in bodies)
        {
            body.solverIterations = Mathf.Max(body.solverIterations, 12);
            body.solverVelocityIterations = Mathf.Max(body.solverVelocityIterations, 8);
            body.maxDepenetrationVelocity = 5f;
            foreach (CharacterJoint joint in body.GetComponents<CharacterJoint>())
            {
                joint.enablePreprocessing = false;
                joint.enableProjection = true;
                joint.projectionDistance = 0.1f;
                joint.projectionAngle = 10f;
            }
        }
    }

    public static void SetActive(Rigidbody body, bool active)
    {
        if (!active)
            body.collisionDetectionMode = CollisionDetectionMode.Discrete;
        body.isKinematic = !active;
        body.detectCollisions = active;
        body.interpolation = active ? RigidbodyInterpolation.Interpolate : RigidbodyInterpolation.None;
        if (active)
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
    }

    // A fallen hip can rest against a wall where the upright capsule will not fit.
    // Find nearby floor on the same side of that wall before restoring the capsule.
    public static bool TryFindRecoveryPosition(Transform owner, Vector3 preferred, float soleOffset,
        Func<Vector3, bool> canStand, out Vector3 position)
    {
        position = preferred;
        if (canStand(preferred))
            return true;
        for (int ring = 1; ring <= 3; ring++)
            for (int step = 0; step < 8; step++)
            {
                float angle = step * Mathf.PI * 0.25f;
                Vector3 candidate = preferred + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (ring * 0.35f);
                Vector3 origin = preferred + Vector3.up * 0.45f;
                Vector3 offset = candidate - preferred;
                int count = Cast(origin, offset.normalized, offset.magnitude);
                bool blocked = false;
                for (int i = 0; i < count; i++)
                    if (!hits[i].collider.transform.IsChildOf(owner)) { blocked = true; break; }
                if (blocked)
                    continue;
                count = Cast(candidate + Vector3.up * 0.6f, Vector3.down, 1.2f);
                float nearest = float.PositiveInfinity;
                Vector3 floor = default;
                for (int i = 0; i < count; i++)
                    if (!hits[i].collider.transform.IsChildOf(owner) && hits[i].normal.y >= 0.5f && hits[i].distance < nearest)
                    {
                        nearest = hits[i].distance;
                        floor = hits[i].point;
                    }
                if (float.IsPositiveInfinity(nearest))
                    continue;
                candidate = floor - Vector3.up * soleOffset;
                if (Mathf.Abs(candidate.y - preferred.y) > 0.4f || !canStand(candidate))
                    continue;
                position = candidate;
                return true;
            }
        return false;
    }

    private static int Cast(Vector3 origin, Vector3 direction, float distance)
    {
        int count;
        while ((count = Physics.RaycastNonAlloc(origin, direction, hits, distance,
                   Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) == hits.Length)
            hits = new RaycastHit[hits.Length * 2];
        return count;
    }
}
