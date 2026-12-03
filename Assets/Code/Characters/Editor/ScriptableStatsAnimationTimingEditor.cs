#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Adds attack-animation timing discovery to the ScriptableStats inspector and
/// provides a project-wide, non-destructive audit window.
///
/// Place this file anywhere under an Assets/Editor/ folder.
/// </summary>
[CustomEditor(typeof(ScriptableStats))]
[CanEditMultipleObjects]
public sealed class ScriptableStatsAnimationTimingEditor : Editor
{
    private const string AttackEventName = "attackAnimationEnd";
    private const float ApplyToleranceMs = 0.5f;

    private ScriptableStats _stats;
    private List<AttackTimingCandidate> _candidates = new List<AttackTimingCandidate>();
    private int _selectedCandidate;
    private bool _hasScanned;
    private string _scanMessage = "Scan the assigned Animator Override Controller to find the attack event.";
    private bool _showAppliedMessage;

    private void OnEnable()
    {
        _stats = target as ScriptableStats;
        Scan();
    }

    public override void OnInspectorGUI()
    {
        serializedObject.Update();
        DrawDefaultInspector();
        serializedObject.ApplyModifiedProperties();

        if (targets.Length != 1)
        {
            EditorGUILayout.Space();
            EditorGUILayout.HelpBox(
                "Animation timing tools are available when inspecting one ScriptableStats asset at a time.",
                MessageType.Info);
            return;
        }

        DrawAnimationTimingSection();
    }

    private void DrawAnimationTimingSection()
    {
        EditorGUILayout.Space(12f);
        EditorGUILayout.LabelField("Automatic Attack Animation Timing", EditorStyles.boldLabel);

        EditorGUILayout.HelpBox(
            "Finds the '" + AttackEventName + "' Animation Event in the effective clips of this asset's " +
            "Animator Override Controller. Startup is the event timestamp; recovery is the remaining clip duration. " +
            "Values are written to the existing millisecond fields only when you press Apply.",
            MessageType.Info);

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Scan / Refresh"))
                Scan();

            using (new EditorGUI.DisabledScope(!_hasScanned || _candidates.Count == 0))
            {
                if (GUILayout.Button("Validate Current Values"))
                    ShowValidationDialog();
            }
        }

        if (!_hasScanned)
        {
            EditorGUILayout.HelpBox(_scanMessage, MessageType.Info);
            return;
        }

        if (_candidates.Count == 0)
        {
            EditorGUILayout.HelpBox(_scanMessage, MessageType.Warning);
            return;
        }

        if (_candidates.Count > 1)
        {
            EditorGUILayout.HelpBox(
                "Multiple clips/events contain the attack signal. Select the clip that is actually used by the attack state. " +
                "Nothing will be applied automatically while this is ambiguous.",
                MessageType.Warning);

            string[] labels = new string[_candidates.Count];
            for (int i = 0; i < _candidates.Count; i++)
                labels[i] = _candidates[i].DisplayName;

            _selectedCandidate = Mathf.Clamp(_selectedCandidate, 0, _candidates.Count - 1);
            _selectedCandidate = EditorGUILayout.Popup("Attack clip / event", _selectedCandidate, labels);
        }

        AttackTimingCandidate candidate = _candidates[Mathf.Clamp(_selectedCandidate, 0, _candidates.Count - 1)];
        DrawCandidate(candidate);

        bool isCurrent = IsCurrentValue(candidate, _stats);
        EditorGUILayout.Space(4f);

        EditorGUILayout.HelpBox(
            isCurrent
                ? "The current ScriptableStats timing values match this animation event."
                : "The current ScriptableStats timing values differ from the detected animation timing.",
            isCurrent ? MessageType.Info : MessageType.Warning);

        using (new EditorGUI.DisabledScope(isCurrent))
        {
            if (GUILayout.Button("Apply Detected Timing to ScriptableStats", GUILayout.Height(28f)))
                Apply(candidate);
        }

        if (_showAppliedMessage)
            EditorGUILayout.HelpBox("Attack timing was applied and the ScriptableStats asset was saved.", MessageType.Info);
    }

    private void DrawCandidate(AttackTimingCandidate candidate)
    {
        EditorGUILayout.Space(4f);
        EditorGUILayout.LabelField("Detected Animation", EditorStyles.boldLabel);
        EditorGUILayout.LabelField("Clip", candidate.Clip != null ? candidate.Clip.name : "(missing)");
        EditorGUILayout.LabelField("Length", candidate.ClipLengthSeconds.ToString("F4") + " s");
        EditorGUILayout.LabelField("Frame rate", candidate.FrameRate.ToString("F2") + " FPS");
        EditorGUILayout.LabelField("Attack event", candidate.EventTimeSeconds.ToString("F4") + " s");
        EditorGUILayout.LabelField("Approx. event frame", candidate.EventFrame.ToString("F2"));
        EditorGUILayout.LabelField("Approx. total frames", candidate.TotalFrames.ToString("F2"));

        EditorGUILayout.Space(3f);
        EditorGUILayout.LabelField("Derived Values", EditorStyles.boldLabel);
        EditorGUILayout.LabelField("Startup", candidate.StartupMilliseconds.ToString("F2") + " ms");
        EditorGUILayout.LabelField("Recovery", candidate.RecoveryMilliseconds.ToString("F2") + " ms");
        EditorGUILayout.LabelField(
            "Startup + recovery",
            (candidate.StartupMilliseconds + candidate.RecoveryMilliseconds).ToString("F2") + " ms");

        if (candidate.Clip != null && candidate.Clip.isLooping)
        {
            EditorGUILayout.HelpBox(
                "The selected clip is marked as looping. CpuCombatActionState waits for Animator normalizedTime >= 1, " +
                "so verify that this state exits after the first loop as intended.",
                MessageType.Warning);
        }

        EditorGUILayout.HelpBox(
            "Timing is derived from clip time and assumes the attack Animator state plays at normal speed (1x). " +
            "Animator speed multipliers, state speed parameters, transitions, and runtime pauses can change wall-clock timing.",
            MessageType.None);
    }

    private void Scan()
    {
        _hasScanned = true;
        _selectedCandidate = 0;
        _candidates = ScriptableStatsAnimationTimingUtility.FindAttackEvents(_stats, out _scanMessage);
        Repaint();
    }

    private void Apply(AttackTimingCandidate candidate)
    {
        if (_stats == null || candidate == null || candidate.Clip == null)
            return;

        if (_candidates.Count > 1 && _selectedCandidate < 0)
            return;

        Undo.RecordObject(_stats, "Apply Attack Animation Timing");
        _stats._AnimationStartupTime = candidate.StartupMilliseconds;
        _stats._AnimationRecoveryTime = candidate.RecoveryMilliseconds;
        EditorUtility.SetDirty(_stats);
        AssetDatabase.SaveAssets();

        serializedObject.Update();
        _showAppliedMessage = true;
        Debug.Log(
            "[Animation Timing] Applied to " + _stats.name +
            ": startup " + candidate.StartupMilliseconds.ToString("F2", CultureInfo.InvariantCulture) +
            " ms, recovery " + candidate.RecoveryMilliseconds.ToString("F2", CultureInfo.InvariantCulture) +
            " ms from clip '" + candidate.Clip.name + "'.",
            _stats);

        Repaint();
    }

    private void ShowValidationDialog()
    {
        if (_candidates.Count == 0)
            return;

        AttackTimingCandidate candidate = _candidates[Mathf.Clamp(_selectedCandidate, 0, _candidates.Count - 1)];
        float startupDelta = Mathf.Abs(_stats._AnimationStartupTime - candidate.StartupMilliseconds);
        float recoveryDelta = Mathf.Abs(_stats._AnimationRecoveryTime - candidate.RecoveryMilliseconds);

        string message =
            "Detected clip: " + candidate.Clip.name + "\n\n" +
            "Startup: current " + _stats._AnimationStartupTime.ToString("F2") +
            " ms; detected " + candidate.StartupMilliseconds.ToString("F2") +
            " ms; difference " + startupDelta.ToString("F2") + " ms.\n\n" +
            "Recovery: current " + _stats._AnimationRecoveryTime.ToString("F2") +
            " ms; detected " + candidate.RecoveryMilliseconds.ToString("F2") +
            " ms; difference " + recoveryDelta.ToString("F2") + " ms.\n\n" +
            "Extra endlag is separate and is not modified.";

        EditorUtility.DisplayDialog("Attack Timing Validation", message, "OK");
    }

    private static bool IsCurrentValue(AttackTimingCandidate candidate, ScriptableStats stats)
    {
        return stats != null &&
               Mathf.Abs(stats._AnimationStartupTime - candidate.StartupMilliseconds) <= ApplyToleranceMs &&
               Mathf.Abs(stats._AnimationRecoveryTime - candidate.RecoveryMilliseconds) <= ApplyToleranceMs;
    }
}

/// <summary>
/// Project-wide audit with an explicit, undoable batch-correction action.
/// </summary>
public sealed class ScriptableStatsAnimationTimingAuditWindow : EditorWindow
{
    private readonly List<AuditRow> _rows = new List<AuditRow>();
    private Vector2 _scroll;
    private bool _hasScanned;

    [MenuItem("Tools/AI/Animation Timing Audit")]
    private static void Open()
    {
        GetWindow<ScriptableStatsAnimationTimingAuditWindow>("Animation Timing Audit");
    }

    private void OnGUI()
    {
        EditorGUILayout.LabelField("ScriptableStats Attack Timing Audit", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox(
            "Scans every ScriptableStats asset for the '" +
            ScriptableStatsAnimationTimingUtility.AttackEventName +
            "' Animation Event. Batch correction only changes assets with exactly one matching event; missing or ambiguous assets are skipped.",
            MessageType.Info);

        using (new EditorGUILayout.HorizontalScope())
        {
            if (GUILayout.Button("Scan All ScriptableStats", GUILayout.Height(28f)))
                ScanAll();

            using (new EditorGUI.DisabledScope(!_hasScanned || _rows.Count == 0))
            {
                if (GUILayout.Button("Export CSV", GUILayout.Height(28f)))
                    ExportCsv();
            }
        }

        if (!_hasScanned)
        {
            EditorGUILayout.HelpBox("Run a scan to inspect animation timing across the project.", MessageType.None);
            return;
        }

        int valid = 0;
        int missing = 0;
        int ambiguous = 0;
        int noController = 0;

        foreach (AuditRow row in _rows)
        {
            if (row.Status == "OK") valid++;
            else if (row.Status == "Missing event") missing++;
            else if (row.Status == "Ambiguous") ambiguous++;
            else if (row.Status == "No override controller") noController++;
        }

        int correctable = GetCorrectableRows().Count;
        EditorGUILayout.LabelField(
            "Assets: " + _rows.Count +
            "   Unique event: " + valid +
            "   Missing event: " + missing +
            "   Ambiguous: " + ambiguous +
            "   No controller: " + noController,
            EditorStyles.miniBoldLabel);
        EditorGUILayout.LabelField(
            "Unambiguous assets eligible for automatic correction: " + correctable,
            EditorStyles.miniLabel);

        using (new EditorGUI.DisabledScope(!_hasScanned || correctable == 0))
        {
            if (GUILayout.Button("Correct All Unambiguous Animation Timings", GUILayout.Height(32f)))
                CorrectAllUnambiguous();
        }

        EditorGUILayout.Space(4f);
        _scroll = EditorGUILayout.BeginScrollView(_scroll);

        foreach (AuditRow row in _rows)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.ObjectField(row.Stats, typeof(ScriptableStats), false);

                    GUILayout.Label(row.Status, GUILayout.Width(150f));

                    if (GUILayout.Button("Select", GUILayout.Width(55f)))
                    {
                        Selection.activeObject = row.Stats;
                        EditorGUIUtility.PingObject(row.Stats);
                    }
                }

                if (!string.IsNullOrEmpty(row.Detail))
                    EditorGUILayout.LabelField(row.Detail, EditorStyles.wordWrappedMiniLabel);

                if (row.Candidate != null)
                {
                    EditorGUILayout.LabelField(
                        "Startup " + row.Candidate.StartupMilliseconds.ToString("F1") +
                        " ms | Recovery " + row.Candidate.RecoveryMilliseconds.ToString("F1") +
                        " ms | Clip " + row.Candidate.Clip.name,
                        EditorStyles.miniLabel);

                    if (row.Stats != null)
                    {
                        bool matches =
                            Mathf.Abs(row.Stats._AnimationStartupTime - row.Candidate.StartupMilliseconds) <= 0.5f &&
                            Mathf.Abs(row.Stats._AnimationRecoveryTime - row.Candidate.RecoveryMilliseconds) <= 0.5f;

                        EditorGUILayout.LabelField(
                            matches ? "Stored values match" :
                            "Stored values: " + row.Stats._AnimationStartupTime.ToString("F1") +
                            " / " + row.Stats._AnimationRecoveryTime.ToString("F1") + " ms",
                            EditorStyles.miniLabel);
                    }
                }
            }
        }

        EditorGUILayout.EndScrollView();
    }

    private void ScanAll()
    {
        _rows.Clear();
        string[] guids = AssetDatabase.FindAssets("t:ScriptableStats");

        Array.Sort(guids, StringComparer.Ordinal);

        foreach (string guid in guids)
        {
            string assetPath = AssetDatabase.GUIDToAssetPath(guid);
            ScriptableStats stats = AssetDatabase.LoadAssetAtPath<ScriptableStats>(assetPath);
            if (stats == null)
                continue;

            string message;
            List<AttackTimingCandidate> candidates =
                ScriptableStatsAnimationTimingUtility.FindAttackEvents(stats, out message);

            AuditRow row = new AuditRow
            {
                Stats = stats,
                Detail = message,
                CandidateCount = candidates.Count
            };

            if (stats._animator == null)
            {
                row.Status = "No override controller";
            }
            else if (candidates.Count == 0)
            {
                row.Status = "Missing event";
            }
            else if (candidates.Count > 1)
            {
                row.Status = "Ambiguous";
                row.Detail = candidates.Count + " matching event occurrences. Select the correct clip in the asset inspector.";
            }
            else
            {
                row.Status = "OK";
                row.Candidate = candidates[0];
            }

            _rows.Add(row);
        }

        _hasScanned = true;
        Repaint();
    }


    private List<AuditRow> GetCorrectableRows()
    {
        List<AuditRow> result = new List<AuditRow>();
        foreach (AuditRow row in _rows)
        {
            if (row.Status == "OK" && row.Stats != null && row.Candidate != null && row.Candidate.Clip != null)
                result.Add(row);
        }
        return result;
    }

    private void CorrectAllUnambiguous()
    {
        List<AuditRow> eligible = GetCorrectableRows();
        if (eligible.Count == 0)
            return;

        int changed = 0;
        int alreadyCorrect = 0;
        List<UnityEngine.Object> changedAssets = new List<UnityEngine.Object>();

        foreach (AuditRow row in eligible)
        {
            if (Mathf.Abs(row.Stats._AnimationStartupTime - row.Candidate.StartupMilliseconds) <= 0.5f &&
                Mathf.Abs(row.Stats._AnimationRecoveryTime - row.Candidate.RecoveryMilliseconds) <= 0.5f)
            {
                alreadyCorrect++;
            }
            else
            {
                changedAssets.Add(row.Stats);
            }
        }

        int skipped = _rows.Count - eligible.Count;
        string prompt =
            "This will update the Animation Startup Time and Animation Recovery Time fields on " +
            changedAssets.Count + " ScriptableStats asset(s).\n\n" +
            alreadyCorrect + " eligible asset(s) already match and will remain unchanged.\n" +
            skipped + " asset(s) will be skipped because they have no override controller, no matching event, or multiple matching events.\n\n" +
            "Only assets with exactly one detected '" + ScriptableStatsAnimationTimingUtility.AttackEventName +
            "' event are eligible. Extra Endlag is not changed.\n\nContinue?";

        if (!EditorUtility.DisplayDialog(
                "Correct All Animation Timings",
                prompt,
                "Correct Eligible Assets",
                "Cancel"))
            return;

        if (changedAssets.Count > 0)
        {
            Undo.RecordObjects(changedAssets.ToArray(), "Correct ScriptableStats Animation Timings");

            foreach (AuditRow row in eligible)
            {
                if (!changedAssets.Contains(row.Stats))
                    continue;

                row.Stats._AnimationStartupTime = row.Candidate.StartupMilliseconds;
                row.Stats._AnimationRecoveryTime = row.Candidate.RecoveryMilliseconds;
                EditorUtility.SetDirty(row.Stats);
                changed++;
            }

            AssetDatabase.SaveAssets();
        }

        ScanAll();
        EditorUtility.DisplayDialog(
            "Animation Timing Correction Complete",
            "Updated " + changed + " ScriptableStats asset(s).\n" +
            alreadyCorrect + " asset(s) already matched.\n" +
            skipped + " asset(s) were skipped.\n\n" +
            "Review the refreshed audit list. You can undo the batch with Edit > Undo if needed.",
            "OK");
    }

    private void ExportCsv()
    {
        string path = EditorUtility.SaveFilePanel(
            "Export Animation Timing Audit",
            Application.dataPath,
            "ScriptableStats_AnimationTimingAudit.csv",
            "csv");

        if (string.IsNullOrEmpty(path))
            return;

        using (StreamWriter writer = new StreamWriter(path, false))
        {
            writer.WriteLine("Asset,AssetPath,Status,CandidateCount,Clip,ClipLengthSeconds,FrameRate,AttackEventSeconds,AttackEventFrame,StartupMs,RecoveryMs,StoredStartupMs,StoredRecoveryMs,Detail");

            foreach (AuditRow row in _rows)
            {
                string assetPath = row.Stats != null ? AssetDatabase.GetAssetPath(row.Stats) : "";
                AttackTimingCandidate c = row.Candidate;

                writer.WriteLine(string.Join(",",
                    Csv(row.Stats != null ? row.Stats.name : ""),
                    Csv(assetPath),
                    Csv(row.Status),
                    row.CandidateCount.ToString(CultureInfo.InvariantCulture),
                    Csv(c != null && c.Clip != null ? c.Clip.name : ""),
                    c != null ? Csv(c.ClipLengthSeconds.ToString("R", CultureInfo.InvariantCulture)) : "",
                    c != null ? Csv(c.FrameRate.ToString("R", CultureInfo.InvariantCulture)) : "",
                    c != null ? Csv(c.EventTimeSeconds.ToString("R", CultureInfo.InvariantCulture)) : "",
                    c != null ? Csv(c.EventFrame.ToString("R", CultureInfo.InvariantCulture)) : "",
                    c != null ? Csv(c.StartupMilliseconds.ToString("R", CultureInfo.InvariantCulture)) : "",
                    c != null ? Csv(c.RecoveryMilliseconds.ToString("R", CultureInfo.InvariantCulture)) : "",
                    row.Stats != null ? Csv(row.Stats._AnimationStartupTime.ToString("R", CultureInfo.InvariantCulture)) : "",
                    row.Stats != null ? Csv(row.Stats._AnimationRecoveryTime.ToString("R", CultureInfo.InvariantCulture)) : "",
                    Csv(row.Detail)));
            }
        }

        EditorUtility.RevealInFinder(path);
    }

    private static string Csv(string value)
    {
        if (value == null) value = "";
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private sealed class AuditRow
    {
        public ScriptableStats Stats;
        public string Status;
        public string Detail;
        public int CandidateCount;
        public AttackTimingCandidate Candidate;
    }
}

internal sealed class AttackTimingCandidate
{
    public AnimationClip Clip;
    public AnimationEvent Event;
    public float ClipLengthSeconds;
    public float FrameRate;
    public float EventTimeSeconds;
    public float EventFrame;
    public float TotalFrames;
    public float StartupMilliseconds;
    public float RecoveryMilliseconds;

    public string DisplayName
    {
        get
        {
            return Clip.name +
                   " | event " + EventTimeSeconds.ToString("F3") + "s" +
                   " | frame " + EventFrame.ToString("F1");
        }
    }
}

internal static class ScriptableStatsAnimationTimingUtility
{
    public const string AttackEventName = "attackAnimationEnd";

    public static List<AttackTimingCandidate> FindAttackEvents(
        ScriptableStats stats,
        out string message)
    {
        List<AttackTimingCandidate> results = new List<AttackTimingCandidate>();

        if (stats == null)
        {
            message = "No ScriptableStats asset selected.";
            return results;
        }

        AnimatorOverrideController overrideController = stats._animator;
        if (overrideController == null)
        {
            message = "No Animator Override Controller is assigned to this ScriptableStats asset.";
            return results;
        }

        List<KeyValuePair<AnimationClip, AnimationClip>> overrides =
            new List<KeyValuePair<AnimationClip, AnimationClip>>(overrideController.overridesCount);

        overrideController.GetOverrides(overrides);

        HashSet<AnimationClip> inspectedClips = new HashSet<AnimationClip>();

        foreach (KeyValuePair<AnimationClip, AnimationClip> pair in overrides)
        {
            AnimationClip effectiveClip = pair.Value != null ? pair.Value : pair.Key;
            if (effectiveClip == null || !inspectedClips.Add(effectiveClip))
                continue;

            AnimationEvent[] events = AnimationUtility.GetAnimationEvents(effectiveClip);
            if (events == null)
                continue;

            foreach (AnimationEvent animationEvent in events)
            {
                if (animationEvent == null || animationEvent.functionName != AttackEventName)
                    continue;

                float clipLength = Mathf.Max(0f, effectiveClip.length);
                float eventTime = Mathf.Clamp(animationEvent.time, 0f, clipLength);
                float frameRate = effectiveClip.frameRate > 0f ? effectiveClip.frameRate : 0f;

                results.Add(new AttackTimingCandidate
                {
                    Clip = effectiveClip,
                    Event = animationEvent,
                    ClipLengthSeconds = clipLength,
                    FrameRate = frameRate,
                    EventTimeSeconds = eventTime,
                    EventFrame = frameRate > 0f ? eventTime * frameRate : 0f,
                    TotalFrames = frameRate > 0f ? clipLength * frameRate : 0f,
                    StartupMilliseconds = eventTime * 1000f,
                    RecoveryMilliseconds = Mathf.Max(0f, clipLength - eventTime) * 1000f
                });
            }
        }

        if (results.Count == 0)
        {
            message = "No Animation Event named '" + AttackEventName +
                      "' was found in the effective clips of the assigned Animator Override Controller.";
        }
        else if (results.Count == 1)
        {
            message = "Found one matching attack event in clip '" + results[0].Clip.name + "'.";
        }
        else
        {
            message = "Found " + results.Count + " matching event occurrences across the effective override clips. Selection is required.";
        }

        return results;
    }
}
#endif
