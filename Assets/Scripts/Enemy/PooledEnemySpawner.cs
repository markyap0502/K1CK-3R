using UnityEngine;

[DisallowMultipleComponent]
public sealed class PooledEnemySpawner : MonoBehaviour
{
    [SerializeField] private EnemyPool pool;
    [SerializeField] private Transform playerTarget;
    [SerializeField] private bool spawnOnStart = true;
    [SerializeField] private bool spawnAsDummy;
    [SerializeField, Min(0f)] private float spawnDelayAfterKick = 5f;

    public EnemyGrunt CurrentEnemy { get; private set; }

    private bool started;
    private bool spawnScheduled;
    private float spawnAt;

    private void Start()
    {
        started = true;
        if (spawnOnStart)
        {
            ScheduleSpawn(0f);
            TrySpawn();
        }
    }

    private void OnEnable()
    {
        if (started && CurrentEnemy != null && !CurrentEnemy.IsDead)
            Subscribe();
    }

    private void Update()
    {
        if (spawnScheduled && Time.time >= spawnAt)
            TrySpawn();
    }

    private void ScheduleSpawn(float delay)
    {
        spawnScheduled = true;
        spawnAt = Time.time + delay;
    }

    private void TrySpawn()
    {
        if (pool == null)
            foreach (EnemyPool candidate in FindObjectsByType<EnemyPool>(FindObjectsSortMode.None))
                if (candidate.gameObject.scene == gameObject.scene)
                {
                    pool = candidate;
                    break;
                }

        EnemyGrunt enemy = pool != null
            ? pool.SpawnEnemy(transform.position, transform.rotation, playerTarget, spawnAsDummy)
            : null;
        if (enemy == null)
        {
            // Retry if the scene's pool is created or activated after this spawner.
            ScheduleSpawn(0.5f);
            return;
        }

        Unsubscribe();
        CurrentEnemy = enemy;
        Subscribe();
        spawnScheduled = false;
    }

    private void Subscribe()
    {
        Unsubscribe();
        if (CurrentEnemy == null)
            return;
        CurrentEnemy.Kicked += OnEnemyKicked;
        CurrentEnemy.Died += OnEnemyDied;
    }

    private void Unsubscribe()
    {
        if (CurrentEnemy == null)
            return;
        CurrentEnemy.Kicked -= OnEnemyKicked;
        CurrentEnemy.Died -= OnEnemyDied;
    }

    private void OnEnemyKicked(EnemyStateMachine enemy)
    {
        if (enemy != CurrentEnemy)
            return;
        Unsubscribe();
        CurrentEnemy = null;
        ScheduleSpawn(spawnDelayAfterKick);
    }

    private void OnEnemyDied(EnemyStateMachine enemy)
    {
        if (enemy != CurrentEnemy)
            return;
        Unsubscribe();
        CurrentEnemy = null;
    }

    private void OnDisable()
    {
        Unsubscribe();
    }
}
