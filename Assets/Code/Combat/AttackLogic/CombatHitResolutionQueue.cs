using System.Collections.Generic;
using UnityEngine;

public static class CombatHitResolutionQueue
{
    /// <summary>Raised once for each target hit effect resolved, including projectile impacts.</summary>
    public static event System.Action<Stats, Stats> HitApplied;

    struct PendingHit
    {
        public Stats attacker;
        public Stats target;
        public float healthChange;
        public float knockbackChange;
    }

    static readonly List<PendingHit> _pendingHits = new List<PendingHit>();
    static CombatHitResolutionDriver _driver;

    public static void Enqueue(Stats attacker, Stats target, float healthChange, float knockbackChange)
    {
        if (target == null || (Mathf.Approximately(healthChange, 0f) && Mathf.Approximately(knockbackChange, 0f)))
            return;

        if (!Application.isPlaying)
        {
            Apply(new PendingHit { attacker = attacker, target = target, healthChange = healthChange, knockbackChange = knockbackChange });
            return;
        }

        _pendingHits.Add(new PendingHit
        {
            attacker = attacker,
            target = target,
            healthChange = healthChange,
            knockbackChange = knockbackChange
        });
        EnsureDriver();
    }

    public static void ResolvePendingHits()
    {
        if (_pendingHits.Count == 0) return;

        PendingHit[] batch = _pendingHits.ToArray();
        _pendingHits.Clear();

        foreach (PendingHit hit in batch)
            if (hit.target != null)
                Apply(hit);
    }

    static void Apply(PendingHit hit)
    {
        if (hit.target == null) return;
        HitApplied?.Invoke(hit.attacker, hit.target);
        Vector3 sourcePosition = hit.attacker != null ? hit.attacker.transform.position : default;
        if (hit.healthChange < 0f)
        {
            hit.target.TakeDamage(-hit.healthChange, hit.knockbackChange, sourcePosition);
        }
        else
        {
            if (!Mathf.Approximately(hit.healthChange, 0f))
                hit.target.AlterHealth(hit.healthChange, sourcePosition);
            if (!Mathf.Approximately(hit.knockbackChange, 0f))
                hit.target.AlterKnockback(hit.knockbackChange, hit.attacker != null && hit.attacker._Enemy);
        }
    }

    static void EnsureDriver()
    {
        if (_driver != null) return;
        _driver = Object.FindFirstObjectByType<CombatHitResolutionDriver>();
        if (_driver != null) return;

        var driverObject = new GameObject("Combat Hit Resolution");
        Object.DontDestroyOnLoad(driverObject);
        _driver = driverObject.AddComponent<CombatHitResolutionDriver>();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetForPlaySession()
    {
        _pendingHits.Clear();
        _driver = null;
        HitApplied = null;
    }
}

[DefaultExecutionOrder(32000)]
sealed class CombatHitResolutionDriver : MonoBehaviour
{
    void LateUpdate() => CombatHitResolutionQueue.ResolvePendingHits();
}
