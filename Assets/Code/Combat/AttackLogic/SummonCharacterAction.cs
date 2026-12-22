using System;
using UnityEngine;
using UnityEngine.Events;

[Serializable]
public sealed class SummonCharacterAction : CombatAction
{
    [Header("Summon")]
    public ScriptableStats characterToSummon;
    public GameObject cpuPrefab;
    public Vector3 spawnOffset;
    public Sprite enemyMiniMapIcon;
    public Sprite allyMiniMapIcon;
    public Vector3 enemyEffectZoneLocalPosition = new Vector3(0f, -0.8f, 0f);
    public Vector3 allyEffectZoneLocalPosition = new Vector3(0f, -0.785f, 0f);
    public UnityEvent<GameObject> onSummon = new UnityEvent<GameObject>();

    public override CombatAction Clone()
    {
        var clone = CloneAs<SummonCharacterAction>();
        clone.characterToSummon = characterToSummon;
        clone.cpuPrefab = cpuPrefab;
        clone.spawnOffset = spawnOffset;
        clone.enemyMiniMapIcon = enemyMiniMapIcon;
        clone.allyMiniMapIcon = allyMiniMapIcon;
        clone.enemyEffectZoneLocalPosition = enemyEffectZoneLocalPosition;
        clone.allyEffectZoneLocalPosition = allyEffectZoneLocalPosition;
        return clone;
    }

    public bool TrySummon(Stats summoner)
    {
        if (summoner == null || characterToSummon == null || cpuPrefab == null)
            return false;

        bool isEnemy = summoner._Enemy;
        Transform teamParent = isEnemy ? EnemyReferenceHolder.Instance : FriendReferenceHolder.Instance;
        Quaternion rotation = SpawnObjects.GetUprightCpuRotation(teamParent != null ? teamParent : summoner.transform);
        GameObject spawned = UnityEngine.Object.Instantiate(
            cpuPrefab,
            summoner.transform.position + spawnOffset,
            rotation,
            teamParent);

        Stats spawnedStats = spawned.GetComponent<Stats>();
        if (spawnedStats == null)
        {
            UnityEngine.Object.Destroy(spawned);
            return false;
        }

        spawnedStats.scriptableStats = characterToSummon;
        spawnedStats._Enemy = isEnemy;
        spawnedStats.InitializeStats();
        spawned.tag = isEnemy ? "Enemy" : "Allies";

        SpawnObjects.ApplyCpuSpawnPresentation(
            spawned,
            isEnemy,
            isEnemy ? enemyMiniMapIcon : allyMiniMapIcon,
            isEnemy ? enemyEffectZoneLocalPosition : allyEffectZoneLocalPosition);
        SpawnObjects.SetCpuTeamLayer(spawned, isEnemy);

        Transform appearance = spawned.transform.Find("CpuAppearance") ?? spawned.transform.Find("Appearance");
        if (appearance != null)
        {
            float randomY = UnityEngine.Random.Range(-0.5f, 0.5f);
            appearance.position += new Vector3(0f, randomY, randomY);
        }

        spawned.transform.rotation = rotation;
        onSummon?.Invoke(spawned);
        return true;
    }
}
