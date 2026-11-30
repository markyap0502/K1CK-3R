using System;
using System.Collections;
using UnityEngine;
using UnityEngine.AI;

[DisallowMultipleComponent]
public sealed class EndlessRoofTile : MonoBehaviour
{
    [SerializeField] private EndlessFloorTile floorBelow;
    [SerializeField] private Transform middlePlatform;
    [SerializeField] private bool allowSpawning = true;
    [SerializeField, Min(0.1f)] private float loweringDuration = 0.7f;
    [SerializeField, Min(0.1f)] private float objectDropOpenDuration = 0.8f;
    [SerializeField, Tooltip("Mirrors the availability of the linked floor tile at runtime.")]
    private bool floorBelowActive = true;

    public bool IsBusy { get; private set; }
    public bool CanSpawn => allowSpawning && middlePlatform != null && platformRenderer != null &&
        floorBelow != null && floorBelow.CanSpawn && !IsBusy;
    public bool FloorBelowActive => floorBelowActive;
    public EndlessFloorTile FloorBelow => floorBelow;
    public Vector3 LandingPosition => floorBelow.Center;
    public Vector3 SpawnPosition => new Vector3(platformRenderer.bounds.center.x, platformRenderer.bounds.max.y,
        platformRenderer.bounds.center.z);

    private Renderer platformRenderer;
    private Vector3 homePosition;
    private Coroutine delivery;
    private bool droppingObject;
    private bool homePlatformActive;

    private void Awake()
    {
        if (middlePlatform != null)
        {
            homePosition = middlePlatform.localPosition;
            homePlatformActive = middlePlatform.gameObject.activeSelf;
            platformRenderer = middlePlatform.GetComponent<Renderer>();
        }
    }

    private void OnEnable()
    {
        if (floorBelow != null)
            floorBelow.AvailabilityChanged += RefreshFloor;
        RefreshFloor();
    }

    private void RefreshFloor() => floorBelowActive = floorBelow != null && floorBelow.IsActive;

    public void LowerEnemy(EnemyGrunt enemy, Transform player, Action<EnemyGrunt> completed)
    {
        IsBusy = true;
        delivery = StartCoroutine(Lower(enemy, player, completed));
    }

    public bool DropObject(RoundObjectPool pool)
    {
        if (!CanSpawn || pool == null) return false;
        Vector3 position = SpawnPosition + Vector3.up * 0.05f;
        IsBusy = true;
        droppingObject = true;
        middlePlatform.gameObject.SetActive(false);
        PooledRoundObject prop = pool.SpawnRandom(position, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f), LandingPosition.y - 2.5f);
        if (prop == null)
        {
            CancelDelivery();
            return false;
        }
        delivery = StartCoroutine(CloseObjectDrop());
        return true;
    }

    private IEnumerator CloseObjectDrop()
    {
        yield return new WaitForSeconds(objectDropOpenDuration);
        middlePlatform.gameObject.SetActive(homePlatformActive);
        droppingObject = false;
        IsBusy = false;
        delivery = null;
    }

    public void CancelObjectDrop()
    {
        if (droppingObject) CancelDelivery();
    }

    private IEnumerator Lower(EnemyGrunt enemy, Transform player, Action<EnemyGrunt> completed)
    {
        Vector3 start = middlePlatform.position;
        Vector3 surface = SpawnPosition;
        float topOffset = surface.y - start.y;
        Vector3 destination = new Vector3(start.x, floorBelow.Center.y + 0.025f - topOffset, start.z);
        CapsuleCollider capsule = enemy.GetComponent<CapsuleCollider>();
        float sole = (capsule.center.y - capsule.height * 0.5f) * Mathf.Abs(enemy.transform.lossyScale.y);
        float elapsed = 0f;
        while (elapsed < loweringDuration && enemy != null && enemy.gameObject.activeInHierarchy && !enemy.IsDead)
        {
            elapsed += Time.deltaTime;
            float blend = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / Mathf.Max(0.1f, loweringDuration)));
            middlePlatform.position = Vector3.Lerp(start, destination, blend);
            Vector3 foot = SpawnPosition;
            enemy.transform.position = foot - Vector3.up * sole;
            yield return null;
        }
        middlePlatform.localPosition = homePosition;
        IsBusy = false;
        delivery = null;
        if (enemy != null && enemy.gameObject.activeInHierarchy && !enemy.IsDead && floorBelow.CanSpawn)
        {
            Vector3 landing = floorBelow.Center - Vector3.up * sole;
            var agent = enemy.GetComponent<NavMeshAgent>();
            var filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = agent.areaMask };
            if (NavMesh.SamplePosition(landing, out NavMeshHit hit, 0.5f, filter))
                landing = hit.position;
            enemy.transform.position = landing;
            Physics.SyncTransforms();
            enemy.CompleteDeployment(player);
        }
        completed?.Invoke(enemy);
    }

    public void CancelDelivery()
    {
        if (delivery != null)
            StopCoroutine(delivery);
        delivery = null;
        IsBusy = false;
        droppingObject = false;
        if (middlePlatform != null)
        {
            middlePlatform.localPosition = homePosition;
            middlePlatform.gameObject.SetActive(homePlatformActive);
        }
    }

    private void OnDisable()
    {
        if (floorBelow != null)
            floorBelow.AvailabilityChanged -= RefreshFloor;
        CancelDelivery();
    }
}
