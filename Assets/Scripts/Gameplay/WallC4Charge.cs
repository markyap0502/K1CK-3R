using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(EnemyDeathTrigger))]
public sealed class WallC4Charge : MonoBehaviour
{
    private EnemyDeathTrigger deathTrigger;
    private Collider[] shapes;
    private EndlessWallC4Spawner owner;
    private bool detonated;

    private void CacheComponents()
    {
        if (deathTrigger == null) deathTrigger = GetComponent<EnemyDeathTrigger>();
        if (shapes == null) shapes = GetComponentsInChildren<Collider>(true);
    }

    private void Awake() => CacheComponents();

    private void OnEnable()
    {
        CacheComponents();
        deathTrigger.KillableContact += OnCharacterContact;
    }

    private void OnDisable()
    {
        if (deathTrigger != null) deathTrigger.KillableContact -= OnCharacterContact;
    }

    internal void Arm(EndlessWallC4Spawner spawner)
    {
        CacheComponents();
        owner = spawner;
        detonated = false;
        deathTrigger.enabled = true;
        foreach (Collider shape in shapes) shape.enabled = true;
    }

    private void OnCharacterContact(IDeathTriggerTarget victim)
    {
        if (detonated) return;
        detonated = true;
        deathTrigger.enabled = false;
        foreach (Collider shape in shapes) shape.enabled = false;
        // EnemyDeathTrigger completes Die() after this callback, using the existing death explosion and ragdoll.
        if (owner != null) owner.ReturnCharge(this);
        else gameObject.SetActive(false);
    }
}
