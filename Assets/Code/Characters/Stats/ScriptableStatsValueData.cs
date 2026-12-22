using UnityEngine;

[System.Serializable]
public class ScriptableStatsValueData
{
    public int _spawnCost;
    public float _spawnCooldown;
    public float Level_Total;
    [HideInInspector] public float Level_Discrepancy;
    public float _CalculatedPower;
    [HideInInspector] public float _ValueDiscrepancy;
    [Tooltip("AttackDamage + KnockbackDamage")] public float Attack;
    [Tooltip("MaxHealth + KnockbackMaxHealth")] public float Defense;
    [Tooltip("HorizontalRange/K_Range + MoveSpeed/K_MoveSpeed")] public float SpaceControl;
    [Tooltip("K_AttackRate*1000 / (Startup + Recovery + extraEndlag)")] public float AttackFrequency;
}
