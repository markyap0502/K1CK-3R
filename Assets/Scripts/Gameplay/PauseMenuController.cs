using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

[DefaultExecutionOrder(-200)]
[DisallowMultipleComponent]
public sealed class PauseMenuController : MonoBehaviour
{
    [SerializeField] private GameObject menuRoot;
    [SerializeField] private Button resumeButton;
    [SerializeField] private Button quitButton;
    [SerializeField] private AudioMixer mixer;
    private static PauseMenuController instance;
    public static bool HasMenu => instance != null && instance.isActiveAndEnabled;
    public static bool IsPaused => HasMenu && instance.paused;
    public static bool GameplayBlocked => WebPlayController.InputBlocked || GameSceneManager.IsLoading || EndlessLevelController.GameOverActive || TutorialSurvivalController.CompletionActive ||
        (HasMenu && (instance.paused || instance.leavingScene || instance.resumeFrame == Time.frameCount));

    private bool paused;
    private bool leavingScene;
    private float previousTimeScale = 1f;
    private bool previousAudioPause;
    private int resumeFrame = -1;
    private readonly Dictionary<AudioSource, bool> musicPauseOverrides = new();

    private void Awake()
    {
        instance = this;
        menuRoot.SetActive(false);
        resumeButton.onClick.AddListener(Resume);
        if (WebPlayController.IsWebPlayer && resumeButton.GetComponent<WebPlayGestureButton>() == null)
            resumeButton.gameObject.AddComponent<WebPlayGestureButton>();
        quitButton.onClick.AddListener(QuitToMenu);
    }

    private void Update()
    {
        if (WebPlayController.PauseHandledThisFrame || WebPlayController.InputBlocked || leavingScene || GameSceneManager.IsLoading || EndlessLevelController.GameOverActive || TutorialSurvivalController.CompletionActive) return;
        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
        {
            if (paused) Resume();
            else Pause();
        }
    }

    public void ToggleBrowserPause(bool forceOpen)
    {
        if (paused && !forceOpen) Resume();
        else
        {
            Pause();
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(resumeButton.gameObject);
        }
    }

    public void Pause()
    {
        if (paused || leavingScene || GameSceneManager.IsLoading || EndlessLevelController.GameOverActive || TutorialSurvivalController.CompletionActive) return;
        previousTimeScale = Time.timeScale;
        previousAudioPause = AudioListener.pause;
        paused = true;
        Time.timeScale = 0f;
        KeepBackgroundMusicPlaying();
        AudioListener.pause = true;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        menuRoot.SetActive(true);
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(resumeButton.gameObject);
    }

    public void Resume()
    {
        if (!paused || leavingScene) return;
        RestorePauseState();
        resumeFrame = Time.frameCount;
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
        PlayerPrefs.Save();
    }

    public void QuitToMenu()
    {
        if (leavingScene || GameSceneManager.IsLoading) return;
        RestorePauseState();
        leavingScene = GameSceneManager.Instance.GoToMainMenu();
        if (!leavingScene) Pause();
    }

    private void RestorePauseState()
    {
        if (paused)
        {
            Time.timeScale = previousTimeScale;
            AudioListener.pause = previousAudioPause;
        }
        foreach (var entry in musicPauseOverrides)
            if (entry.Key != null) entry.Key.ignoreListenerPause = entry.Value;
        musicPauseOverrides.Clear();
        paused = false;
        menuRoot.SetActive(false);
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
    }

    private void KeepBackgroundMusicPlaying()
    {
        if (mixer == null) return;
        AudioMixerGroup[] musicGroups = mixer.FindMatchingGroups("Music");
        foreach (AudioSource source in FindObjectsByType<AudioSource>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (source.outputAudioMixerGroup == null ||
                System.Array.IndexOf(musicGroups, source.outputAudioMixerGroup) < 0)
                continue;
            musicPauseOverrides[source] = source.ignoreListenerPause;
            source.ignoreListenerPause = true;
        }
    }

    private void OnDisable()
    {
        if (paused) RestorePauseState();
        if (instance == this) instance = null;
        PlayerPrefs.Save();
    }
}
