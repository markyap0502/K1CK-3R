using System;
using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class EndlessWallC4Spawner : MonoBehaviour
{
    [Serializable]
    private struct WallMount
    {
        public Collider wall;
        public Vector3 localPosition;
        public Vector3 localInwardNormal;
    }

    [SerializeField] private EndlessLevelController level;
    [SerializeField] private WallC4Charge chargePrefab;
    [SerializeField] private WallMount[] wallMounts = Array.Empty<WallMount>();
    [SerializeField, Tooltip("Elevator and timer wall colliders are always excluded.")]
    private Collider[] excludedWalls = Array.Empty<Collider>();
    [SerializeField, Min(5)] private int firstRound = 5;
    [SerializeField, Range(1, 8)] private int maximumCharges = 8;

    private readonly Queue<WallC4Charge> available = new();
    private readonly HashSet<WallC4Charge> active = new();
    private readonly List<int> candidates = new();
    private readonly List<WallC4Charge> returnBuffer = new();
    private Transform storage;

    private void Awake()
    {
        var holder = new GameObject("Inactive C4 Charges");
        holder.transform.SetParent(transform, false);
        holder.SetActive(false);
        storage = holder.transform;
        if (chargePrefab != null)
            for (int i = 0; i < Mathf.Clamp(maximumCharges, 1, 8); i++) available.Enqueue(CreateCharge());
    }

    private void OnEnable()
    {
        if (level == null) return;
        level.RoundStarted += BeginRound;
        level.RoundEnded += ClearCharges;
        if (level.Phase == EndlessPhase.Surviving) BeginRound();
    }

    private WallC4Charge CreateCharge()
    {
        WallC4Charge charge = Instantiate(chargePrefab, storage);
        charge.gameObject.SetActive(false);
        return charge;
    }

    public void BeginRound()
    {
        ClearCharges();
        if (level == null || level.CurrentLevel < Mathf.Max(5, firstRound) || chargePrefab == null) return;
        candidates.Clear();
        for (int i = 0; i < wallMounts.Length; i++)
        {
            Collider wall = wallMounts[i].wall;
            if (wall != null && wall.enabled && wall.gameObject.activeInHierarchy && Array.IndexOf(excludedWalls, wall) < 0)
                candidates.Add(i);
        }
        if (candidates.Count == 0) return;
        int count = UnityEngine.Random.Range(1, Mathf.Min(Mathf.Clamp(maximumCharges, 1, 8), candidates.Count) + 1);
        for (int i = 0; i < count; i++)
        {
            int selected = UnityEngine.Random.Range(i, candidates.Count);
            (candidates[i], candidates[selected]) = (candidates[selected], candidates[i]);
            WallMount mount = wallMounts[candidates[i]];
            WallC4Charge charge = available.Count > 0 ? available.Dequeue() : CreateCharge();
            Vector3 normal = mount.wall.transform.TransformDirection(mount.localInwardNormal).normalized;
            charge.transform.SetParent(transform, false);
            charge.transform.SetPositionAndRotation(mount.wall.transform.TransformPoint(mount.localPosition), Quaternion.LookRotation(Vector3.up, normal));
            charge.Arm(this);
            active.Add(charge);
            charge.gameObject.SetActive(true);
        }
    }

    internal void ReturnCharge(WallC4Charge charge)
    {
        if (charge == null || !active.Remove(charge)) return;
        charge.gameObject.SetActive(false);
        charge.transform.SetParent(storage, false);
        available.Enqueue(charge);
    }

    public void ClearCharges()
    {
        returnBuffer.Clear();
        returnBuffer.AddRange(active);
        foreach (WallC4Charge charge in returnBuffer) ReturnCharge(charge);
        returnBuffer.Clear();
    }

    private void OnDisable()
    {
        if (level != null)
        {
            level.RoundStarted -= BeginRound;
            level.RoundEnded -= ClearCharges;
        }
        ClearCharges();
    }
}
