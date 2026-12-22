using UnityEngine;

[System.Serializable]
public class ScriptableStatsLevelData
{
    public int level = 1;
    public float xp_to_next_lvl = 100;
    public float ExpCostMultiplier = .5f;

    public float TryLevelUp(float xp)
    {
        if (xp <= xp_to_next_lvl)
        {
            ChangeLevel();
            return xp - xp_to_next_lvl;
        }

        Debug.Log($"need {xp_to_next_lvl - xp} mroe exp");
        return xp;
    }

    void ChangeLevel()
    {
        level += 1;
        xp_to_next_lvl *= Mathf.Pow((1 + ExpCostMultiplier), level);
    }
}
