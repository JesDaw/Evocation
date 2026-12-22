public static class CombatActionMigration
{
    public static CombatAction ConvertLegacyAction(CombatAction source)
    {
        if (source == null)
            return null;

        if (!source.IsProjectileDelivery)
            return source.Clone();

        ProjectileSettings settings = source.GetProjectileSettings();
        SpawnProjectile summon = settings != null && settings.prefab != null
            ? settings.prefab.GetComponent<SpawnProjectile>()
            : null;

        if (summon != null)
        {
            var convertedSummon = source.CloneAs<SummonCharacterAction>();
            convertedSummon.characterToSummon = summon.SpawnStats;
            convertedSummon.cpuPrefab = summon.CpuPrefab;
            convertedSummon.enemyMiniMapIcon = summon.EnemyMiniMapIcon;
            convertedSummon.allyMiniMapIcon = summon.AllyMiniMapIcon;
            convertedSummon.enemyEffectZoneLocalPosition = summon.EnemyEffectZoneLocalPosition;
            convertedSummon.allyEffectZoneLocalPosition = summon.AllyEffectZoneLocalPosition;
            convertedSummon.legacyUseProjectile = false;
            convertedSummon.legacyProjectileSettings = null;
            return convertedSummon;
        }

        var projectile = source.CloneAs<ProjectileCombatAction>();
        projectile.projectileSettings = settings != null ? settings.Clone() : null;
        projectile.legacyUseProjectile = false;
        projectile.legacyProjectileSettings = null;
        return projectile;
    }
}
