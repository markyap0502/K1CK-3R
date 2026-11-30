using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class EndlessObjectSpawner : MonoBehaviour
{
    [SerializeField] private EndlessLevelController level;
    [SerializeField] private RoundObjectPool pool;
    [SerializeField] private EndlessRoofTile[] roofTiles;
    [SerializeField] private EndlessFloorTile entranceTile;
    [SerializeField, Min(0f)] private float initialDropDelay = 1.5f;
    [SerializeField] private Vector2 spawnInterval = new Vector2(3f, 6f);
    [SerializeField, Min(1)] private int maximumActiveObjects = 8;

    private readonly List<EndlessRoofTile> candidates = new();
    private bool roundActive;
    private float nextSpawnAt;

    private void OnEnable()
    {
        if (level == null) return;
        level.RoundStarted += BeginRound;
        level.RoundEnded += EndRound;
        if (level.Phase == EndlessPhase.Surviving) BeginRound();
    }

    public void BeginRound()
    {
        EndRound();
        roundActive = true;
        nextSpawnAt = Time.time + initialDropDelay;
    }

    public void EndRound()
    {
        roundActive = false;
        if (roofTiles != null)
            foreach (EndlessRoofTile roof in roofTiles)
                if (roof != null) roof.CancelObjectDrop();
        if (pool != null) pool.ReturnAll();
    }

    private void Update()
    {
        if (!roundActive || PauseMenuController.GameplayBlocked || level == null ||
            level.Phase != EndlessPhase.Surviving || pool == null || Time.time < nextSpawnAt)
            return;
        nextSpawnAt = Time.time + 0.5f;
        if (pool.ActiveCount >= maximumActiveObjects) return;
        candidates.Clear();
        foreach (EndlessRoofTile roof in roofTiles)
            if (roof != null && roof.FloorBelow != entranceTile && roof.CanSpawn && level.IsLandingClear(roof.LandingPosition))
                candidates.Add(roof);
        if (candidates.Count == 0) return;
        if (candidates[Random.Range(0, candidates.Count)].DropObject(pool))
            nextSpawnAt = Time.time + Random.Range(Mathf.Max(0.1f, spawnInterval.x), Mathf.Max(0.1f, spawnInterval.x, spawnInterval.y));
    }

    private void OnDisable()
    {
        if (level != null)
        {
            level.RoundStarted -= BeginRound;
            level.RoundEnded -= EndRound;
        }
        EndRound();
    }
}
