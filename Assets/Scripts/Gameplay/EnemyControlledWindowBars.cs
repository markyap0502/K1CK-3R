using UnityEngine;

[DisallowMultipleComponent]
public sealed class EnemyControlledWindowBars : MonoBehaviour
{
    [SerializeField, Tooltip("Drag the specific enemy from this scene here. Its death raises these bars.")]
    private EnemyStateMachine enemyToWatch;
    [SerializeField, Tooltip("Optional trigger collider the player passes through to close the gate. If omitted, the gate starts closed.")]
    private Collider closeTrigger;
    [SerializeField, Tooltip("Tag used to identify the player entering the close trigger.")]
    private string playerTag = "Player";
    [SerializeField, Min(0f), Tooltip("How far the bars rise in world metres.")]
    private float liftHeight = 6f;
    [SerializeField, Min(0f)] private float liftDuration = 1.5f;
    [SerializeField, Min(0f), Tooltip("How far the bars lower into the closed position in world metres.")]
    private float dropHeight = 6f;
    [SerializeField, Min(0f)] private float dropDuration = 1f;

    private EnemyStateMachine subscribedEnemy;
    private CloseTriggerRelay triggerRelay;

    private Vector3 openPosition;
    private Vector3 closedPosition;
    private Vector3 raisedPosition;

    private float elapsed;
    private float startMoveTime;
    private float activeDuration;
    private Vector3 moveStartPosition;
    private Vector3 moveTargetPosition;

    private bool closeTriggered;
    private bool liftTriggered;
    private bool moving;

    public bool IsClosed => closeTriggered && !liftTriggered && !moving;

    private void Awake()
    {
        closedPosition = transform.localPosition;

        Vector3 dropOffset = Vector3.down * dropHeight;
        if (transform.parent != null)
            dropOffset = transform.parent.InverseTransformVector(dropOffset);
        openPosition = closedPosition - dropOffset;

        Vector3 liftOffset = Vector3.up * liftHeight;
        if (transform.parent != null)
            liftOffset = transform.parent.InverseTransformVector(liftOffset);
        raisedPosition = closedPosition + liftOffset;

        if (closeTrigger != null)
        {
            // Gate starts open until the player passes through the trigger.
            transform.localPosition = openPosition;
            AttachTriggerRelay();
        }
        else
        {
            // No trigger assigned: gate starts already closed and can still be raised on enemy death.
            closeTriggered = true;
            transform.localPosition = closedPosition;
        }
    }

    private void OnEnable()
    {
        BindEnemy();
        if (triggerRelay != null)
            triggerRelay.enabled = true;
    }

    private void AttachTriggerRelay()
    {
        triggerRelay = closeTrigger.GetComponent<CloseTriggerRelay>();
        if (triggerRelay == null)
            triggerRelay = closeTrigger.gameObject.AddComponent<CloseTriggerRelay>();
        triggerRelay.Initialize(this, playerTag);
    }

    internal void NotifyTriggerEntered(Collider other)
    {
        if (closeTriggered || liftTriggered)
            return;
        if (!IsPlayerContact(other, playerTag))
            return;

        CloseGate();
    }

    public void CloseGate()
    {
        if (closeTriggered)
            return;
        closeTriggered = true;
        StartMotion(transform.localPosition, closedPosition, dropDuration);
    }

    public void OpenGate() => RaiseBars();

    private static bool IsPlayerContact(Collider other, string expectedTag)
    {
        if (other == null) return false;
        PlayerRagdoll player = other.GetComponentInParent<PlayerRagdoll>();
        return player != null && (string.IsNullOrEmpty(expectedTag) || player.CompareTag(expectedTag));
    }

    private void BindEnemy()
    {
        Unsubscribe();
        if (liftTriggered || enemyToWatch == null)
            return;
        subscribedEnemy = enemyToWatch;
        subscribedEnemy.Died += OnEnemyDied;
        if (subscribedEnemy.CurrentState == EnemyState.Dead)
            RaiseBars();
    }

    private void OnEnemyDied(EnemyStateMachine enemy)
    {
        if (enemy == enemyToWatch)
            RaiseBars();
    }

    private void RaiseBars()
    {
        if (liftTriggered)
            return;
        liftTriggered = true;
        closeTriggered = true;
        Unsubscribe();
        StartMotion(transform.localPosition, raisedPosition, liftDuration);
    }

    private void StartMotion(Vector3 from, Vector3 to, float duration)
    {
        moveStartPosition = from;
        moveTargetPosition = to;
        activeDuration = Mathf.Max(0f, duration);
        elapsed = 0f;
        moving = activeDuration > 0f;
        if (!moving)
            transform.localPosition = moveTargetPosition;
    }

    private void Update()
    {
        // Also handle an Inspector assignment changed while the scene is running.
        if (!liftTriggered && subscribedEnemy != enemyToWatch)
            BindEnemy();

        if (!moving)
            return;

        elapsed += Time.deltaTime;
        float progress = activeDuration <= 0f ? 1f : Mathf.Clamp01(elapsed / activeDuration);
        transform.localPosition = Vector3.Lerp(
            moveStartPosition,
            moveTargetPosition,
            Mathf.SmoothStep(0f, 1f, progress));

        if (progress >= 1f)
            moving = false;
    }

    private void Unsubscribe()
    {
        if (subscribedEnemy != null)
            subscribedEnemy.Died -= OnEnemyDied;
        subscribedEnemy = null;
    }

    private void OnDisable()
    {
        Unsubscribe();
        if (triggerRelay != null)
            triggerRelay.enabled = false;
    }

    private sealed class CloseTriggerRelay : MonoBehaviour
    {
        private EnemyControlledWindowBars owner;
        private string expectedTag;

        public void Initialize(EnemyControlledWindowBars bars, string tagFilter)
        {
            owner = bars;
            expectedTag = tagFilter;
        }

        private void OnTriggerEnter(Collider other)
        {
            if (owner == null || !enabled)
                return;
            if (!IsPlayerContact(other, expectedTag))
                return;
            owner.NotifyTriggerEntered(other);
        }
    }
}
