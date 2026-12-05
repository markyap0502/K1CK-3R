using System;
using System.Runtime.InteropServices;
using Kicker.Pvp;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

// Browser-only behavior. The persistent Game Services prefab owns this component.
[DefaultExecutionOrder(-900)]
[DisallowMultipleComponent]
public sealed class WebPlayController : MonoBehaviour
{
    public static bool IsWebPlayer
    {
        get
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return true;
#else
            return false;
#endif
        }
    }

    public static bool InputBlocked => instance != null &&
        (instance.awaitingInteraction || Time.frameCount <= instance.blockedThroughFrame);
    public static bool PauseHandledThisFrame => instance != null && instance.pauseHandledFrame == Time.frameCount;
    private static WebPlayController instance;
    private WebPlayView view;
    private PauseMenuController pauseMenu;
    private bool awaitingInteraction, capturePending, ownsPause, scenePending, interacted;
    private bool gameplay, multiplayer;
    private int blockedThroughFrame = -1;
    private int pauseHandledFrame = -1;
    private float captureAt, cursorGraceUntil;
#if UNITY_WEBGL && !UNITY_EDITOR
    private float copyAt;
    private Action<bool> clipboardCompleted;
    [DllImport("__Internal")] private static extern void KickerCopyText(string text);
    [DllImport("__Internal")] private static extern int KickerClipboardState();
    [DllImport("__Internal")] private static extern int KickerHasPointerLock();
#endif

    private static bool HasPointerLock
    {
        get
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return KickerHasPointerLock() == 1;
#else
            return Cursor.lockState == CursorLockMode.Locked;
#endif
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => instance = null;

    private void Awake()
    {
        if (!IsWebPlayer) { enabled = false; return; }
        if (instance != null && instance != this) { enabled = false; return; }
        instance = this;
        view = Instantiate(Resources.Load<GameObject>("Web Play UI"), transform).GetComponent<WebPlayView>();
        view.Initialize(this);
        SceneManager.sceneLoaded += SceneLoaded;
        SceneLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
    }

    private void SceneLoaded(Scene scene, LoadSceneMode mode)
    {
        gameplay = scene.name != "Main Menu";
        multiplayer = scene.name == "Multiplayer";
        ownsPause = false; pauseMenu = null; capturePending = false;
        scenePending = true;
        if (gameplay || !interacted) ShowGate(true);
        else HideGate();
    }

    private bool OtherMenuVisible => EndlessLevelController.GameOverActive || TutorialSurvivalController.CompletionActive ||
        PvpHud.MenuVisible || PauseMenuController.IsPaused && !ownsPause;

    private void Update()
    {
        PollClipboard();
        if (scenePending)
        {
            // Scene-loaded handlers restore time/audio first. All scene Awakes are complete here.
            scenePending = false;
            pauseMenu = FindFirstObjectByType<PauseMenuController>();
            if (awaitingInteraction) PauseSinglePlayer();
            cursorGraceUntil = Time.unscaledTime + 0.25f;
        }
        bool host = multiplayer && PvpNetworkSession.Instance != null && PvpNetworkSession.Instance.Manager.IsHost;
        view.SetHostReminder(host);
        view.SetPauseAvailable(gameplay && !OtherMenuVisible);
        if (GameSceneManager.IsLoading) return;
        // Pause has priority even when a click/capture prompt owns input and a single-player pause.
        if (gameplay && Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
        {
            OpenPauseMenu();
            return;
        }
        if (OtherMenuVisible)
        {
            if (awaitingInteraction) HideGate();
            cursorGraceUntil = Time.unscaledTime + 0.25f;
            return;
        }
        if (awaitingInteraction)
        {
            if (EventSystem.current != null && (EventSystem.current.currentSelectedGameObject == null ||
                !EventSystem.current.currentSelectedGameObject.transform.IsChildOf(view.transform)))
                EventSystem.current.SetSelectedGameObject(view.ActionButton.gameObject);
            if (capturePending)
            {
                if (Application.isFocused && HasPointerLock) FinishInteraction();
                else if (Time.unscaledTime - captureAt > 1.5f)
                {
                    capturePending = false;
                    view.Show(gameplay, false, multiplayer);
                }
            }
            else { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }
            return;
        }
        // Escape opens the existing settings/pause UI instead of putting a second prompt over it.
        if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame) return;
        if (gameplay && Time.unscaledTime >= cursorGraceUntil &&
            (!Application.isFocused || !HasPointerLock)) ShowGate(false);
    }

    public void OpenPauseMenu()
    {
        if (!gameplay || GameSceneManager.IsLoading || EndlessLevelController.GameOverActive || TutorialSurvivalController.CompletionActive) return;
        bool reveal = awaitingInteraction || ownsPause;
        HideGate();
        ownsPause = false;
        blockedThroughFrame = -1;
        pauseHandledFrame = Time.frameCount;
        view.SetPauseAvailable(false);
        if (multiplayer) PvpHud.ToggleBrowserPause(reveal);
        else if (pauseMenu != null) pauseMenu.ToggleBrowserPause(reveal);
    }

    private void ShowGate(bool enteringScene)
    {
        awaitingInteraction = true; capturePending = false;
        Cursor.lockState = CursorLockMode.None; Cursor.visible = true;
        view.Show(gameplay, enteringScene || !interacted, multiplayer);
        PauseSinglePlayer();
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(view.ActionButton.gameObject);
    }

    private void PauseSinglePlayer()
    {
        if (!gameplay || multiplayer || pauseMenu == null || PauseMenuController.IsPaused || OtherMenuVisible) return;
        pauseMenu.Pause();
        ownsPause = PauseMenuController.IsPaused;
    }

    // Invoked on pointer DOWN so Unity can fulfill capture on the matching browser mouse-up event.
    public void AcceptInteraction()
    {
        if (!awaitingInteraction || capturePending) return;
        GameSceneManager.Instance.PlayUIClick();
        if (!gameplay) { FinishInteraction(); return; }
        capturePending = true; captureAt = Time.unscaledTime;
        Cursor.lockState = CursorLockMode.Locked; Cursor.visible = false;
    }

    private void FinishInteraction()
    {
        interacted = true;
        HideGate();
        if (ownsPause && pauseMenu != null) pauseMenu.Resume();
        ownsPause = false;
        blockedThroughFrame = Time.frameCount + 1;
        cursorGraceUntil = Time.unscaledTime + 0.25f;
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
    }

    private void HideGate()
    {
        awaitingInteraction = false; capturePending = false;
        view.Hide();
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused && gameplay && !OtherMenuVisible && !awaitingInteraction) ShowGate(false);
    }

    public static void CopyText(string text, Action<bool> completed)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        if (instance == null || instance.clipboardCompleted != null) { completed(false); return; }
        instance.clipboardCompleted = completed;
        instance.copyAt = Time.unscaledTime;
        KickerCopyText(text);
#else
        bool copied;
        try { GUIUtility.systemCopyBuffer = text; copied = true; }
        catch (Exception) { copied = false; }
        completed(copied);
#endif
    }

    private void PollClipboard()
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        if (clipboardCompleted == null) return;
        int state = KickerClipboardState();
        if (state == 0 && Time.unscaledTime - copyAt < 5f) return;
        var callback = clipboardCompleted;
        clipboardCompleted = null;
        callback(state == 1);
#endif
    }

    private void OnDestroy()
    {
        if (instance != this) return;
        SceneManager.sceneLoaded -= SceneLoaded;
        if (ownsPause && pauseMenu != null) pauseMenu.Resume();
        instance = null;
    }
}
