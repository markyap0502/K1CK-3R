using System.Linq;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(EnemyDeathTrigger))]
public sealed class DeathFloorSpikes : MonoBehaviour
{
    [SerializeField] private Transform[] spikeBones;
    [SerializeField, Min(0f), Tooltip("Upward spike travel in world metres, independent of imported model scale.")]
    private float raiseHeight = 0.8f;
    [SerializeField, Min(0f)] private float raiseDuration = 0.12f;
    [SerializeField, Min(0f)] private float raisedHoldTime = 1f;
    [SerializeField, Min(0f)] private float retractDuration = 0.25f;

    private enum Phase { Retracted, Raising, Raised, Retracting }
    private EnemyDeathTrigger deathTrigger;
    private Vector3[] restingPositions;
    private Phase phase;
    private float amount;
    private float lowerAt;

    private void Awake()
    {
        deathTrigger = GetComponent<EnemyDeathTrigger>();
        if (spikeBones == null || spikeBones.Length == 0)
            spikeBones = GetComponentsInChildren<Transform>(true).Where(bone => bone.name == "Spikes").ToArray();
        spikeBones = spikeBones.Where(bone => bone != null).Distinct().ToArray();
        restingPositions = spikeBones.Select(bone => bone.localPosition).ToArray();
    }

    private void OnEnable()
    {
        if (deathTrigger == null)
            deathTrigger = GetComponent<EnemyDeathTrigger>();
        deathTrigger.KillableContact += OnKillableContact;
    }

    private void OnKillableContact(IDeathTriggerTarget victim)
    {
        if (phase == Phase.Raised)
            lowerAt = Time.time + raisedHoldTime;
        else
            phase = Phase.Raising;
    }

    private void Update()
    {
        switch (phase)
        {
            case Phase.Raising:
                amount = raiseDuration <= 0f ? 1f : Mathf.MoveTowards(amount, 1f, Time.deltaTime / raiseDuration);
                if (amount >= 1f)
                {
                    phase = Phase.Raised;
                    lowerAt = Time.time + raisedHoldTime;
                }
                ApplyPose();
                break;
            case Phase.Raised:
                if (Time.time >= lowerAt)
                    phase = Phase.Retracting;
                break;
            case Phase.Retracting:
                amount = retractDuration <= 0f ? 0f : Mathf.MoveTowards(amount, 0f, Time.deltaTime / retractDuration);
                ApplyPose();
                if (amount <= 0f)
                    phase = Phase.Retracted;
                break;
        }
    }

    private void ApplyPose()
    {
        if (restingPositions == null)
            return;
        Vector3 lift = Vector3.up * (raiseHeight * Mathf.SmoothStep(0f, 1f, amount));
        for (int i = 0; i < spikeBones.Length; i++)
        {
            Transform bone = spikeBones[i];
            if (bone != null)
                bone.localPosition = restingPositions[i] + (bone.parent != null ? bone.parent.InverseTransformVector(lift) : lift);
        }
    }

    private void OnDisable()
    {
        if (deathTrigger != null)
            deathTrigger.KillableContact -= OnKillableContact;
        phase = Phase.Retracted;
        amount = 0f;
        ApplyPose();
    }
}
