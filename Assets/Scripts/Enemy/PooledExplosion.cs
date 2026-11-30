using UnityEngine;

[DisallowMultipleComponent]
public sealed class PooledExplosion : MonoBehaviour
{
    private ParticleSystem[] particles;
    private Animator[] animators;
    private AudioSource[] audioSources;
    private EnemyPool owner;
    private float returnAt;
    private bool playing;
    private bool initialized;

    private void Awake() => Prewarm();

    public void Prewarm()
    {
        if (initialized) return;
        initialized = true;
        particles = GetComponentsInChildren<ParticleSystem>(true);
        animators = GetComponentsInChildren<Animator>(true);
        audioSources = GetComponentsInChildren<AudioSource>(true);
        foreach (AudioSource source in audioSources)
            if (source.clip != null && source.clip.loadState == AudioDataLoadState.Unloaded) source.clip.LoadAudioData();
    }

    public void Play(EnemyPool pool, float lifetime)
    {
        Prewarm();
        owner = pool;
        returnAt = Time.time + Mathf.Max(0.1f, lifetime);
        playing = true;
        foreach (Animator animator in animators)
        {
            animator.Rebind();
            animator.Update(0f);
        }
        foreach (ParticleSystem system in particles)
        {
            system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = system.main;
            main.loop = false;
            main.stopAction = ParticleSystemStopAction.None;
            system.Play(false);
        }
        foreach (AudioSource source in audioSources)
        {
            source.Stop();
            if (source.playOnAwake)
            {
                source.Play();
                if (source.clip != null)
                    returnAt = Mathf.Max(returnAt, Time.time + source.clip.length / Mathf.Max(0.01f, Mathf.Abs(source.pitch)));
            }
        }
    }

    public void StopAndClear()
    {
        playing = false;
        if (particles != null)
            foreach (ParticleSystem system in particles)
                system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
        if (audioSources != null)
            foreach (AudioSource source in audioSources)
                source.Stop();
    }

    private void Update()
    {
        if (!playing || Time.time < returnAt)
            return;
        if (owner != null)
            owner.ReturnExplosion(this);
        else
            Destroy(gameObject);
    }

    private void OnDisable()
    {
        StopAndClear();
    }
}
