#if UNITY_INCLUDE_TESTS
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

public class CombatHitResolutionPlayModeTests
{
    readonly List<GameObject> _objects = new List<GameObject>();
    readonly List<ScriptableStats> _assets = new List<ScriptableStats>();

    [UnityTearDown]
    public IEnumerator TearDown()
    {
        GameObject driver = GameObject.Find("Combat Hit Resolution");
        if (driver != null) Object.Destroy(driver);
        foreach (GameObject go in _objects)
            if (go != null) Object.Destroy(go);
        foreach (ScriptableStats asset in _assets)
            if (asset != null) Object.Destroy(asset);
        yield return null;
        _objects.Clear();
        _assets.Clear();
    }

    [UnityTest]
    public IEnumerator LethalMeleeHitsInSameFrame_KillBothIdenticalUnits()
    {
        Stats enemy = CreateUnit("enemy", "Enemy", true, new Vector2(-0.1f, 0f));
        Stats ally = CreateUnit("ally", "Allies", false, new Vector2(0.1f, 0f));
        CombatAction strike = new CombatAction
        {
            rangePercent = 1f,
            healthChangePercent = -10f,
            ScaleEffectsWithUsersStats = false
        };

        Assert.That(CombatLogic.CalculateHitbox(enemy, strike, ally), Is.True);
        Assert.That(CombatLogic.CalculateHitbox(ally, strike, enemy), Is.True);
        yield return new WaitForEndOfFrame();

        Assert.That(enemy._IsDead, Is.True);
        Assert.That(ally._IsDead, Is.True);
    }

    [UnityTest]
    public IEnumerator DeadPreferredTarget_ReacquiresNearestLiveTargetAtSwing()
    {
        Stats enemy = CreateUnit("enemy", "Enemy", true, Vector2.zero);
        Stats deadTarget = CreateUnit("dead target", "Allies", false, new Vector2(0.2f, 0f));
        Stats liveTarget = CreateUnit("live target", "Allies", false, new Vector2(0.7f, 0f));
        deadTarget._IsDead = true;
        var strike = new CombatAction
        {
            rangePercent = 1f,
            healthChangePercent = -3f,
            ScaleEffectsWithUsersStats = false
        };

        Assert.That(CombatLogic.CalculateHitbox(enemy, strike, deadTarget), Is.True);
        yield return new WaitForEndOfFrame();

        Assert.That(liveTarget._CurrentHealth, Is.EqualTo(7f));
        Assert.That(deadTarget._CurrentHealth, Is.EqualTo(10f));
    }

    [UnityTest]
    public IEnumerator PreferredTargetOutsideAttackRange_ReacquiresNearestLiveTarget()
    {
        Stats enemy = CreateUnit("enemy", "Enemy", true, Vector2.zero);
        Stats movedTarget = CreateUnit("moved target", "Allies", false, new Vector2(4f, 0f));
        Stats liveTarget = CreateUnit("live target", "Allies", false, new Vector2(0.7f, 0f));
        var strike = new CombatAction
        {
            rangePercent = 1f,
            healthChangePercent = -3f,
            ScaleEffectsWithUsersStats = false
        };

        Assert.That(CombatLogic.CalculateHitbox(enemy, strike, movedTarget), Is.True);
        yield return new WaitForEndOfFrame();

        Assert.That(liveTarget._CurrentHealth, Is.EqualTo(7f));
        Assert.That(movedTarget._CurrentHealth, Is.EqualTo(10f));
    }

    [UnityTest]
    public IEnumerator LethalProjectileImpactsInSameFrame_KillBothIdenticalUnits()
    {
        Stats enemy = CreateUnit("enemy", "Enemy", true, new Vector2(-0.1f, 0f));
        Stats ally = CreateUnit("ally", "Allies", false, new Vector2(0.1f, 0f));
        GameObject projectilePrefab = CreateObject("projectile prefab");
        projectilePrefab.AddComponent<Projectile>();
        var shot = new ProjectileCombatAction
        {
            rangePercent = 1f,
            healthChangePercent = -10f,
            ScaleEffectsWithUsersStats = false,
            projectileSettings = new ProjectileSettings
            {
                prefab = projectilePrefab,
                speed = 10f,
                maxTravelTime = 1f,
                maxHeight = 0f,
                trajectoryCurve = AnimationCurve.Linear(0f, 0f, 1f, 0f),
                axisCorrectionCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f),
                speedCurve = AnimationCurve.Constant(0f, 1f, 1f)
            }
        };

        Assert.That(CombatLogic.CalculateHitbox(enemy, shot, ally), Is.True);
        Assert.That(CombatLogic.CalculateHitbox(ally, shot, enemy), Is.True);
        for (int frame = 0; frame < 12 && (!enemy._IsDead || !ally._IsDead); frame++)
            yield return null;

        Assert.That(enemy._IsDead, Is.True);
        Assert.That(ally._IsDead, Is.True);
    }

    [UnityTest]
    public IEnumerator SummonAction_CreatesConfiguredFriendlyCPU()
    {
        Stats summoner = CreateUnit("summoner", "Allies", false, Vector2.zero);
        var minionData = ScriptableObject.CreateInstance<ScriptableStats>();
        _assets.Add(minionData);
        var minionPrefab = CreateObject("minion prefab");
        minionPrefab.AddComponent<Stats>();
        AddSpawnPresentationChildren(minionPrefab.transform);

        GameObject summoned = null;
        var action = new SummonCharacterAction
        {
            characterToSummon = minionData,
            cpuPrefab = minionPrefab
        };
        action.onSummon.AddListener(go => summoned = go);

        Assert.That(action.TrySummon(summoner), Is.True);
        yield return null;

        Assert.That(summoned, Is.Not.Null);
        Assert.That(summoned.GetComponent<Stats>().scriptableStats, Is.SameAs(minionData));
        Assert.That(summoned.tag, Is.EqualTo("Allies"));
        _objects.Add(summoned);
    }

    Stats CreateUnit(string name, string tag, bool enemy, Vector2 position)
    {
        GameObject go = CreateObject(name);
        go.tag = tag;
        go.transform.position = position;
        go.AddComponent<CircleCollider2D>().radius = 0.1f;
        Stats stats = go.AddComponent<Stats>();
        stats._Enemy = enemy;
        stats._HorizontalRange = 1f;
        stats._MaxHealth = 10;
        stats._CurrentHealth = 10f;
        stats._KnockBackMaxHealth = 100f;
        stats._KnockBackHealth = 100f;
        stats._CombatActions = new List<CombatAction>();
        stats._ActionCooldownTimers = new List<float>();
        return stats;
    }

    GameObject CreateObject(string name)
    {
        var go = new GameObject(name);
        _objects.Add(go);
        return go;
    }

    static void AddSpawnPresentationChildren(Transform root)
    {
        var icon = new GameObject("MiniMapIcon");
        icon.transform.SetParent(root, false);
        icon.AddComponent<SpriteRenderer>();

        Transform appearance = new GameObject("Appearance").transform;
        appearance.SetParent(root, false);
        Transform particleParent = new GameObject("PersistentParticleParent").transform;
        particleParent.SetParent(appearance, false);
        Transform effectLocation = new GameObject("EffectZoneLocation").transform;
        effectLocation.SetParent(particleParent, false);
    }
}
#endif
