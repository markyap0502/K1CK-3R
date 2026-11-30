using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

public enum EndlessPhase
{
    WaitingForArenaEntry,
    ClosingDoors,
    Surviving,
    WaitingForElevatorReturn,
    PreparingNextLevel,
    WaitingForRespawn,
    GameOver,
    Stopped
}

[DefaultExecutionOrder(-50)]
[DisallowMultipleComponent]
public sealed class EndlessLevelController : MonoBehaviour
{
    public event System.Action RoundStarted;
    public event System.Action RoundPrepared;
    public event System.Action RoundEnded;
    [Header("Scene")]
    [SerializeField] private PlayerRagdoll player;
    [SerializeField] private EnemyPool enemyPool;
    [SerializeField] private RoundObjectPool roundObjectPool;
    [SerializeField] private EndlessElevatorDoors elevatorDoors;
    [SerializeField] private EndlessElevatorAudio elevatorAudio;
    [SerializeField] private BoxCollider arenaArea;
    [SerializeField] private BoxCollider elevatorArea;
    [SerializeField] private EndlessFloorTile entranceTile;
    [SerializeField] private EndlessFloorTile[] arenaTiles;
    [SerializeField] private EndlessRoofTile[] roofTiles;
    [SerializeField] private TMP_Text[] levelPanels;
    [SerializeField] private TMP_Text timerPanel;
    [SerializeField] private Transform elevatorRespawnPoint;

    [Header("Player Lives")]
    [SerializeField, Min(1)] private int startingLives = 3;

    [Header("Levels")]
    [SerializeField, Min(1f)] private float survivalDuration = 30f;
    [SerializeField, Min(1)] private int startingEnemyLimit = 3;
    [SerializeField, Min(1)] private int additionalEnemiesPerLevel = 1;
    [SerializeField, Range(0, 8)] private int maximumMissingTiles = 8;
    [SerializeField] private string levelTextFormat = "{0:00}";
    [SerializeField, Min(0f)] private float minimumSpawnDistanceFromPlayer = 3f;

    public int CurrentLevel { get; private set; } = 1;
    public float RemainingSeconds { get; private set; }
    public EndlessPhase Phase { get; private set; }
    public int MaximumActiveEnemies => Mathf.Max(1, startingEnemyLimit + (CurrentLevel - 1) * additionalEnemiesPerLevel);
    public int ActiveEnemyCount => liveEnemies.Count;
    public int MissingTileCount { get; private set; }
    public int LivesRemaining { get; private set; }
    public int HighestFloor { get; private set; }
    public static bool GameOverActive { get; private set; }
    private const string HighestFloorKey = "Endless.HighestFloor";

    private readonly HashSet<EnemyGrunt> liveEnemies = new();
    private readonly HashSet<EnemyGrunt> roundEnemies = new();
    private readonly List<EndlessRoofTile> spawnCandidates = new();
    private readonly List<EndlessFloorTile> removableTiles = new();
    private Coroutine advanceLevel;
    private Coroutine lifeRecovery;
    private PlayerHealth playerHealth;
    private Vector3 respawnPosition;
    private Quaternion respawnRotation;
    private bool fillingEnemies;
    private int displayedSeconds = -1;

    private void Start()
    {
        GameOverActive = false;
        LivesRemaining = Mathf.Max(1, startingLives);
        HighestFloor = Mathf.Max(1, PlayerPrefs.GetInt(HighestFloorKey, 1));
        playerHealth = player.GetComponent<PlayerHealth>();
        respawnPosition = elevatorRespawnPoint != null ? elevatorRespawnPoint.position : player.transform.position;
        respawnRotation = elevatorRespawnPoint != null ? elevatorRespawnPoint.rotation : player.transform.rotation;
        player.AutomaticRespawn = false;
        player.Died += OnPlayerDied;
        // Replace scene placements with the round's controlled, pooled population.
        foreach (EnemyGrunt enemy in FindObjectsByType<EnemyGrunt>(FindObjectsSortMode.None))
            if (enemy.gameObject.scene == gameObject.scene)
            {
                enemyPool.RegisterSceneEnemy(enemy);
                enemyPool.ReturnEnemy(enemy);
            }
        foreach (EndlessFloorTile tile in arenaTiles)
            tile.SetActiveFloor(true);
        entranceTile.SetActiveFloor(true);
        CurrentLevel = 1;
        RecordFloor();
        MissingTileCount = 0;
        RemainingSeconds = survivalDuration;
        UpdateLevelPanels();
        UpdateTimerPanel();
        Phase = EndlessPhase.PreparingNextLevel;
        advanceLevel = StartCoroutine(RunElevatorSequence(false));
    }

    private void Update()
    {
        if (PauseMenuController.GameplayBlocked) return;
        if (player == null || enemyPool == null)
            return;
        if (player.IsDead || Phase == EndlessPhase.GameOver)
            return;

        switch (Phase)
        {
            case EndlessPhase.WaitingForArenaEntry:
                if (elevatorDoors.IsOpen && !player.IsKnockedDown && IsInside(arenaArea))
                {
                    Phase = EndlessPhase.ClosingDoors;
                    elevatorDoors.SetOpen(false);
                }
                break;
            case EndlessPhase.ClosingDoors:
                if (!IsInside(arenaArea))
                {
                    Phase = EndlessPhase.WaitingForArenaEntry;
                    elevatorDoors.SetOpen(true);
                }
                else if (elevatorDoors.IsClosed)
                {
                    RemainingSeconds = survivalDuration;
                    UpdateTimerPanel();
                    Phase = EndlessPhase.Surviving;
                    RoundStarted?.Invoke();
                    elevatorAudio.StartRoundMusic();
                    FillEnemies();
                }
                break;
            case EndlessPhase.Surviving:
                RemainingSeconds = Mathf.Max(0f, RemainingSeconds - Time.deltaTime);
                UpdateTimerPanel();
                if (RemainingSeconds <= 0f)
                {
                    Phase = EndlessPhase.WaitingForElevatorReturn;
                    RoundEnded?.Invoke();
                    elevatorAudio.StopRoundMusic();
                    KillRemainingEnemies();
                    elevatorDoors.SetOpen(true);
                }
                else
                    FillEnemies();
                break;
            case EndlessPhase.WaitingForElevatorReturn:
                if (elevatorDoors.IsOpen && !player.IsKnockedDown && IsInside(elevatorArea))
                {
                    playerHealth?.RestoreHealth();
                    Phase = EndlessPhase.PreparingNextLevel;
                    advanceLevel = StartCoroutine(RunElevatorSequence(true));
                }
                break;
        }
    }

    private bool IsInside(BoxCollider area) => area.bounds.Contains(player.transform.position + Vector3.up * 0.5f);

    private void OnPlayerDied(PlayerRagdoll source)
    {
        if (source != player || Phase == EndlessPhase.WaitingForRespawn ||
            Phase == EndlessPhase.GameOver || Phase == EndlessPhase.Stopped)
            return;

        LivesRemaining = Mathf.Max(0, LivesRemaining - 1);
        Phase = EndlessPhase.WaitingForRespawn;
        RoundEnded?.Invoke();
        if (advanceLevel != null) StopCoroutine(advanceLevel);
        advanceLevel = null;
        elevatorAudio.StopEffects();
        elevatorAudio.StopRoundMusic();
        KillRemainingEnemies();
        elevatorDoors.SetOpen(false);
        lifeRecovery = StartCoroutine(RecoverLife());
    }

    private IEnumerator RecoverLife()
    {
        // Keep the existing head-focused death effect before retrying or showing results.
        yield return new WaitForSeconds(player.RespawnDelay);
        lifeRecovery = null;
        if (LivesRemaining == 0)
        {
            RecordFloor();
            Phase = EndlessPhase.GameOver;
            GameOverActive = true;
            yield break;
        }

        player.RespawnAt(respawnPosition, respawnRotation);
        RemainingSeconds = survivalDuration;
        UpdateTimerPanel();
        Phase = EndlessPhase.PreparingNextLevel;
        // A retry preserves this floor, its missing tiles, and its enemy limit.
        advanceLevel = StartCoroutine(RunElevatorSequence(false));
    }

    private void RecordFloor()
    {
        if (CurrentLevel <= HighestFloor) return;
        HighestFloor = CurrentLevel;
        PlayerPrefs.SetInt(HighestFloorKey, HighestFloor);
        PlayerPrefs.Save();
    }

    private IEnumerator RunElevatorSequence(bool increaseLevel)
    {
        elevatorDoors.SetOpen(false);
        while (!elevatorDoors.IsClosed)
        {
            if (increaseLevel && !IsInside(elevatorArea))
            {
                elevatorDoors.SetOpen(true);
                Phase = EndlessPhase.WaitingForElevatorReturn;
                advanceLevel = null;
                yield break;
            }
            yield return null;
        }
        yield return elevatorAudio.PlayMovementAndWait();
        if (increaseLevel)
        {
            CurrentLevel++;
            RecordFloor();
            DeactivateNextFloor();
        }
        UpdateLevelPanels();
        RemainingSeconds = survivalDuration;
        UpdateTimerPanel();
        RoundPrepared?.Invoke();
        elevatorAudio.PlayBell();
        elevatorDoors.SetOpen(true);
        Phase = EndlessPhase.WaitingForArenaEntry;
        advanceLevel = null;
    }

    private void FillEnemies()
    {
        if (Phase != EndlessPhase.Surviving || player.IsDead || fillingEnemies)
            return;
        fillingEnemies = true;
        try
        {
            liveEnemies.RemoveWhere(enemy => enemy == null || !enemy.gameObject.activeInHierarchy || enemy.IsDead);
            while (liveEnemies.Count < MaximumActiveEnemies)
            {
                spawnCandidates.Clear();
                foreach (EndlessRoofTile roof in roofTiles)
                    if (roof != null && roof.FloorBelow != entranceTile && roof.CanSpawn && IsLandingClear(roof.LandingPosition))
                        spawnCandidates.Add(roof);
                if (spawnCandidates.Count == 0)
                    break;
                EndlessRoofTile selected = spawnCandidates[Random.Range(0, spawnCandidates.Count)];
                Vector3 direction = Vector3.ProjectOnPlane(player.FollowPosition - selected.LandingPosition, Vector3.up);
                Quaternion rotation = direction.sqrMagnitude > 0.001f ? Quaternion.LookRotation(direction) : Quaternion.identity;
                EnemyGrunt enemy = enemyPool.SpawnEnemy(selected.SpawnPosition, rotation, player.transform, false, true);
                if (enemy == null)
                    break;
                liveEnemies.Add(enemy);
                roundEnemies.Add(enemy);
                enemy.Died += OnEnemyDied;
                selected.LowerEnemy(enemy, player.transform, OnDeliveryCompleted);
            }
        }
        finally { fillingEnemies = false; }
    }

    public bool IsLandingClear(Vector3 position)
    {
        if (roundObjectPool != null && roundObjectPool.IsPositionOccupied(position, 1.25f))
            return false;
        if (Vector3.ProjectOnPlane(position - player.FollowPosition, Vector3.up).sqrMagnitude <
            minimumSpawnDistanceFromPlayer * minimumSpawnDistanceFromPlayer)
            return false;
        foreach (EnemyGrunt enemy in liveEnemies)
            if (enemy != null && Vector3.ProjectOnPlane(position - enemy.transform.position, Vector3.up).sqrMagnitude < 1.44f)
                return false;
        return true;
    }

    private void OnDeliveryCompleted(EnemyGrunt enemy)
    {
        if (enemy != null && enemy.IsDeploymentProtected)
        {
            enemy.Died -= OnEnemyDied;
            liveEnemies.Remove(enemy);
            enemyPool.ReturnEnemy(enemy);
        }
        FillEnemies();
    }

    private void OnEnemyDied(EnemyStateMachine source)
    {
        EnemyGrunt enemy = source as EnemyGrunt;
        if (enemy == null) return;
        enemy.Died -= OnEnemyDied;
        liveEnemies.Remove(enemy);
        // The replacement begins lowering immediately; death effects keep their own pooled lifetime.
        FillEnemies();
    }

    private void KillRemainingEnemies()
    {
        foreach (EndlessRoofTile roof in roofTiles)
            if (roof != null) roof.CancelDelivery();
        foreach (EnemyGrunt enemy in roundEnemies)
            if (enemy != null)
            {
                enemy.Died -= OnEnemyDied;
                if (enemy.gameObject.activeInHierarchy && !enemy.IsDead)
                    enemy.Die(true);
            }
        // Corpses, detached heads and explosions finish their existing pooled lifetime.
        liveEnemies.Clear();
        roundEnemies.Clear();
    }

    private void ClearRound()
    {
        foreach (EndlessRoofTile roof in roofTiles)
            if (roof != null) roof.CancelDelivery();
        foreach (EnemyGrunt enemy in roundEnemies)
            if (enemy != null)
            {
                enemy.Died -= OnEnemyDied;
                if (enemyPool != null) enemyPool.ReturnEnemy(enemy);
            }
        liveEnemies.Clear();
        roundEnemies.Clear();
    }

    private void DeactivateNextFloor()
    {
        if (CurrentLevel < 2 || MissingTileCount >= Mathf.Clamp(maximumMissingTiles, 0, 8))
            return;
        removableTiles.Clear();
        foreach (EndlessFloorTile tile in arenaTiles)
            if (tile != null && tile != entranceTile && !tile.IsProtected && tile.IsActive && KeepsArenaConnected(tile))
                removableTiles.Add(tile);
        if (removableTiles.Count == 0)
            return;
        removableTiles[Random.Range(0, removableTiles.Count)].SetActiveFloor(false);
        MissingTileCount++;
    }

    private bool KeepsArenaConnected(EndlessFloorTile removed)
    {
        var reached = new HashSet<EndlessFloorTile> { entranceTile };
        var pending = new Queue<EndlessFloorTile>();
        pending.Enqueue(entranceTile);
        while (pending.Count > 0)
        {
            EndlessFloorTile from = pending.Dequeue();
            foreach (EndlessFloorTile tile in arenaTiles)
            {
                if (tile == null || tile == removed || !tile.IsActive || reached.Contains(tile)) continue;
                Vector3 difference = tile.Center - from.Center;
                bool adjoining = (Mathf.Abs(difference.x) < 0.1f && Mathf.Abs(difference.z) <= (tile.Size.y + from.Size.y) * 0.5f + 0.1f) ||
                                 (Mathf.Abs(difference.z) < 0.1f && Mathf.Abs(difference.x) <= (tile.Size.x + from.Size.x) * 0.5f + 0.1f);
                if (!adjoining) continue;
                reached.Add(tile);
                pending.Enqueue(tile);
            }
        }
        foreach (EndlessFloorTile tile in arenaTiles)
            if (tile != null && tile != removed && tile.IsActive && !reached.Contains(tile)) return false;
        return true;
    }

    private void UpdateLevelPanels()
    {
        foreach (TMP_Text panel in levelPanels)
            if (panel != null && panel != timerPanel) panel.text = string.Format(levelTextFormat, CurrentLevel);
    }

    private void UpdateTimerPanel()
    {
        int seconds = Mathf.Max(0, Mathf.CeilToInt(RemainingSeconds));
        if (timerPanel == null || seconds == displayedSeconds)
            return;
        displayedSeconds = seconds;
        timerPanel.text = $"{seconds / 60:00}:{seconds % 60:00}";
    }

    private void OnDisable()
    {
        RoundEnded?.Invoke();
        GameOverActive = false;
        if (player != null)
        {
            player.Died -= OnPlayerDied;
            player.AutomaticRespawn = true;
        }
        if (lifeRecovery != null) StopCoroutine(lifeRecovery);
        lifeRecovery = null;
        Phase = EndlessPhase.Stopped;
        if (advanceLevel != null) StopCoroutine(advanceLevel);
        advanceLevel = null;
        if (elevatorAudio != null)
        {
            elevatorAudio.StopEffects();
            elevatorAudio.StopRoundMusic();
        }
        ClearRound();
    }
}
