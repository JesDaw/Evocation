#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

public static class CombatActionMigrationMenu
{
    [MenuItem("Tools/Combat/Migrate Legacy Combat Actions")]
    static void MigrateLegacyCombatActions()
    {
        string[] assetGuids = AssetDatabase.FindAssets("t:ScriptableStats");
        int migrated = 0;

        foreach (string guid in assetGuids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            ScriptableStats stats = AssetDatabase.LoadAssetAtPath<ScriptableStats>(path);
            if (stats == null || stats.legacyCombatActions == null || stats.legacyCombatActions.Count == 0)
                continue;

            Undo.RecordObject(stats, "Migrate legacy combat actions");
            if (!stats.MigrateLegacyCombatActions())
                continue;

            EditorUtility.SetDirty(stats);
            migrated++;
        }

        AssetDatabase.SaveAssets();
        Debug.Log($"Migrated combat actions on {migrated} ScriptableStats asset(s).");
    }
}
#endif
