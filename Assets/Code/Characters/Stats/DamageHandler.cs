using UnityEngine;
using UnityEngine.Events;

public class DamageHandler : MonoBehaviour
{
    Stats stats;
    bool DamageTriggerInvoked = false;
    [SerializeField] DamageInterval damageInterval;
    [SerializeField] SoundEffect takeDamageSound;
    public UltEvents.UltEvent OnThreashholdPassed;
    [SerializeField] bool DebugLogs;

    DamageFlash damageFlash;
    DamageFlash Flasher
    {
        get
        {
            if (damageFlash == null && !TryGetComponent(out damageFlash))
                damageFlash = gameObject.AddComponent<DamageFlash>();
            return damageFlash;
        }
    }

    public void Initialize(Stats statsComponent)
    {
        stats = statsComponent;
    }

    public void TakeDamage(float damage, float knockback_damage, Vector3 sourcePosition = default)
    {
        if (DebugLogs) Debug.Log($"{gameObject.name}: Taking {damage} damage");
        if (stats == null) return;
        if (stats.IsInvincible()) return;

        stats._CurrentHealth -= damage;
        if (damage > 0f) Flasher.Flash();
//        Debug.Log($"{gameObject.name} Health = {stats._CurrentHealth}");
        takeDamageSound?.Play(transform.position);

        stats.OnDamage?.Invoke();
        if (stats.DamageTriggerAmount >= stats._CurrentHealth && !DamageTriggerInvoked)
        {
            stats.DamageTrigger?.Invoke();
            DamageTriggerInvoked = true;
        }

        stats.LastHitPosition = sourcePosition;
        bool cpuIsAlreadyKnockedBack = IsCpuKnockedBack();
        if (!cpuIsAlreadyKnockedBack)
            stats._KnockBackHealth -= knockback_damage;

        Transform target = GetComponentInChildren<AnimationDrivenVFXController>()?.transform;
        if(target is not null &&ImpactParticleSpawner.Instance != null) ImpactParticleSpawner.Instance.PlaySmallImpactParticle(target.position, Vector3.one, Quaternion.identity);

        if (stats.entityHealthbar != null) stats.entityHealthbar.UpdateHealth();

        if (stats._CurrentHealth <= 0)
        {
            Die();
            return;
        }

        if (!cpuIsAlreadyKnockedBack && stats._KnockBackHealth <= 0) TriggerKnockback();
        

        if (gameObject.tag == "Player" && ActivePlayer.Instance.CurrentPlayer != gameObject && CameraControlSwitcher.Instance.FreeCamIsActive) StartCoroutine(PlayerDangerNotification.Instance.ActivateForTime(3f));

        if (damageInterval != null && damageInterval.UpdateStatTracker(damage))
        {
            OnThreashholdPassed?.Invoke();
        }
    }

    public void Die()
    {
        if (DebugLogs) Debug.Log($"{gameObject.name}: Dying");
        if (stats == null) return;

        stats._CurrentHealth = 0;
        stats._IsDead = true;

        TriggerKnockback();
        stats.OnDeath?.Invoke();
    }

    private void TriggerKnockback()
    {
        if (IsCpuKnockedBack())
        {
            stats._KnockBackHealth = stats._KnockBackMaxHealth;
            return;
        }

        stats.OnKnocked?.Invoke();
        stats._KnockBackHealth = stats._KnockBackMaxHealth;
    }

    bool IsCpuKnockedBack()
    {
        return TryGetComponent(out CpuStateManager stateManager) &&
            stateManager.CurrentState == CpuStateManager.State.KnockBack;
    }

    public void Heal(float amount)
    {
        if (stats == null) return;

        stats._CurrentHealth = Mathf.Min(stats._CurrentHealth + amount, stats._MaxHealth);

        stats.OnDamage?.Invoke();

        if (stats.entityHealthbar != null) stats.entityHealthbar.UpdateHealth();
    }

    public void ResetHealth()
    {
        if (stats == null) return;
        stats._CurrentHealth = stats._MaxHealth;
        if (stats.entityHealthbar != null)
            stats.entityHealthbar.UpdateHealth();
    }

    public bool IsDead()
    {
        return stats != null && stats._CurrentHealth <= 0;
    }
}

[System.Serializable]
public class DamageInterval
{
    public float damageInterval = 0f;
    float statTracker = 0;
    
    public bool UpdateStatTracker(float amount)
    {
        if (damageInterval == 0f) return false;
        statTracker += amount;
        if (statTracker >= damageInterval) 
        {
            statTracker -= damageInterval;
            return true;
        }
        return false;

    }
}
