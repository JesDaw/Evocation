using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

[CreateAssetMenu(fileName = "CpuStats", menuName = "CPU/Stats", order = 0)]
public class ScriptableStats : ScriptableObject
{
    [InspectorName("Character Data")]
    public ScriptableStatsCharacterData characterData = new ScriptableStatsCharacterData();

    [InspectorName("Value & Level Breakdown")]
    public ScriptableStatsValueData valueAndLevelBreakdown = new ScriptableStatsValueData();
    [InspectorName("Visuals & Animation")]
    public ScriptableStatsVisualData visualsAndAnimation = new ScriptableStatsVisualData();
    [InspectorName("Level")]
    public ScriptableStatsLevelData levelProgression = new ScriptableStatsLevelData();

    [Header("Attack Power")]
    [Range(0, 1000)] public int _AttackDamage;
    [Range(0, 1000)] public float _KnockBackDamage;
    [Range(0, 15)] public float _MoveSpeed;
    [Header("Defensive Power")]
    [Range(0, 1000)] public int _MaxHealth = 1;
    [Range(0, 1000)] public float _KnockBackMaxHealth = 1;
    [Range(0, 30)] public float _HorizontalRange = 3f;
    public float _VerticalRange = 2f;
    [Tooltip("CPU distance for stopping and engaging targets. 0 keeps the previous action-based stopping range until this is configured.")]
    [Min(0f)] public float _EngagementDetectionRange = 0f;
    [Header("Attack frequency")]
    [Tooltip("Extra endlag in seconds (animation recovery time is added on top)")]
    [Range(0, 30)] public float _ExtraEndlag = 0f;
    [Tooltip("Base multiplier for action cooldowns (1.0 = normal speed)")]
    [Range(1, 30)] public float _ActionCooldown = 1f;
    [Header("Knockback Physics")]
    public float _KnockBackVelocity = 10f;
    public float _KnockBackAngle = 45f;
    [Header("CPU Knockback Slide")]
    [Min(0f)] public float _CpuKnockBackDuration = 0.35f;
    [Tooltip("Speed in world units per second over normalized slide time. If empty, the legacy KnockBackVelocity is used as a constant speed.")]
    public AnimationCurve _CpuKnockBackSpeedCurve;

    [Header("Combat Actions")]
    [FormerlySerializedAs("combatActions")]
    [HideInInspector] public List<CombatAction> legacyCombatActions = new List<CombatAction>();

    [InspectorName("Combat Actions")]
    [SerializeReference, SubclassSelector]
    public List<CombatAction> selectableCombatActions = new List<CombatAction>();

    public List<CombatAction> CombatActions =>
        selectableCombatActions != null && selectableCombatActions.Count > 0
            ? selectableCombatActions
            : legacyCombatActions;

    public bool MigrateLegacyCombatActions()
    {
        if (legacyCombatActions == null || legacyCombatActions.Count == 0)
            return false;

        if (selectableCombatActions == null)
            selectableCombatActions = new List<CombatAction>();
        foreach (CombatAction action in legacyCombatActions)
            selectableCombatActions.Add(CombatActionMigration.ConvertLegacyAction(action));

        legacyCombatActions.Clear();
        return true;
    }

    public float GetEngagementDetectionRange()
    {
        if (_EngagementDetectionRange > 0f)
            return _EngagementDetectionRange;

        List<CombatAction> actions = CombatActions;
        if (actions == null || actions.Count == 0)
            return Mathf.Max(0f, _HorizontalRange);

        bool anyDefined = false;
        foreach (CombatAction action in actions)
            if (action != null && action.definesStoppingRange) { anyDefined = true; break; }

        CombatAction highestPriority = null;
        float legacyReach = 0f;
        foreach (CombatAction action in actions)
        {
            if (action == null) continue;
            if (highestPriority == null || action.priority > highestPriority.priority)
                highestPriority = action;
            if (anyDefined && !action.definesStoppingRange) continue;

            float radius = Mathf.Max(0f, _HorizontalRange * action.rangePercent);
            float reach = action.extendsForward ? radius * 1.5f : radius;
            legacyReach = Mathf.Max(legacyReach, reach);
        }

        if (!anyDefined && highestPriority != null)
        {
            float radius = Mathf.Max(0f, _HorizontalRange * highestPriority.rangePercent);
            legacyReach = highestPriority.extendsForward ? radius * 1.5f : radius;
        }

        return legacyReach > 0f ? legacyReach : Mathf.Max(0f, _HorizontalRange);
    }

    // Compatibility accessors keep existing gameplay and editor integrations working
    // while the serialized data is now grouped in the Inspector.
    public int _spawnCost { get => valueAndLevelBreakdown._spawnCost; set => valueAndLevelBreakdown._spawnCost = value; }
    public float _spawnCooldown { get => valueAndLevelBreakdown._spawnCooldown; set => valueAndLevelBreakdown._spawnCooldown = value; }
    public float Level_Total { get => valueAndLevelBreakdown.Level_Total; set => valueAndLevelBreakdown.Level_Total = value; }
    public float Level_Discrepancy { get => valueAndLevelBreakdown.Level_Discrepancy; set => valueAndLevelBreakdown.Level_Discrepancy = value; }
    public float _CalculatedPower { get => valueAndLevelBreakdown._CalculatedPower; set => valueAndLevelBreakdown._CalculatedPower = value; }
    public float _ValueDiscrepancy { get => valueAndLevelBreakdown._ValueDiscrepancy; set => valueAndLevelBreakdown._ValueDiscrepancy = value; }
    public float Attack { get => valueAndLevelBreakdown.Attack; set => valueAndLevelBreakdown.Attack = value; }
    public float Defense { get => valueAndLevelBreakdown.Defense; set => valueAndLevelBreakdown.Defense = value; }
    public float SpaceControl { get => valueAndLevelBreakdown.SpaceControl; set => valueAndLevelBreakdown.SpaceControl = value; }
    public float AttackFrequency { get => valueAndLevelBreakdown.AttackFrequency; set => valueAndLevelBreakdown.AttackFrequency = value; }
    public AnimatorOverrideController _animator { get => visualsAndAnimation._animator; set => visualsAndAnimation._animator = value; }
    public animationRigs[] _Sprites { get => visualsAndAnimation._Sprites; set => visualsAndAnimation._Sprites = value; }
    public float _AnimationMoveSpeed { get => visualsAndAnimation._AnimationMoveSpeed; set => visualsAndAnimation._AnimationMoveSpeed = value; }
    public List<GameObject> vfx { get => visualsAndAnimation.vfx; set => visualsAndAnimation.vfx = value; }
    public List<Vector2> vfxOffsets { get => visualsAndAnimation.vfxOffsets; set => visualsAndAnimation.vfxOffsets = value; }
    public float _AnimationStartupTime { get => visualsAndAnimation._AnimationStartupTime; set => visualsAndAnimation._AnimationStartupTime = value; }
    public float _AnimationRecoveryTime { get => visualsAndAnimation._AnimationRecoveryTime; set => visualsAndAnimation._AnimationRecoveryTime = value; }
    public int level { get => levelProgression.level; set => levelProgression.level = value; }
    public float xp_to_next_lvl { get => levelProgression.xp_to_next_lvl; set => levelProgression.xp_to_next_lvl = value; }
    public float ExpCostMultiplier { get => levelProgression.ExpCostMultiplier; set => levelProgression.ExpCostMultiplier = value; }

    public float TryLevelUp(float xp) => levelProgression.TryLevelUp(xp);

    public float GetCpuKnockBackSpeed(float normalizedTime)
    {
        if (_CpuKnockBackSpeedCurve == null || _CpuKnockBackSpeedCurve.length == 0)
            return Mathf.Max(0f, _KnockBackVelocity);

        return Mathf.Max(0f, _CpuKnockBackSpeedCurve.Evaluate(Mathf.Clamp01(normalizedTime)));
    }

#if UNITY_EDITOR
    private static BalanceConfig _cachedConfig;

    void OnValidate()
    {
        if (UnityEditor.EditorApplication.isUpdating || UnityEditor.BuildPipeline.isBuildingPlayer)
            return;

        UnityEditor.EditorApplication.delayCall -= DelayedValidate;
        UnityEditor.EditorApplication.delayCall += DelayedValidate;
    }

    private void DelayedValidate()
    {
        if (this == null || UnityEditor.EditorApplication.isUpdating)
            return;

        if (_cachedConfig == null)
        {
            string[] guids = UnityEditor.AssetDatabase.FindAssets("t:BalanceConfig");
            if (guids.Length > 0)
            {
                string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guids[0]);
                _cachedConfig = UnityEditor.AssetDatabase.LoadAssetAtPath<BalanceConfig>(path);
            }
        }

        ScriptableStats anchor = _cachedConfig != null ? _cachedConfig.anchorUnit : null;
        BalanceSimulationRunner.CobbDouglasElasticities el = _cachedConfig != null
            ? _cachedConfig.elasticities
            : default;

        if (anchor == null)
        {
            var runner = FindFirstObjectByType<BalanceSimulationRunner>();
            if (runner != null)
            {
                anchor = runner.anchorUnit;
                el = runner.elasticities;
            }
        }

        if (el.scaleConstant <= 0f) el.scaleConstant = 1.0f;
        if (el.e_Health <= 0f && el.e_DPS <= 0f)
        {
            el.e_Health = 0.8f;
            el.e_DPS = 1.0f;
            el.e_Range = 0.5f;
            el.e_MoveSpeed = 0.3f;
        }

        if (anchor != null && anchor != this)
        {
            float anchorCost = anchor._spawnCost > 0 ? anchor._spawnCost : 50f;
            float newPower = BalanceSimulationRunner.EvaluateEstimatedPower(this, anchor, el, anchorCost);
            float newDiscrepancy = newPower - _spawnCost;

            if (!Mathf.Approximately(_CalculatedPower, newPower) || !Mathf.Approximately(_ValueDiscrepancy, newDiscrepancy))
            {
                _CalculatedPower = newPower;
                _ValueDiscrepancy = newDiscrepancy;
                Level_Total = _CalculatedPower;
                Level_Discrepancy = _ValueDiscrepancy;
                UnityEditor.EditorUtility.SetDirty(this);
            }
        }
    }
#endif
}
