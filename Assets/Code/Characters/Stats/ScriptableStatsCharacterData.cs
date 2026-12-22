using UnityEngine;

[System.Serializable]
public class ScriptableStatsCharacterData
{
    public string characterName;
    public int RelationshipClanID;
    public int RelationshipLevelRequironment;
    [TextArea] public string description;
    public Sprite portrait;
    public Sprite headshot;
    public SoundEffect soundEffect;
    public SoundEffect spawnSound;
}
