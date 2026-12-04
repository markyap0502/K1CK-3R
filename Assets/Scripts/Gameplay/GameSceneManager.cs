using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public enum GameAudioChannel { Master, Music, Sfx }

[DefaultExecutionOrder(-1000)]
[DisallowMultipleComponent]
[RequireComponent(typeof(AudioSource))]
public sealed class GameSceneManager : MonoBehaviour
{
    [SerializeField] private string mainMenuScene = "Main Menu";
    [SerializeField] private string tutorialScene = "Tutorial";
    [SerializeField] private string endlessScene = "Endless";
    [SerializeField] private AudioMixer mixer;
    [SerializeField] private AudioMixerGroup uiAudioGroup;
    [SerializeField] private AudioClip uiClick;

    private static readonly string[] VolumeParameters = { "MASTER_VOLUME", "MUSIC_VOLUME", "SFX_VOLUME" };
    private static GameSceneManager instance;
    private readonly float[] volumes = new float[3];
    private AudioSource uiSource;
    private bool loading;
    private float lastClickAt = float.NegativeInfinity;

    public static bool IsLoading => instance != null && instance.loading;
    public static GameSceneManager Instance
    {
        get { if (instance == null) Bootstrap(); return instance; }
    }
    public event Action<GameAudioChannel, float> VolumeChanged;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => instance = null;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Bootstrap()
    {
        if (instance != null) return;
        GameObject prefab = Resources.Load<GameObject>("Game Services");
        if (prefab == null) throw new InvalidOperationException("Game Services prefab is missing from Resources.");
        Instantiate(prefab);
    }

    private void Awake()
    {
        if (instance != null && instance != this) { Destroy(gameObject); return; }
        instance = this;
        DontDestroyOnLoad(gameObject);
        uiSource = GetComponent<AudioSource>();
        uiSource.playOnAwake = false;
        uiSource.loop = false;
        uiSource.spatialBlend = 0f;
        uiSource.ignoreListenerPause = true;
        uiSource.outputAudioMixerGroup = uiAudioGroup;
        if (uiClick != null && uiClick.loadState == AudioDataLoadState.Unloaded) uiClick.LoadAudioData();
        for (int i = 0; i < volumes.Length; i++)
        {
            float initial = mixer != null && mixer.GetFloat(VolumeParameters[i], out float db) ? Mathf.Clamp01(Mathf.Pow(10f, db / 20f)) : 1f;
            volumes[i] = Mathf.Clamp01(PlayerPrefs.GetFloat("Audio." + VolumeParameters[i], initial));
        }
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void Start()
    {
        for (int i = 0; i < volumes.Length; i++) ApplyMixerVolume(i);
    }

    public float GetVolume(GameAudioChannel channel) => volumes[(int)channel];

    public void SetVolume(GameAudioChannel channel, float value)
    {
        int index = (int)channel;
        volumes[index] = Mathf.Clamp01(value);
        ApplyMixerVolume(index);
        PlayerPrefs.SetFloat("Audio." + VolumeParameters[index], volumes[index]);
        VolumeChanged?.Invoke(channel, volumes[index]);
    }

    private void ApplyMixerVolume(int index)
    {
        if (mixer != null) mixer.SetFloat(VolumeParameters[index], volumes[index] <= 0.0001f ? -80f : 20f * Mathf.Log10(volumes[index]));
    }

    public void PlayUIClick()
    {
        if (uiClick == null || uiSource == null || Time.unscaledTime - lastClickAt < 0.035f) return;
        lastClickAt = Time.unscaledTime;
        uiSource.PlayOneShot(uiClick);
    }

    public bool GoToMainMenu() => LoadScene(mainMenuScene);
    public bool GoToTutorial() => LoadScene(tutorialScene);
    public bool GoToEndless() => LoadScene(endlessScene);
    public bool RestartCurrentScene() => LoadScene(SceneManager.GetActiveScene().name);

    public bool LoadScene(string scene)
    {
        if (loading) return false;
        if (string.IsNullOrWhiteSpace(scene) || !Application.CanStreamedLevelBeLoaded(scene))
        {
            Debug.LogError("Cannot load scene: " + scene + ". Enable it in Build Settings.");
            return false;
        }
        loading = true;
        PlayerPrefs.Save();
        StartCoroutine(LoadSceneRoutine(scene));
        return true;
    }

    private IEnumerator LoadSceneRoutine(string scene)
    {
        Time.timeScale = 0f;
        AudioListener.pause = false;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        // The persistent UI source continues playing the click across the scene change.
        yield return null;
        yield return SceneManager.LoadSceneAsync(scene, LoadSceneMode.Single);
        loading = false;
        Time.timeScale = 1f;
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        Time.timeScale = 1f;
        AudioListener.pause = false;
        bool menu = scene.name == mainMenuScene;
        Cursor.lockState = menu || WebPlayController.IsWebPlayer ? CursorLockMode.None : CursorLockMode.Locked;
        Cursor.visible = menu || WebPlayController.IsWebPlayer;
        foreach (GameObject root in scene.GetRootGameObjects())
            foreach (Selectable control in root.GetComponentsInChildren<Selectable>(true))
                if (control.GetComponent<UIInteractionSound>() == null) control.gameObject.AddComponent<UIInteractionSound>();
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
    }

    public void QuitGame()
    {
        if (WebPlayController.IsWebPlayer) { PlayerPrefs.Save(); return; }
        if (loading) return;
        loading = true;
        PlayerPrefs.Save();
        StartCoroutine(QuitRoutine());
    }

    private IEnumerator QuitRoutine()
    {
        yield return new WaitForSecondsRealtime(0.2f);
        Time.timeScale = 1f;
        AudioListener.pause = false;
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    private void OnApplicationQuit() => PlayerPrefs.Save();

    private void OnDestroy()
    {
        if (instance != this) return;
        SceneManager.sceneLoaded -= OnSceneLoaded;
        instance = null;
        Time.timeScale = 1f;
        AudioListener.pause = false;
    }
}
