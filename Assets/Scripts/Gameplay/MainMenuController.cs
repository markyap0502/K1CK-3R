using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

[DisallowMultipleComponent]
public sealed class MainMenuController : MonoBehaviour
{
    [SerializeField] private GameObject homeRoot;
    [SerializeField] private GameObject playRoot;
    [SerializeField] private GameObject settingsRoot;
    [SerializeField] private GameObject quitRoot;
    [SerializeField] private GameObject multiplayerRoot;
    [SerializeField] private Button multiplayerButton;
    [SerializeField] private MainMenuPvpPanel multiplayerPanel;
    [SerializeField] private GameObject[] homePresentation;
    [SerializeField] private CanvasGroup menuInteractions;
    [SerializeField] private TMP_Text loadingLabel;
    [SerializeField] private Button playButton;
    [SerializeField] private Button settingsButton;
    [SerializeField] private Button quitButton;
    [SerializeField] private Button tutorialButton;
    [SerializeField] private Button endlessButton;
    [SerializeField] private Button playBackButton;
    [SerializeField] private Button settingsBackButton;
    [SerializeField] private Button confirmQuitButton;
    [SerializeField] private Button cancelQuitButton;

    private GameObject currentScreen;

    private void Awake()
    {
        playButton.onClick.AddListener(ShowPlay);
        settingsButton.onClick.AddListener(ShowSettings);
        quitButton.onClick.AddListener(ShowQuit);
        tutorialButton.onClick.AddListener(LaunchTutorial);
        endlessButton.onClick.AddListener(LaunchEndless);
        playBackButton.onClick.AddListener(ShowHome);
        settingsBackButton.onClick.AddListener(ShowHome);
        confirmQuitButton.onClick.AddListener(ConfirmQuit);
        cancelQuitButton.onClick.AddListener(ShowHome);
        if (multiplayerButton != null) multiplayerButton.onClick.AddListener(ShowMultiplayer);
        if (WebPlayController.IsWebPlayer)
        {
            quitButton.gameObject.SetActive(false);
            // Centre the remaining home actions after removing the browser's desktop Quit option.
            ((RectTransform)playButton.transform).anchoredPosition = new Vector2(0f, 65f);
            ((RectTransform)settingsButton.transform).anchoredPosition = new Vector2(0f, -65f);
        }
        loadingLabel.text = string.Empty;
        Show(homeRoot, playButton, true);
    }

    private void Start()
    {
        var session = Kicker.Pvp.PvpNetworkSession.Instance;
        if (session != null && (session.Busy || session.Room != null || !string.IsNullOrEmpty(session.Error))) ShowMultiplayer();
        else Select(playButton);
    }

    private void Update()
    {
        if (GameSceneManager.IsLoading || WebPlayController.InputBlocked) return;
        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
        {
            if (currentScreen == multiplayerRoot && multiplayerPanel != null) multiplayerPanel.Back();
            else if (currentScreen == homeRoot) { if (!WebPlayController.IsWebPlayer) ShowQuit(); }
            else ShowHome();
        }
    }

    public void ShowHome() => Show(homeRoot, playButton);
    public void ShowPlay() => Show(playRoot, tutorialButton);
    public void ShowSettings() => Show(settingsRoot, settingsBackButton);
    public void ShowQuit()
    {
        if (!WebPlayController.IsWebPlayer) Show(quitRoot, cancelQuitButton);
    }
    public void ShowMultiplayer()
    {
        if (multiplayerRoot == null) return;
        Show(multiplayerRoot, null);
        multiplayerPanel.Open();
    }

    private void Show(GameObject screen, Button selected, bool initializing = false)
    {
        if (GameSceneManager.IsLoading && !initializing) return;
        homeRoot.SetActive(screen == homeRoot);
        playRoot.SetActive(screen == playRoot);
        settingsRoot.SetActive(screen == settingsRoot);
        quitRoot.SetActive(screen == quitRoot);
        if (multiplayerRoot != null) multiplayerRoot.SetActive(screen == multiplayerRoot);
        foreach (GameObject item in homePresentation)
            if (item != null) item.SetActive(screen == homeRoot);
        currentScreen = screen;
        Select(selected);
    }

    private static void Select(Button button)
    {
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(button != null ? button.gameObject : null);
    }

    private void LaunchTutorial()
    {
        if (GameSceneManager.Instance.GoToTutorial()) ShowLoading();
    }

    private void LaunchEndless()
    {
        if (GameSceneManager.Instance.GoToEndless()) ShowLoading();
    }

    private void ShowLoading()
    {
        menuInteractions.interactable = false;
        loadingLabel.text = "LOADING...";
    }

    private void ConfirmQuit()
    {
        if (WebPlayController.IsWebPlayer) return;
        GameSceneManager.Instance.QuitGame();
        menuInteractions.interactable = false;
    }
}
