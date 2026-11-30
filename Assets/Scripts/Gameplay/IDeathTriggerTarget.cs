public interface IDeathTriggerTarget
{
    bool IsDead { get; }
    bool IsKnockedDown { get; }
    void Die();
}
