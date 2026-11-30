using System;
using UnityEngine;
using UnityEngine.AI;

[DisallowMultipleComponent]
public sealed class EndlessFloorTile : MonoBehaviour
{
    [SerializeField, Tooltip("Entrance and elevator tiles cannot be removed or used for spawning.")]
    private bool protectedTile;
    [SerializeField] private NavMeshObstacle gapObstacle;
    [SerializeField] private Vector3 floorCenter;
    [SerializeField] private Vector2 floorSize = new Vector2(5f, 5f);

    public event Action AvailabilityChanged;
    public bool IsActive => gameObject.activeInHierarchy;
    public bool IsProtected => protectedTile;
    public bool CanSpawn => IsActive && !protectedTile;
    public Vector3 Center => floorCenter;
    public Vector2 Size => floorSize;

    public void SetActiveFloor(bool active)
    {
        active |= protectedTile;
        if (gapObstacle != null)
            gapObstacle.enabled = !active;
        gameObject.SetActive(active);
        AvailabilityChanged?.Invoke();
    }
}
