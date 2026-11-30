using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Serialization;

[DisallowMultipleComponent]
public sealed class CharacterAudio : MonoBehaviour
{
    [SerializeField] private AudioSource footstepsSource;
    [SerializeField] private AudioSource combatSource;
    [SerializeField] private AudioSource collisionSource;
    [SerializeField] private AudioClip footsteps;
    [SerializeField] private AudioClip standingKick;
    [SerializeField] private AudioClip flyingKick;
    [SerializeField] private AudioClip standingKickHit;
    [SerializeField] private AudioClip flyingKickHit;
    [FormerlySerializedAs("objectKickHit")]
    [SerializeField] private AudioClip collisionDamage;
    [SerializeField] private AudioClip punch;
    [SerializeField] private AudioClip punchHit;
    [SerializeField, Range(0f, 0.3f), Tooltip("Swing sound starts this fraction of the animation before the impact window.")]
    private float swingLead = 0.08f;
    [SerializeField, Min(0.1f)] private float walkingStepDistance = 0.9f;
    [SerializeField, Min(0.1f)] private float sprintingStepDistance = 1.5f;

    public float SwingLead => swingLead;

    private PlayerController movement;
    private CharacterController controller;
    private PlayerKick kick;
    private PlayerRagdoll player;
    private EnemyStateMachine enemy;
    private NavMeshAgent agent;
    private Vector3 previousPosition;
    private float distanceSinceStep;
    private bool wasMoving;
    private Vector3 collisionPosition;

    private void Awake()
    {
        movement = GetComponent<PlayerController>();
        controller = GetComponent<CharacterController>();
        kick = GetComponent<PlayerKick>();
        player = GetComponent<PlayerRagdoll>();
        enemy = GetComponent<EnemyStateMachine>();
        agent = GetComponent<NavMeshAgent>();
        foreach (AudioSource source in new[] { footstepsSource, combatSource, collisionSource })
            if (source != null)
            {
                source.playOnAwake = false;
                source.loop = false;
                source.spatialBlend = 1f;
                source.spread = 0f;
                source.dopplerLevel = 0f;
            }
        foreach (AudioClip clip in new[] { footsteps, standingKick, flyingKick, standingKickHit, flyingKickHit,
                     collisionDamage, punch, punchHit })
            if (clip != null && clip.loadState == AudioDataLoadState.Unloaded) clip.LoadAudioData();
    }

    private void OnEnable()
    {
        previousPosition = transform.position;
        distanceSinceStep = 0f;
        wasMoving = false;
        if (collisionSource != null) collisionSource.transform.localPosition = Vector3.up;
    }

    private void LateUpdate()
    {
        if (collisionSource != null && collisionSource.isPlaying)
            collisionSource.transform.position = collisionPosition;
        Vector3 displacement = Vector3.ProjectOnPlane(transform.position - previousPosition, Vector3.up);
        previousPosition = transform.position;
        float distance = displacement.magnitude;
        if (Time.deltaTime <= 0f || distance > 3f || !CanWalk() || distance / Time.deltaTime < 0.15f)
        {
            distanceSinceStep = 0f;
            wasMoving = false;
            return;
        }
        float speed = distance / Time.deltaTime;
        float stride = Mathf.Lerp(walkingStepDistance, sprintingStepDistance, Mathf.InverseLerp(2.5f, 7f, speed));
        if (!wasMoving) distanceSinceStep = stride * 0.5f;
        wasMoving = true;
        distanceSinceStep += distance;
        if (distanceSinceStep >= stride)
        {
            distanceSinceStep %= stride;
            if (footstepsSource != null && footsteps != null) footstepsSource.PlayOneShot(footsteps);
        }
    }

    private bool CanWalk()
    {
        if (player != null)
            return movement != null && movement.isActiveAndEnabled && controller.enabled && controller.isGrounded &&
                   !player.IsKnockedDown && !player.IsDead && (kick == null || !kick.IsKicking);
        return enemy != null && enemy.isActiveAndEnabled && enemy.CurrentState == EnemyState.Chase &&
               !enemy.IsDeploymentProtected && agent != null && agent.enabled && agent.isOnNavMesh && !agent.isStopped;
    }

    public void PlayKickSwing(KickType type) => Play(type == KickType.Flying ? flyingKick : standingKick);
    public void PlayKickHit(KickType type) => Play(type == KickType.Flying ? flyingKickHit : standingKickHit);
    public void PlayCollisionDamage(Vector3 position)
    {
        if (!isActiveAndEnabled || collisionSource == null || collisionDamage == null) return;
        collisionPosition = position;
        collisionSource.transform.position = position;
        collisionSource.PlayOneShot(collisionDamage);
    }
    public void PlayPunchSwing() => Play(punch);
    public void PlayPunchHit() => Play(punchHit);

    private void Play(AudioClip clip)
    {
        if (isActiveAndEnabled && combatSource != null && clip != null) combatSource.PlayOneShot(clip);
    }

    private void OnDisable()
    {
        if (footstepsSource != null) footstepsSource.Stop();
        if (combatSource != null) combatSource.Stop();
        if (collisionSource != null) collisionSource.Stop();
        wasMoving = false;
        distanceSinceStep = 0f;
    }
}
