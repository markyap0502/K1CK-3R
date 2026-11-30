using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

[DisallowMultipleComponent]
public sealed class TutorialSurvivalController : MonoBehaviour
{
    private enum Phase { WaitingForEntry, ClosingGate, Surviving, Respawning, Completed }

    [Header("Arena")]
    [SerializeField] private PlayerRagdoll player;
    [SerializeField] private BoxCollider entryArea;
    [SerializeField] private EnemyControlledWindowBars arenaGate;
    [SerializeField] private Transform respawnPoint;
    [SerializeField] private EnemyPool enemyPool;
    [SerializeField] private EndlessRoofTile[] roofTiles;
    [SerializeField] private TMP_Text timerPanel;
    [SerializeField, Min(1f)] private float survivalDuration = 30f;
    [SerializeField, Min(1)] private int enemyLimit = 3;
    [SerializeField, Min(0f)] private float minimumSpawnDistance = 3f;

    [Header("Music")]
    [SerializeField] private AudioSource tutorialMusic;
    [SerializeField] private AudioSource roundMusic;
    [SerializeField, Min(0f)] private float tutorialFadeIn = 0.6f;
    [SerializeField, Min(0f)] private float tutorialFadeOut = 0.45f;

    [Header("Player UI")]
    [SerializeField] private PlayerKick playerKick;
    [SerializeField] private GameObject hudRoot;
    [SerializeField] private Slider powerMeter;
    [SerializeField] private Gradient powerMeterColors = new Gradient
    {
        colorKeys = new[] { new GradientColorKey(new Color(0.15f, 1f, 0.2f), 0f),
            new GradientColorKey(new Color(1f, 0.9f, 0.1f), 0.5f),
            new GradientColorKey(new Color(1f, 0.12f, 0.08f), 1f) },
        alphaKeys = new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) }
    };
    [SerializeField] private GameObject completionRoot;
    [SerializeField] private Button mainMenuButton;

    public float RemainingSeconds { get; private set; }
    public static bool CompletionActive => instance != null && instance.phase == Phase.Completed;

    private static TutorialSurvivalController instance;
    private readonly HashSet<EnemyGrunt> liveEnemies = new();
    private readonly HashSet<EnemyGrunt> roundEnemies = new();
    private readonly List<EndlessRoofTile> candidates = new();
    private Phase phase;
    private bool filling;
    private bool originalAutomaticRespawn;
    private bool leaving;
    private float musicVolume;
    private float musicGain = 1f;
    private int displayedSeconds = -1;
    private Image powerFill;

    private void Awake()
    {
        instance = this;
        originalAutomaticRespawn = player.AutomaticRespawn;
        RemainingSeconds = survivalDuration;
        completionRoot.SetActive(false);
        mainMenuButton.onClick.AddListener(ReturnToMainMenu);
        powerFill = powerMeter.fillRect.GetComponent<Image>();
        musicVolume = tutorialMusic.volume;
        tutorialMusic.loop = true;
        tutorialMusic.spatialBlend = 0f;
        roundMusic.playOnAwake = false;
        roundMusic.loop = false;
        roundMusic.spatialBlend = 0f;
        player.Died += OnPlayerDied;
        UpdateTimer();
    }

    private void Start()
    {
        if (!tutorialMusic.isPlaying) tutorialMusic.Play();
    }

    private void Update()
    {
        if (PauseMenuController.IsPaused || GameSceneManager.IsLoading) return;
        UpdateMusic();
        if (phase == Phase.WaitingForEntry && !player.IsKnockedDown &&
            entryArea.bounds.Contains(player.transform.position + Vector3.up * 0.5f))
        {
            player.AutomaticRespawn = false;
            player.GetComponent<PlayerHealth>().RestoreHealth();
            arenaGate.CloseGate();
            phase = Phase.ClosingGate;
        }
        if (phase == Phase.ClosingGate && arenaGate.IsClosed && !player.IsDead)
            StartRound();
        if (phase != Phase.Surviving || player.IsDead) return;
        RemainingSeconds = Mathf.Max(0f, RemainingSeconds - Time.deltaTime);
        UpdateTimer();
        if (RemainingSeconds <= 0f) CompleteTutorial();
        else FillEnemies();
    }

    private void LateUpdate()
    {
        float fraction = playerKick.FlyingKickPowerFraction;
        powerMeter.SetValueWithoutNotify(fraction);
        powerFill.color = powerMeterColors.Evaluate(fraction);
        hudRoot.SetActive(phase != Phase.Completed && !PauseMenuController.IsPaused);
    }

    private void StartRound()
    {
        phase = Phase.Surviving;
        RemainingSeconds = survivalDuration;
        UpdateTimer();
        roundMusic.Stop();
        roundMusic.Play();
        FillEnemies();
    }

    private void FillEnemies()
    {
        if (filling || phase != Phase.Surviving || player.IsDead) return;
        filling = true;
        try
        {
            liveEnemies.RemoveWhere(e => e == null || e.IsDead || !e.gameObject.activeInHierarchy);
            while (liveEnemies.Count < enemyLimit)
            {
                candidates.Clear();
                foreach (EndlessRoofTile roof in roofTiles)
                    if (roof != null && roof.CanSpawn && LandingClear(roof.LandingPosition)) candidates.Add(roof);
                if (candidates.Count == 0) break;
                EndlessRoofTile selected = candidates[Random.Range(0, candidates.Count)];
                Vector3 direction = Vector3.ProjectOnPlane(player.FollowPosition - selected.LandingPosition, Vector3.up);
                Quaternion rotation = direction.sqrMagnitude > 0.001f ? Quaternion.LookRotation(direction) : Quaternion.identity;
                EnemyGrunt enemy = enemyPool.SpawnEnemy(selected.SpawnPosition, rotation, player.transform, false, true);
                if (enemy == null) break;
                liveEnemies.Add(enemy);
                roundEnemies.Add(enemy);
                enemy.Died += OnEnemyDied;
                selected.LowerEnemy(enemy, player.transform, OnDeliveryCompleted);
            }
        }
        finally { filling = false; }
    }

    private bool LandingClear(Vector3 position)
    {
        if (Vector3.ProjectOnPlane(position - player.FollowPosition, Vector3.up).sqrMagnitude <
            minimumSpawnDistance * minimumSpawnDistance) return false;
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
        // Dead enemies finish their own pooled lifetime and may later be reused elsewhere.
        roundEnemies.Remove(enemy);
        FillEnemies();
    }

    private void OnPlayerDied(PlayerRagdoll source)
    {
        if (source != player || (phase != Phase.Surviving && phase != Phase.ClosingGate)) return;
        phase = Phase.Respawning;
        roundMusic.Stop();
        ClearEnemies(true);
        StartCoroutine(Retry());
    }

    private IEnumerator Retry()
    {
        yield return new WaitForSeconds(player.RespawnDelay);
        player.RespawnAt(respawnPoint.position, respawnPoint.rotation);
        StartRound();
    }

    private void CompleteTutorial()
    {
        phase = Phase.Completed;
        roundMusic.Stop();
        ClearEnemies(true);
        arenaGate.OpenGate();
        hudRoot.SetActive(false);
        completionRoot.SetActive(true);
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(mainMenuButton.gameObject);
    }

    private void ClearEnemies(bool explode)
    {
        foreach (EndlessRoofTile roof in roofTiles) if (roof != null) roof.CancelDelivery();
        foreach (EnemyGrunt enemy in roundEnemies)
        {
            if (enemy == null) continue;
            enemy.Died -= OnEnemyDied;
            if (!enemy.gameObject.activeInHierarchy) continue;
            if (explode) { if (!enemy.IsDead) enemy.Die(true); }
            else if (enemy.PoolOwner == enemyPool) enemyPool.ReturnEnemy(enemy);
        }
        liveEnemies.Clear();
        roundEnemies.Clear();
    }

    private void UpdateMusic()
    {
        bool playTutorial = phase != Phase.Surviving;
        if (playTutorial && !tutorialMusic.isPlaying) tutorialMusic.Play();
        float duration = playTutorial ? tutorialFadeIn : tutorialFadeOut;
        musicGain = duration <= 0f ? (playTutorial ? 1f : 0f) :
            Mathf.MoveTowards(musicGain, playTutorial ? 1f : 0f, Time.unscaledDeltaTime / duration);
        tutorialMusic.volume = musicVolume * Mathf.SmoothStep(0f, 1f, musicGain);
        if (!playTutorial && musicGain <= 0f) tutorialMusic.Stop();
    }

    private void UpdateTimer()
    {
        int seconds = Mathf.CeilToInt(RemainingSeconds);
        if (seconds == displayedSeconds) return;
        displayedSeconds = seconds;
        timerPanel.text = $"{seconds / 60:00}:{seconds % 60:00}";
    }

    private void ReturnToMainMenu()
    {
        if (!leaving) leaving = GameSceneManager.Instance.GoToMainMenu();
    }

    private void OnDisable()
    {
        StopAllCoroutines();
        if (player != null)
        {
            player.Died -= OnPlayerDied;
            player.AutomaticRespawn = originalAutomaticRespawn;
        }
        ClearEnemies(false);
        if (roundMusic != null) roundMusic.Stop();
        if (instance == this) instance = null;
    }
}
