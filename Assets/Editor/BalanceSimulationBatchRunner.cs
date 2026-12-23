#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Batch-mode entry points for running the Balancing scene without Inspector interaction.
/// Example: Unity -batchmode -nographics -projectPath <project> -executeMethod BalanceSimulationBatchRunner.RunQuickPreview
/// </summary>
[InitializeOnLoad]
public static class BalanceSimulationBatchRunner
{
    const string ScenePath = "Assets/Scenes/Utility/Balancing.unity";
    const string PendingKey = "Evocation.BalanceBatch.Pending";
    const string QuickKey = "Evocation.BalanceBatch.Quick";
    const string ReactiveOnlyKey = "Evocation.BalanceBatch.ReactiveOnly";
    const string StartedKey = "Evocation.BalanceBatch.Started";
    static float _lastProgressLogTime;

    static BalanceSimulationBatchRunner()
    {
        EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        if (SessionState.GetBool(PendingKey, false) && Application.isPlaying)
        {
            EditorApplication.update -= PollRunner;
            EditorApplication.update += PollRunner;
        }
    }

    public static void RunConfiguredScene()
    {
        BeginRun(false);
    }

    public static void RunQuickPreview()
    {
        BeginRun(true);
    }

    public static void RunReactiveQuickPreview()
    {
        BeginRun(true, true);
    }

    static void BeginRun(bool quickPreview, bool reactiveOnly = false)
    {
        if (!Application.isBatchMode)
        {
            Debug.LogError("[BalanceBatch] These entry points are for Unity batch mode.");
            EditorApplication.Exit(1);
            return;
        }

        SessionState.SetBool(PendingKey, true);
        SessionState.SetBool(QuickKey, quickPreview);
        SessionState.SetBool(ReactiveOnlyKey, reactiveOnly);
        SessionState.SetBool(StartedKey, false);
        EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        EditorApplication.isPlaying = true;
    }

    static void OnPlayModeStateChanged(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(PendingKey, false))
            return;

        EditorApplication.update -= PollRunner;
        EditorApplication.update += PollRunner;
    }

    static void PollRunner()
    {
        if (!Application.isPlaying) return;

        BalanceSimulationRunner runner = Object.FindFirstObjectByType<BalanceSimulationRunner>();
        if (runner == null)
        {
            Fail("No BalanceSimulationRunner was found in the Balancing scene.");
            return;
        }

        if (!SessionState.GetBool(StartedKey, false))
        {
            bool reactiveOnly = SessionState.GetBool(ReactiveOnlyKey, false);
            if (reactiveOnly) ApplyReactiveQuickPreviewSettings(runner);
            else if (SessionState.GetBool(QuickKey, false)) ApplyQuickPreviewSettings(runner);
            runner.diagnosticCsvFileName = "BalanceSimulationBatch_" + System.DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv";
            _lastProgressLogTime = Time.realtimeSinceStartup;
            if (reactiveOnly) runner.StartReactiveValidationSuite();
            else runner.StartSimulationSuite();
            SessionState.SetBool(StartedKey, true);
            return;
        }

        if (runner.isRunning)
        {
            if (Time.realtimeSinceStartup - _lastProgressLogTime >= 15f)
            {
                _lastProgressLogTime = Time.realtimeSinceStartup;
                Debug.Log("[BalanceBatch] " + runner.currentStatus);
            }
            return;
        }
        bool reactiveOnlyRun = SessionState.GetBool(ReactiveOnlyKey, false);
        if (reactiveOnlyRun
            ? runner.reactiveTrialResults == null || runner.reactiveTrialResults.Count == 0
            : runner.results == null || runner.results.Count == 0)
        {
            Fail("The simulation ended without results. Check the log for runner configuration errors.");
            return;
        }

        runner.ExportDiagnosticCSV();
        Debug.Log("[BalanceBatch] Simulation and CSV export completed.");
        Cleanup();
        EditorApplication.Exit(0);
    }

    static void ApplyReactiveQuickPreviewSettings(BalanceSimulationRunner runner)
    {
        runner.AutoWireReferences();
        runner.simulationTimeScale = 12f;
        runner.reactiveTrialsPerPair = 1;
        runner.reactiveUseAllPairs = false;
        runner.reactiveIncludeSyntheticProfiles = false;
        runner.reactiveSelectedPairs = BuildQuickPreviewPairs(runner);
    }

    static void ApplyQuickPreviewSettings(BalanceSimulationRunner runner)
    {
        runner.AutoWireReferences();
        runner.simulationTimeScale = 12f;
        runner.syntheticTrainingUnitCount = 16;
        runner.repeatsPerUnit = 1;
        runner.maxAnchorsPerTrial = 8;
        runner.testBothOrientations = true;
        runner.reactiveTrialsPerPair = 1;
        runner.reactiveUseAllPairs = false;
        runner.reactiveSelectedPairs = BuildQuickPreviewPairs(runner);
        runner.autoUpdateScriptableStats = false;
        runner.saveFittedModelsToBalanceConfig = false;
    }

    static System.Collections.Generic.List<BalanceSimulationRunner.ReactivePairing> BuildQuickPreviewPairs(BalanceSimulationRunner runner)
    {
        var pairs = new System.Collections.Generic.List<BalanceSimulationRunner.ReactivePairing>();
        var units = new System.Collections.Generic.List<ScriptableStats>();
        if (runner.anchorUnit != null) units.Add(runner.anchorUnit);
        if (runner.all_clan_stats != null)
            foreach (ClanStats clan in runner.all_clan_stats)
                if (clan != null && clan.all_stats_scripts != null)
                    foreach (ScriptableStats unit in clan.all_stats_scripts)
                        if (unit != null && !units.Contains(unit)) units.Add(unit);
        if (runner.extraUnitsToTest != null)
            foreach (ScriptableStats unit in runner.extraUnitsToTest)
                if (unit != null && !units.Contains(unit)) units.Add(unit);

        if (units.Count < 2) return pairs;
        ScriptableStats anchor = runner.anchorUnit != null ? runner.anchorUnit : units[0];
        pairs.Add(new BalanceSimulationRunner.ReactivePairing { teamA = anchor, teamB = anchor });
        int added = 0;
        foreach (ScriptableStats unit in units)
        {
            if (unit == null || unit == anchor) continue;
            pairs.Add(new BalanceSimulationRunner.ReactivePairing { teamA = anchor, teamB = unit });
            added++;
            if (added >= 3) break;
        }
        return pairs;
    }

    static void Fail(string message)
    {
        Debug.LogError("[BalanceBatch] " + message);
        Cleanup();
        EditorApplication.Exit(1);
    }

    static void Cleanup()
    {
        EditorApplication.update -= PollRunner;
        SessionState.SetBool(PendingKey, false);
        SessionState.SetBool(QuickKey, false);
        SessionState.SetBool(ReactiveOnlyKey, false);
        SessionState.SetBool(StartedKey, false);
    }
}
#endif
