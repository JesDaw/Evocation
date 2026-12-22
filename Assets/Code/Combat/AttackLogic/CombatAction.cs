using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

[System.Serializable]
public class CombatAction
{
    [Header("Identity")]
    public string actionName = "Action";

    [Header("CPU Priority")]
    [Tooltip("Higher = preferred when multiple actions are candidates. Must be unique per character.")]
    public int priority = 0;
    [Tooltip("If true, this action is considered when the CPU decides to stop and engage. " +
            "The CPU uses its separate engagement detection range for this check.")]
    public bool definesStoppingRange = false;

    [Header("Hit Box")]
    [Tooltip("Multiplier on character horizontal range stat for this action's hit query. 1.0 = base range, 2.0 = double")]
    public float rangePercent = 1f;
    [Tooltip("If true, the detection circle is offset forward in the facing direction")]
    public bool extendsForward = false;

    [Header("Targeting")]
    [Tooltip("If true, targets allies of the caster. If false, targets enemies")]
    public bool targetFriendly = false;
    [Tooltip("If true, the caster itself can be hit by this action. Independent of targetFriendly — " +
             "e.g. a friendly chain-heal that shouldn't hit the caster, or an AOE that shouldn't hit self.")]
    public bool includeSelf = false;
    public ActionTargetCondition targetCondition = ActionTargetCondition.All;
    [Tooltip("If > 1, hits multiple targets in range (AOE). 1 = single target only")]
    public int maxTargets = 1;
    [Tooltip("Seconds before this action can fire again")]
    public float castCooldown = 2f;

    public bool ScaleEffectsWithUsersStats = true;

    [Header("Health Change")]
    [Tooltip("Multiplier on character attack damage. Negative = damage, Positive = healing, 0 = no change")]
    public float healthChangePercent = 0f;

    [Header("Knockback")]
    [Tooltip("Multiplier on character knockback damage stat. Positive = knockback, Negative = knockback healing, 0 = no knockback")]
    public float knockbackPercent = 0f;

    [Header("Delivery")]
    [Tooltip("Self = zone spawns at caster (aura). Touch = melee zone on target. Projectile = fires projectile toward target")]
    public ZoneSpawnPosition zoneSpawnPosition = ZoneSpawnPosition.Self;
    public bool ZoneTargetsEnemies = false;
    [FormerlySerializedAs("UseProjectile")]
    [HideInInspector] public bool legacyUseProjectile;
    [FormerlySerializedAs("projectileSettings")]
    [HideInInspector] public ProjectileSettings legacyProjectileSettings;

    [Header("Effects")]
    [Tooltip("Status effects applied to each target")]
    public List<StatusEffect> effectsOnHit = new List<StatusEffect>();

    [Header("Zone")]
    public AreaEffectData zoneData;
    [Tooltip("If true, the zone sticks to the target it spawns on (overrides zoneData.sticky)")]
    public bool zoneSticky = false;
    [Tooltip("If true, the caster is excluded from the zone's effect list")]
    public bool excludeCasterFromZone = true;
    public ZoneApplicationMode applicationMode = ZoneApplicationMode.All;

    public bool IsProjectileDelivery => this is ProjectileCombatAction || legacyUseProjectile;
    public virtual ProjectileSettings GetProjectileSettings() => legacyProjectileSettings;

    public virtual CombatAction Clone()
    {
        return CloneAs<CombatAction>();
    }

    public T CloneAs<T>() where T : CombatAction, new()
    {
        var clone = new T();
        CopySettingsTo(clone);
        return clone;
    }

    protected void CopySettingsTo(CombatAction clone)
    {
        clone.actionName = actionName;
        clone.priority = priority;
        clone.definesStoppingRange = definesStoppingRange;
        clone.rangePercent = rangePercent;
        clone.extendsForward = extendsForward;
        clone.targetFriendly = targetFriendly;
        clone.includeSelf = includeSelf;
        clone.targetCondition = targetCondition;
        clone.maxTargets = maxTargets;
        clone.castCooldown = castCooldown;
        clone.ScaleEffectsWithUsersStats = ScaleEffectsWithUsersStats;
        clone.healthChangePercent = healthChangePercent;
        clone.knockbackPercent = knockbackPercent;
        clone.zoneSpawnPosition = zoneSpawnPosition;
        clone.ZoneTargetsEnemies = ZoneTargetsEnemies;
        clone.legacyUseProjectile = legacyUseProjectile;
        clone.legacyProjectileSettings = legacyProjectileSettings != null ? legacyProjectileSettings.Clone() : null;
        clone.effectsOnHit = effectsOnHit != null ? new List<StatusEffect>(effectsOnHit) : new List<StatusEffect>();
        clone.zoneData = zoneData;
        clone.zoneSticky = zoneSticky;
        clone.excludeCasterFromZone = excludeCasterFromZone;
        clone.applicationMode = applicationMode;
    }
}

[System.Serializable]
public class ProjectileSettings
{
    public GameObject prefab;
    [Range(0, 100)] public float speed = 15f;
    [Tooltip("Maximum travel time in seconds before despawning")]
    public float maxTravelTime = 5f;
    [Range(0, 10)] public float maxHeight = 2f;
    public AnimationCurve trajectoryCurve = new AnimationCurve(new Keyframe(0, 0), new Keyframe(0.5f, 1), new Keyframe(1, 0));
    public AnimationCurve axisCorrectionCurve = AnimationCurve.Linear(0, 0, 1, 1);
    public AnimationCurve speedCurve = AnimationCurve.Constant(0, 1, 1);

    public ProjectileSettings Clone()
    {
        return new ProjectileSettings
        {
            prefab = prefab,
            speed = speed,
            maxTravelTime = maxTravelTime,
            maxHeight = maxHeight,
            trajectoryCurve = trajectoryCurve != null ? new AnimationCurve(trajectoryCurve.keys) : null,
            axisCorrectionCurve = axisCorrectionCurve != null ? new AnimationCurve(axisCorrectionCurve.keys) : null,
            speedCurve = speedCurve != null ? new AnimationCurve(speedCurve.keys) : null
        };
    }
}

public enum ActionTargetCondition { All, NotAlreadyAffected }
public enum ZoneSpawnPosition { Self, Touch, Projectile }
public enum ZoneApplicationMode { All, Random }
public enum ZoneShape { Box, Circle }
