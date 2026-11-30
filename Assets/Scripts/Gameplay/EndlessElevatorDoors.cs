using UnityEngine;

[DisallowMultipleComponent]
public sealed class EndlessElevatorDoors : MonoBehaviour
{
    [SerializeField] private Transform[] doorPanels;
    [SerializeField] private Vector3[] openOffsets;
    [SerializeField, Min(0.05f)] private float slideDuration = 0.45f;
    [SerializeField] private AudioSource doorAudio;
    [SerializeField] private AudioClip doorSound;

    private Vector3[] closedPositions;
    private float amount;
    private bool opening;
    public bool IsOpen => amount >= 0.999f;
    public bool IsClosed => amount <= 0.001f;

    private void Awake()
    {
        closedPositions = new Vector3[doorPanels.Length];
        for (int i = 0; i < doorPanels.Length; i++)
            closedPositions[i] = doorPanels[i].localPosition;
    }

    public void SetOpen(bool open)
    {
        if (opening == open) return;
        opening = open;
        if (doorAudio != null && doorSound != null)
        {
            doorAudio.Stop();
            doorAudio.clip = doorSound;
            doorAudio.Play();
        }
    }

    private void Update()
    {
        float next = Mathf.MoveTowards(amount, opening ? 1f : 0f, Time.deltaTime / Mathf.Max(0.05f, slideDuration));
        if (Mathf.Approximately(next, amount))
            return;
        amount = next;
        float blend = Mathf.SmoothStep(0f, 1f, amount);
        for (int i = 0; i < doorPanels.Length; i++)
            if (doorPanels[i] != null && i < openOffsets.Length)
                doorPanels[i].localPosition = closedPositions[i] + openOffsets[i] * blend;
    }
}
