using UnityEngine;
using UnityEngine.Events;

public class SpawnProjectile : SpecialProjectile
{
    // Direct calls to SpawnCPU do not charge money.
    [SerializeField] bool enemySpawner;
    [SerializeField] ScriptableStats spawnStats;
    [SerializeField] GameObject cpuPrefab;
    [SerializeField] Sprite enemyMiniMapIcon;
    [SerializeField] Sprite allyMiniMapIcon;
    [SerializeField] Vector3 enemyEffectZoneLocalPosition = new Vector3(0f, -0.8f, 0f);
    [SerializeField] Vector3 allyEffectZoneLocalPosition = new Vector3(0f, -0.785f, 0f);
    public UnityEvent<GameObject> onSpawn;
    [SerializeField] bool DebugLogs;

    public ScriptableStats SpawnStats => spawnStats;
    public GameObject CpuPrefab => cpuPrefab;
    public Sprite EnemyMiniMapIcon => enemyMiniMapIcon;
    public Sprite AllyMiniMapIcon => allyMiniMapIcon;
    public Vector3 EnemyEffectZoneLocalPosition => enemyEffectZoneLocalPosition;
    public Vector3 AllyEffectZoneLocalPosition => allyEffectZoneLocalPosition;

    //this script holds some code for enemyspawning but it doesn't uses it,
    //if you want to clean it up feel free to do so :D

    public GameObject SpawnCPU(ScriptableStats stats)
    {
        if (attacker == null)
        {
            Debug.LogWarning("[SpawnProjectile] Cannot spawn CPU: attacker is missing.");
            return null;
        }

        enemySpawner = attacker._Enemy;

        if (stats == null || cpuPrefab == null)
        {
            Debug.LogWarning(
                "[SpawnProjectile] Cannot spawn CPU: missing stats or prefab.");

            return null;
        }

        if (cpuPrefab.GetComponent<Stats>() == null)
        {
            Debug.LogError(
                "[SpawnProjectile] CPU prefab has no Stats component.");

            return null;
        }

        Transform locationTransform = enemySpawner ? EnemyReferenceHolder.Instance : FriendReferenceHolder.Instance;

        if (locationTransform == null)
        {
            Debug.LogWarning("[SpawnProjectile] Cannot spawn CPU: team reference holder is missing.");
            return null;
        }

        GameObject spawnedUnit = Instantiate(
            cpuPrefab,
            attacker.transform.position,
            SpawnObjects.GetUprightCpuRotation(locationTransform),
            locationTransform
        );
        spawnedUnit.transform.rotation = SpawnObjects.GetUprightCpuRotation(locationTransform);

        Stats unitStats = spawnedUnit.GetComponent<Stats>();

        if (unitStats == null)
        {
            Debug.LogError(
                "[SpawnObjects] Spawned unit has no Stats component.");

            Destroy(spawnedUnit);
            return null;
        }

        unitStats.scriptableStats = stats;
        unitStats._Enemy = enemySpawner;
        unitStats.InitializeStats();

        string unitTag = enemySpawner ? "Enemy" : "Allies";
        spawnedUnit.tag = unitTag;

        SpawnObjects.ApplyCpuSpawnPresentation(
            spawnedUnit,
            enemySpawner,
            enemySpawner ? enemyMiniMapIcon : allyMiniMapIcon,
            enemySpawner ? enemyEffectZoneLocalPosition : allyEffectZoneLocalPosition
        );
        RandomizeAppearancePosition(spawnedUnit);
        spawnedUnit.transform.rotation = SpawnObjects.GetUprightCpuRotation(locationTransform);

        onSpawn?.Invoke(spawnedUnit);

        if (DebugLogs)
        {
            Debug.Log(
                $"Spawned {unitTag} on layer: " +
                $"{LayerMask.LayerToName(spawnedUnit.layer)}");
        }

        return spawnedUnit;
    }

    void RandomizeAppearancePosition(GameObject unit)
    {
        if (unit == null)
            return;

        Transform appearance = unit.transform.Find("CpuAppearance");

        if (appearance == null)
            appearance = unit.transform.Find("Appearance");

        if (appearance == null)
            return;

        float randomY = Random.Range(-0.5f, 0.5f);
        Vector3 pos = appearance.position;

        pos.y += randomY;
        pos.z += randomY;

        appearance.position = pos;
    }

    void Start()
    {
        SpawnCPU(spawnStats);
        Destroy(this.gameObject);
    }
}
