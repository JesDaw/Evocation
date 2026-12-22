using System;
using UnityEngine;

[Serializable]
public sealed class ProjectileCombatAction : CombatAction
{
    [Header("Projectile")]
    public ProjectileSettings projectileSettings = new ProjectileSettings();

    public override ProjectileSettings GetProjectileSettings() =>
        projectileSettings != null ? projectileSettings : legacyProjectileSettings;

    public override CombatAction Clone()
    {
        var clone = CloneAs<ProjectileCombatAction>();
        ProjectileSettings settings = GetProjectileSettings();
        clone.projectileSettings = settings != null ? settings.Clone() : null;
        clone.legacyUseProjectile = false;
        clone.legacyProjectileSettings = null;
        return clone;
    }
}
