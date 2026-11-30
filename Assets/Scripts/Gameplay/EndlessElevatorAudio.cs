using System.Collections;
using UnityEngine;
using UnityEngine.Audio;

[DisallowMultipleComponent]
public sealed class EndlessElevatorAudio : MonoBehaviour
{
    [SerializeField] private PlayerRagdoll player;
    [SerializeField] private BoxCollider audibleArea;
    [SerializeField] private AudioSource musicSource;
    [SerializeField] private AudioSource effectsSource;
    [SerializeField] private AudioClip elevatorMusic;
    [SerializeField] private AudioClip elevatorMoving;
    [SerializeField] private AudioClip elevatorBell;
    [Header("Round Music")]
    [SerializeField] private AudioSource roundMusicSource;
    [SerializeField] private AudioClip endlessRoundMusic;
    [Header("Mixer Routing")]
    [SerializeField] private AudioMixerGroup musicGroup;
    [SerializeField] private AudioMixerGroup effectsGroup;
    [Header("Elevator Music Fade")]
    [SerializeField, Min(0f)] private float elevatorFadeInDuration = 0.6f;
    [SerializeField, Min(0f)] private float elevatorFadeOutDuration = 0.45f;

    private bool playerInside;
    private float elevatorFullVolume;
    private float elevatorGain;

    private void Awake()
    {
        musicSource.playOnAwake = false;
        musicSource.loop = true;
        musicSource.spatialBlend = 0f;
        musicSource.clip = elevatorMusic;
        elevatorFullVolume = musicSource.volume;
        musicSource.volume = 0f;
        if (musicGroup != null) musicSource.outputAudioMixerGroup = musicGroup;
        effectsSource.playOnAwake = false;
        effectsSource.loop = false;
        if (effectsGroup != null) effectsSource.outputAudioMixerGroup = effectsGroup;
        if (roundMusicSource != null)
        {
            roundMusicSource.playOnAwake = false;
            roundMusicSource.loop = false;
            roundMusicSource.spatialBlend = 0f;
            roundMusicSource.clip = endlessRoundMusic;
            if (musicGroup != null) roundMusicSource.outputAudioMixerGroup = musicGroup;
        }
    }

    private void OnEnable() => playerInside = false;

    private void Update()
    {
        if (PauseMenuController.GameplayBlocked) return;
        bool inside = player != null && !player.IsDead && audibleArea != null &&
                      audibleArea.bounds.Contains(player.FollowPosition + Vector3.up * 0.5f);
        if (inside && !playerInside && elevatorMusic != null && !musicSource.isPlaying)
            musicSource.Play();
        playerInside = inside;
        float duration = inside ? elevatorFadeInDuration : elevatorFadeOutDuration;
        elevatorGain = duration <= 0f ? (inside ? 1f : 0f) :
            Mathf.MoveTowards(elevatorGain, inside ? 1f : 0f, Time.unscaledDeltaTime / duration);
        // Fade the source independently so exposed mixer volumes remain under the user's control.
        musicSource.volume = elevatorFullVolume * Mathf.SmoothStep(0f, 1f, elevatorGain);
        if (!inside && elevatorGain <= 0f && musicSource.isPlaying)
            musicSource.Stop();
    }

    public void StartRoundMusic()
    {
        if (roundMusicSource == null || endlessRoundMusic == null)
            return;
        roundMusicSource.Stop();
        roundMusicSource.clip = endlessRoundMusic;
        roundMusicSource.loop = false;
        roundMusicSource.Play();
    }

    public void StopRoundMusic()
    {
        if (roundMusicSource != null) roundMusicSource.Stop();
    }

    public IEnumerator PlayMovementAndWait()
    {
        if (elevatorMoving == null || effectsSource == null)
            yield break;
        if (elevatorMoving.loadState == AudioDataLoadState.Unloaded)
            elevatorMoving.LoadAudioData();
        while (elevatorMoving.loadState == AudioDataLoadState.Loading)
            yield return null;
        effectsSource.Stop();
        effectsSource.clip = elevatorMoving;
        effectsSource.Play();
        yield return null;
        while (effectsSource.isPlaying || AudioListener.pause)
            yield return null;
    }

    public void PlayBell()
    {
        if (effectsSource == null || elevatorBell == null)
            return;
        effectsSource.Stop();
        effectsSource.clip = elevatorBell;
        effectsSource.Play();
    }

    public void StopEffects()
    {
        if (effectsSource != null) effectsSource.Stop();
    }

    private void OnDisable()
    {
        if (musicSource != null) musicSource.Stop();
        StopEffects();
        StopRoundMusic();
        elevatorGain = 0f;
        if (musicSource != null) musicSource.volume = 0f;
        playerInside = false;
    }
}
