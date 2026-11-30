using System.Collections.Generic;
using UnityEngine;

[DefaultExecutionOrder(-100)]
[DisallowMultipleComponent]
public sealed class RoundObjectPool : MonoBehaviour
{
    [SerializeField] private PooledRoundObject[] objectPrefabs;
    [SerializeField, Min(0)] private int prewarmPerPrefab = 3;
    [SerializeField, Min(1)] private int maximumRetainedPerPrefab = 12;

    public int ActiveCount => active.Count;
    private Queue<PooledRoundObject>[] available;
    private readonly HashSet<PooledRoundObject> active = new();
    private readonly List<PooledRoundObject> returnBuffer = new();
    private Transform storage;

    private void Awake()
    {
        var holder = new GameObject("Inactive Pooled Props");
        holder.transform.SetParent(transform, false);
        holder.SetActive(false);
        storage = holder.transform;
        available = new Queue<PooledRoundObject>[objectPrefabs.Length];
        for (int i = 0; i < objectPrefabs.Length; i++)
        {
            available[i] = new Queue<PooledRoundObject>();
            if (objectPrefabs[i] == null) continue;
            for (int count = 0; count < Mathf.Min(prewarmPerPrefab, maximumRetainedPerPrefab); count++)
                available[i].Enqueue(Create(i));
        }
    }

    private PooledRoundObject Create(int index)
    {
        PooledRoundObject prop = Instantiate(objectPrefabs[index], storage);
        prop.gameObject.SetActive(false);
        prop.PoolOwner = this;
        prop.PrefabIndex = index;
        return prop;
    }

    public PooledRoundObject SpawnRandom(Vector3 position, Quaternion rotation, float minimumY)
    {
        if (!isActiveAndEnabled || available == null || objectPrefabs.Length == 0) return null;
        int index = Random.Range(0, objectPrefabs.Length);
        for (int attempt = 0; attempt < objectPrefabs.Length && objectPrefabs[index] == null; attempt++)
            index = (index + 1) % objectPrefabs.Length;
        if (objectPrefabs[index] == null) return null;
        PooledRoundObject prop = null;
        while (available[index].Count > 0 && prop == null) prop = available[index].Dequeue();
        if (prop == null) prop = Create(index);
        prop.transform.SetParent(transform, false);
        prop.transform.SetPositionAndRotation(position, rotation);
        prop.transform.localScale = objectPrefabs[index].transform.localScale;
        active.Add(prop);
        prop.gameObject.SetActive(true);
        prop.BeginDrop(minimumY);
        return prop;
    }

    public void ReturnObject(PooledRoundObject prop)
    {
        if (prop == null || prop.PoolOwner != this || !active.Remove(prop)) return;
        prop.PrepareForReturn();
        prop.gameObject.SetActive(false);
        prop.transform.SetParent(storage, false);
        int index = prop.PrefabIndex;
        if (available[index].Count < maximumRetainedPerPrefab) available[index].Enqueue(prop);
        else Destroy(prop.gameObject);
    }

    public bool IsPositionOccupied(Vector3 position, float separation)
    {
        foreach (PooledRoundObject prop in active)
            if (prop != null && Vector3.ProjectOnPlane(prop.transform.position - position, Vector3.up).sqrMagnitude < separation * separation)
                return true;
        return false;
    }

    public void ReturnAll()
    {
        returnBuffer.Clear();
        returnBuffer.AddRange(active);
        foreach (PooledRoundObject prop in returnBuffer) ReturnObject(prop);
        returnBuffer.Clear();
    }
}
