#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

/// <summary>Editor menu for exporting the current unified AI run to a folder you choose.</summary>
public static class AIUnifiedCSVMenu
{
    [MenuItem("Tools/AI/Export Unified AI CSV (Choose Folder)")]
    static void ChooseAndExport()
    {
        if (EditorApplication.isPlaying)
        {
            AILevelHarness harness = Object.FindFirstObjectByType<AILevelHarness>();
            if (harness == null)
            {
                EditorUtility.DisplayDialog("Unified AI CSV", "No active AILevelHarness found in Play Mode.", "OK");
                return;
            }
            harness.ExportUnifiedCsv(); // uses the current live histories
            return;
        }

        // After Play Mode, the scene's harness is a different instance with empty histories.
        // Copy the auto-saved runtime reports instead of exporting a header-only pair.
        string candidateFile, eventFile;
        if (!AIUnifiedCSV.TryGetLatestSavedRun(out candidateFile, out eventFile))
        {
            EditorUtility.DisplayDialog("Unified AI CSV", "No saved run found yet. Enter Play Mode, run the AI, " +
                "and stop Play Mode; the reports are automatically saved.", "OK");
            return;
        }
        const string key = "AIUnifiedCSV.LastExportDirectory";
        string initial = EditorPrefs.GetString(key, Application.dataPath);
        if (!System.IO.Directory.Exists(initial)) initial = Application.dataPath;
        string folder = EditorUtility.OpenFolderPanel("Choose folder for last Unified AI run", initial, "");
        if (string.IsNullOrEmpty(folder)) return;
        EditorPrefs.SetString(key, folder);
        AIUnifiedCSV.TryCopyLatestSavedRun(folder);
    }

    [MenuItem("Tools/AI/Export Unified AI CSV (Default Folder)")]
    static void ExportDefault()
    {
        if (EditorApplication.isPlaying)
        {
            AILevelHarness harness = Object.FindFirstObjectByType<AILevelHarness>();
            if (harness == null)
            {
                EditorUtility.DisplayDialog("Unified AI CSV", "No active AILevelHarness found in Play Mode.", "OK");
                return;
            }
            harness.ExportUnifiedCsvToDefaultFolder();
        }
        else
        {
            // Do not manufacture empty files from the Edit Mode scene object.
            if (AIUnifiedCSV.LogLatestSavedRun())
                EditorUtility.RevealInFinder(AIUnifiedCSV.DefaultDirectory);
        }
    }
    [MenuItem("Tools/AI/Open Default Unified AI CSV Folder")]
    static void OpenDefaultFolder()
    {
        string folder = AIUnifiedCSV.DefaultDirectory;
        System.IO.Directory.CreateDirectory(folder);
        EditorUtility.RevealInFinder(folder);
    }
}
#endif
