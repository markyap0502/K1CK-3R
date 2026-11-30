using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

[DefaultExecutionOrder(-100)]
[DisallowMultipleComponent]
public sealed class EnemyPool : MonoBehaviour
{
    [SerializeField] private EnemyGrunt enemyPrefab;
    [SerializeField] private PooledExplosion explosionPrefab;
    [SerializeField] private bool spawnAsDummy;
    [SerializeField, Min(0)] private int prewarmEnemies = 5;
    [SerializeField, Min(0)] private int prewarmExplosions = 5;
    [SerializeField, Min(1)] private int maximumRetainedEnemies = 30;
    [SerializeField, Min(1)] private int maximumRetainedExplosions = 30;
    [Header("Scene Enemy Discovery")]
    [SerializeField] private bool automaticallyIncludeSceneEnemies = true;
    [SerializeField, Min(0.1f), Tooltip("Fallback scan for newly created inactive enemies. Active enemies are registered immediately when enabled.")]
    private float discoveryInterval = 1f;

    public static EnemyPool Instance { get; private set; }
    public int AvailableEnemies => availableEnemies.Count;
    public int ManagedEnemies => ownedEnemies.Count;
    public int AvailableExplosions => explosions.Count;

    private readonly Queue<EnemyGrunt> enemies = new();
    private readonly HashSet<EnemyGrunt> availableEnemies = new();
    private readonly Queue<PooledExplosion> explosions = new();
    private readonly HashSet<EnemyGrunt> ownedEnemies = new();
    private readonly HashSet<EnemyGrunt> activeEnemies = new();
    private readonly HashSet<PooledExplosion> ownedExplosions = new();
    private readonly HashSet<PooledExplosion> activeExplosions = new();
    private Transform storage;
    private bool shuttingDown;
    private float nextDiscovery;

    private void Awake()
    {
        if (Instance == null)
            Instance = this;
        var holder = new GameObject("Inactive Pooled Objects");
        holder.transform.SetParent(transform, false);
        holder.SetActive(false);
        storage = holder.transform;
        if (enemyPrefab != null)
            for (int i = 0; i < Mathf.Min(prewarmEnemies, maximumRetainedEnemies); i++)
                StoreEnemy(CreateEnemy());
        if (explosionPrefab != null)
            for (int i = 0; i < Mathf.Min(prewarmExplosions, maximumRetainedExplosions); i++)
                explosions.Enqueue(CreateExplosion());
    }

    private void OnEnable()
    {
        EnemyGrunt.InstanceEnabled += OnEnemyEnabled;
        SceneManager.sceneLoaded += OnSceneLoaded;
        if (storage != null)
            DiscoverSceneEnemies();
    }

    private void OnDisable()
    {
        EnemyGrunt.InstanceEnabled -= OnEnemyEnabled;
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    private void Update()
    {
        if (automaticallyIncludeSceneEnemies && Time.unscaledTime >= nextDiscovery)
            DiscoverSceneEnemies();
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (scene == gameObject.scene)
            DiscoverSceneEnemies();
    }

    private void OnEnemyEnabled(EnemyGrunt enemy)
    {
        if (!CanDiscover(enemy))
            return;
        RegisterSceneEnemy(enemy);
    }

    private bool CanDiscover(EnemyGrunt enemy)
    {
        return automaticallyIncludeSceneEnemies && !shuttingDown && isActiveAndEnabled && storage != null &&
               enemy != null && enemy.gameObject.scene == gameObject.scene &&
               !enemy.transform.IsChildOf(storage) &&
               (enemy.PoolOwner == null || enemy.PoolOwner == this);
    }

    public void DiscoverSceneEnemies()
    {
        if (!automaticallyIncludeSceneEnemies || shuttingDown || storage == null)
            return;
        nextDiscovery = Time.unscaledTime + Mathf.Max(0.1f, discoveryInterval);
        ownedEnemies.RemoveWhere(enemy => enemy == null);
        activeEnemies.RemoveWhere(enemy => enemy == null);
        availableEnemies.RemoveWhere(enemy => enemy == null);
        // This only returns live scene instances, including inactive ones, never prefab assets.
        foreach (EnemyGrunt enemy in FindObjectsByType<EnemyGrunt>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (CanDiscover(enemy))
                RegisterSceneEnemy(enemy);
    }

    private void StoreEnemy(EnemyGrunt enemy)
    {
        if (availableEnemies.Add(enemy))
            enemies.Enqueue(enemy);
    }

    private EnemyGrunt CreateEnemy()
    {
        EnemyGrunt enemy = Instantiate(enemyPrefab, storage);
        enemy.gameObject.SetActive(false);
        enemy.GetComponent<RagdollDeathEffects>()?.Prewarm();
        enemy.PoolOwner = this;
        ownedEnemies.Add(enemy);
        return enemy;
    }

    private PooledExplosion CreateExplosion()
    {
        PooledExplosion effect = Instantiate(explosionPrefab, storage);
        effect.Prewarm();
        effect.gameObject.SetActive(false);
        ownedExplosions.Add(effect);
        return effect;
    }

    public EnemyGrunt SpawnEnemy(Vector3 position, Quaternion rotation, Transform target = null, bool? dummyOverride = null, bool startIdle = false)
    {
        if (shuttingDown || !gameObject.activeInHierarchy || enemyPrefab == null)
            return null;
        EnemyGrunt enemy = null;
        while (enemies.Count > 0 && enemy == null)
        {
            EnemyGrunt candidate = enemies.Dequeue();
            if (candidate != null && availableEnemies.Remove(candidate))
                enemy = candidate;
        }
        if (enemy == null)
            enemy = CreateEnemy();
        enemy.PoolOwner = this;
        enemy.GetComponent<UnityEngine.AI.NavMeshAgent>().enabled = false;
        enemy.transform.SetParent(transform, false);
        enemy.transform.SetPositionAndRotation(position, rotation);
        activeEnemies.Add(enemy);
        enemy.gameObject.SetActive(true);
        enemy.ResetForPoolSpawn(target, dummyOverride ?? spawnAsDummy, startIdle);
        return enemy;
    }

    public void RegisterSceneEnemy(EnemyGrunt enemy)
    {
        if (enemy == null || shuttingDown || (enemy.PoolOwner != null && enemy.PoolOwner != this))
            return;
        enemy.PoolOwner = this;
        ownedEnemies.Add(enemy);
        // Discovery adopts ownership without resetting or moving a placed/spawned enemy.
        // Inactive scene placements stay reserved until they are enabled, not handed out by SpawnEnemy.
        if (enemy.gameObject.activeInHierarchy && (storage == null || !enemy.transform.IsChildOf(storage)))
        {
            availableEnemies.Remove(enemy);
            activeEnemies.Add(enemy);
        }
    }

    public void ReturnEnemy(EnemyGrunt enemy)
    {
        if (enemy == null || shuttingDown || !activeEnemies.Remove(enemy))
            return;
        enemy.PrepareForPoolReturn();
        enemy.gameObject.SetActive(false);
        enemy.transform.SetParent(storage, false);
        if (availableEnemies.Count < maximumRetainedEnemies)
            StoreEnemy(enemy);
        else
        {
            ownedEnemies.Remove(enemy);
            Destroy(enemy.gameObject);
        }
    }

    public PooledExplosion SpawnExplosion(Vector3 position, Quaternion rotation, float scale = 1f, float lifetime = 8f)
    {
        if (shuttingDown || !gameObject.activeInHierarchy || explosionPrefab == null)
            return null;
        PooledExplosion effect = null;
        while (explosions.Count > 0 && effect == null)
            effect = explosions.Dequeue();
        if (effect == null)
            effect = CreateExplosion();
        effect.transform.SetParent(transform, false);
        effect.transform.SetPositionAndRotation(position, rotation);
        effect.transform.localScale = explosionPrefab.transform.localScale * scale;
        activeExplosions.Add(effect);
        effect.gameObject.SetActive(true);
        effect.Play(this, lifetime);
        return effect;
    }

    public void ReturnExplosion(PooledExplosion effect)
    {
        if (effect == null || shuttingDown || !activeExplosions.Remove(effect))
            return;
        effect.StopAndClear();
        effect.gameObject.SetActive(false);
        effect.transform.SetParent(storage, false);
        if (explosions.Count < maximumRetainedExplosions)
            explosions.Enqueue(effect);
        else
        {
            ownedExplosions.Remove(effect);
            Destroy(effect.gameObject);
        }
    }

    private void OnDestroy()
    {
        shuttingDown = true;
        if (Instance == this)
            Instance = null;
        foreach (EnemyGrunt enemy in ownedEnemies.ToArray())
            if (enemy != null)
                Destroy(enemy.gameObject);
        foreach (PooledExplosion effect in ownedExplosions.ToArray())
            if (effect != null)
                Destroy(effect.gameObject);
    }
}
