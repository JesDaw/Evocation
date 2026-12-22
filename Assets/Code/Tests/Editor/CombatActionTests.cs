#if UNITY_INCLUDE_TESTS
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

public class CombatActionTests
{
    readonly List<GameObject> _objects = new List<GameObject>();
    readonly List<Object> _assets = new List<Object>();

    [TearDown]
    public void TearDown()
    {
        foreach (GameObject go in _objects)
            if (go != null) Object.DestroyImmediate(go);
        foreach (Object asset in _assets)
            if (asset != null) Object.DestroyImmediate(asset);
        _objects.Clear();
        _assets.Clear();
    }

    [Test]
    public void EngagementRange_IsIndependentFromActionHitRange()
    {
        var statsAsset = ScriptableObject.CreateInstance<ScriptableStats>();
        _assets.Add(statsAsset);
        statsAsset._HorizontalRange = 4f;
        statsAsset._EngagementDetectionRange = 11f;
        statsAsset.legacyCombatActions.Add(new CombatAction { rangePercent = 0.5f });

        Stats liveStats = CreateStats("attacker");
        liveStats._HorizontalRange = statsAsset._HorizontalRange;
        var action = new CombatAction { rangePercent = 0.5f };

        Assert.That(statsAsset.GetEngagementDetectionRange(), Is.EqualTo(11f));
        Assert.That(CombatLogic.GetAttackRadius(liveStats, action), Is.EqualTo(2f));
    }

    [Test]
    public void LegacyEngagementRange_FallsBackToPreviousStoppingRange()
    {
        var statsAsset = ScriptableObject.CreateInstance<ScriptableStats>();
        _assets.Add(statsAsset);
        statsAsset._HorizontalRange = 4f;
        statsAsset.legacyCombatActions.Add(new CombatAction
        {
            rangePercent = 2f,
            extendsForward = true,
            definesStoppingRange = true
        });

        Assert.That(statsAsset.GetEngagementDetectionRange(), Is.EqualTo(12f));
    }

    [Test]
    public void ManagedCombatActions_RoundTripDerivedTypes()
    {
        var statsAsset = ScriptableObject.CreateInstance<ScriptableStats>();
        _assets.Add(statsAsset);
        statsAsset.selectableCombatActions.Add(new ProjectileCombatAction
        {
            actionName = "Projectile",
            projectileSettings = new ProjectileSettings { speed = 23f }
        });
        statsAsset.selectableCombatActions.Add(new SummonCharacterAction { actionName = "Summon" });

        string json = EditorJsonUtility.ToJson(statsAsset);
        var restored = ScriptableObject.CreateInstance<ScriptableStats>();
        _assets.Add(restored);
        EditorJsonUtility.FromJsonOverwrite(json, restored);

        Assert.That(restored.CombatActions[0], Is.TypeOf<ProjectileCombatAction>());
        Assert.That(restored.CombatActions[1], Is.TypeOf<SummonCharacterAction>());
        Assert.That(((ProjectileCombatAction)restored.CombatActions[0]).projectileSettings.speed, Is.EqualTo(23f));
    }

    [Test]
    public void LegacyProjectileAction_MigratesToProjectileSubtype()
    {
        var prefab = CreateObject("projectile prefab");
        var source = new CombatAction
        {
            legacyUseProjectile = true,
            legacyProjectileSettings = new ProjectileSettings { prefab = prefab, speed = 17f },
            healthChangePercent = -1f
        };

        CombatAction converted = CombatActionMigration.ConvertLegacyAction(source);

        Assert.That(converted, Is.TypeOf<ProjectileCombatAction>());
        Assert.That(converted.IsProjectileDelivery, Is.True);
        Assert.That(((ProjectileCombatAction)converted).projectileSettings.speed, Is.EqualTo(17f));
    }

    [Test]
    public void LegacySummonAction_MigratesToSummonSubtype()
    {
        var prefab = CreateObject("summon prefab");
        prefab.AddComponent<SpawnProjectile>();
        var source = new CombatAction
        {
            legacyUseProjectile = true,
            legacyProjectileSettings = new ProjectileSettings { prefab = prefab }
        };

        CombatAction converted = CombatActionMigration.ConvertLegacyAction(source);

        Assert.That(converted, Is.TypeOf<SummonCharacterAction>());
        Assert.That(converted.IsProjectileDelivery, Is.False);
    }

    [Test]
    public void TargetTracker_KeepsFirstObservedUnitWhenTargetsOverlap()
    {
        var action = new CombatAction();
        Stats first = CreateStats("first");
        Stats second = CreateStats("second");
        first.transform.position = second.transform.position = Vector3.zero;
        var tracker = new CombatTargetTracker();

        tracker.Observe(action, new[] { first });
        List<Stats> ordered = tracker.OrderCandidates(action, Vector2.zero, new[] { second, first });

        Assert.That(ordered[0], Is.SameAs(first));
    }

    [Test]
    public void TargetTracker_PrefersCurrentValidTargetThenNearestFallback()
    {
        var action = new CombatAction();
        Stats near = CreateStats("near");
        Stats far = CreateStats("far");
        near.transform.position = new Vector3(1f, 0f, 0f);
        far.transform.position = new Vector3(3f, 0f, 0f);
        var tracker = new CombatTargetTracker();

        List<Stats> preferred = tracker.OrderCandidates(action, Vector2.zero, new[] { near, far }, far);
        List<Stats> fallback = tracker.OrderCandidates(action, Vector2.zero, new[] { near, far });

        Assert.That(preferred[0], Is.SameAs(far));
        Assert.That(fallback[0], Is.SameAs(near));
    }

    [Test]
    public void MigrateLegacyCombatActions_ConvertsAndClearsOldList()
    {
        var statsAsset = ScriptableObject.CreateInstance<ScriptableStats>();
        _assets.Add(statsAsset);
        statsAsset.legacyCombatActions.Add(new CombatAction { actionName = "old" });

        Assert.That(statsAsset.MigrateLegacyCombatActions(), Is.True);
        Assert.That(statsAsset.selectableCombatActions.Count, Is.EqualTo(1));
        Assert.That(statsAsset.selectableCombatActions[0].actionName, Is.EqualTo("old"));
        Assert.That(statsAsset.legacyCombatActions, Is.Empty);
    }

    Stats CreateStats(string name)
    {
        GameObject go = CreateObject(name);
        return go.AddComponent<Stats>();
    }

    GameObject CreateObject(string name)
    {
        var go = new GameObject(name);
        _objects.Add(go);
        return go;
    }
}
#endif
