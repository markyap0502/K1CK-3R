using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

[DisallowMultipleComponent]
public sealed class EndlessGameUI : MonoBehaviour
{
    [SerializeField] private EndlessLevelController level;
    [SerializeField] private PlayerKick playerKick;
    [SerializeField] private GameObject hudRoot;
    [SerializeField] private TMP_Text livesText;
    [SerializeField] private Slider powerMeter;
    [SerializeField] private Gradient powerMeterColors = new Gradient
    {
        colorKeys = new[]
        {
            new GradientColorKey(new Color(0.15f, 1f, 0.2f), 0f),
            new GradientColorKey(new Color(1f, 0.9f, 0.1f), 0.5f),
            new GradientColorKey(new Color(1f, 0.12f, 0.08f), 1f)
        },
        alphaKeys = new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) }
    };
    [SerializeField] private GameObject gameOverRoot;
    [SerializeField] private TMP_Text floorText;
    [SerializeField] private TMP_Text bestFloorText;
    [SerializeField] private Button restartButton;
    [SerializeField] private Button quitButton;

    private int displayedLives = -1;
    private bool showingGameOver;
    private bool leavingScene;
    private Image powerFill;

    private void Awake()
    {
        gameOverRoot.SetActive(false);
        powerFill = powerMeter.fillRect.GetComponent<Image>();
        restartButton.onClick.AddListener(Restart);
        quitButton.onClick.AddListener(QuitToMenu);
    }

    private void LateUpdate()
    {
        if (level == null || playerKick == null || leavingScene) return;
        if (displayedLives != level.LivesRemaining)
        {
            displayedLives = level.LivesRemaining;
            livesText.text = $"LIVES  {displayedLives:00}";
        }

        float powerFraction = playerKick.FlyingKickPowerFraction;
        powerMeter.SetValueWithoutNotify(powerFraction);
        powerFill.color = powerMeterColors.Evaluate(powerFraction);
        hudRoot.SetActive(!showingGameOver && !PauseMenuController.IsPaused);
        if (level.Phase == EndlessPhase.GameOver && !showingGameOver)
            ShowGameOver();
    }

    public void ShowGameOver()
    {
        if (showingGameOver) return;
        showingGameOver = true;
        floorText.text = $"FLOOR REACHED  {level.CurrentLevel:00}";
        bestFloorText.text = $"BEST FLOOR  {level.HighestFloor:00}";
        hudRoot.SetActive(false);
        gameOverRoot.SetActive(true);
        Time.timeScale = 0f;
        AudioListener.pause = true;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        if (EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(restartButton.gameObject);
    }

    public void Restart() => LeaveGame(true);

    public void QuitToMenu() => LeaveGame(false);

    private void LeaveGame(bool restart)
    {
        if (leavingScene) return;
        leavingScene = restart ? GameSceneManager.Instance.RestartCurrentScene() : GameSceneManager.Instance.GoToMainMenu();
    }

    private void OnDisable()
    {
        if (!showingGameOver) return;
        Time.timeScale = 1f;
        AudioListener.pause = false;
    }
}
